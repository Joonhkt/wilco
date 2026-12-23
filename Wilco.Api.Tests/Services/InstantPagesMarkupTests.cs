using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     All pages load instantly: a routable page shows right away, each
///     part with its own spinner (SectionLoad), never a whole page that waits. Two markers in the repository: A, no loading spinner
///     (LoadingSpinner outside inline, SectionLoad) before the page header (h1 title, page-header, sheet-head, *Header component); B, no
///     read awaited in OnInitializedAsync / OnParametersSetAsync before the "RendererInfo.IsInteractive" guard: at prerendering (F5, opened
///     link) the server holds back the HTML until the end of these methods, an "await Task.Yield()" changes nothing. Only identity and
///     rights (authentication state, EnsureLoadedAsync) may be awaited before. Pages not yet
///     converted are listed "to convert"; a converted page must leave the list.
/// </summary>
[TestFixture]
public sealed partial class InstantPagesMarkupTests
{
    private const string ToConvert = "à convertir";

    /// <summary>Pages that still wait for their data before showing.</summary>
    private static readonly Dictionary<string, string> _Allowed = new(StringComparer.Ordinal)
    {
        ["Pages/Reports/PackagesWindow.razor"] = ToConvert,
        ["Pages/Reports/WallEditor.razor"] = ToConvert,
        ["Pages/Reports/WallsPage.razor"] = ToConvert,
    };

    private string _Front = "";

    [OneTimeSetUp]
    public void FindFront()
    {
        for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir is not null; dir = dir.Parent)
        {
            var front = Path.Combine(dir.FullName, "Wilco.Web");
            if (File.Exists(Path.Combine(dir.FullName, "Wilco.slnx")) && File.Exists(Path.Combine(front, "App.razor")))
            {
                _Front = front;
                break;
            }
        }

        if (_Front.Length == 0)
            Assert.Fail("Wilco.Web/App.razor introuvable au-dessus du dossier des tests.");
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("RoutablePage_WhenFirstRendered_ShouldNotWaitForData", RoutablePage_WhenFirstRendered_ShouldNotWaitForData),
            ("AllowedPage_WhenConverted_ShouldLeaveTheList", AllowedPage_WhenConverted_ShouldLeaveTheList),
            ("SectionLoad_WhenNotReady_ShouldShowSpinnerOrErrorWithRetry", SectionLoad_WhenNotReady_ShouldShowSpinnerOrErrorWithRetry));
    }

    private void RoutablePage_WhenFirstRendered_ShouldNotWaitForData()
    {
        var failures = Pages().Where(p => !_Allowed.ContainsKey(p.Path)).SelectMany(p => Problems(p).Select(problem => $"{p.Path} : {problem}")).ToList();
        Assert.That(failures, Is.Empty, "La page s'affiche tout de suite, chaque partie avec sa roue (SectionLoad, garde RendererInfo.IsInteractive).");
    }

    private void AllowedPage_WhenConverted_ShouldLeaveTheList()
    {
        var pages = Pages().ToDictionary(p => p.Path, StringComparer.Ordinal);
        var stale = _Allowed.Keys.Where(path => !pages.TryGetValue(path, out var page) || Problems(page).Count == 0).ToList();
        Assert.That(stale, Is.Empty, "Page convertie ou disparue : la retirer de la liste « à convertir ».");
    }

    private void SectionLoad_WhenNotReady_ShouldShowSpinnerOrErrorWithRetry()
    {
        var source = ReadSource(Path.Combine(_Front, "Shared", "Components", "SectionLoad.razor"));
        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("<LoadingSpinner/>"));
            Assert.That(source, Does.Contain("<ApiErrorAlert Error=\"Error\" OnRetry=\"OnRetry\""));
            Assert.That(source, Does.Contain("@ChildContent"));
        });
    }

    private IEnumerable<(string Path, string Markup, string Code)> Pages()
    {
        foreach (var file in Directory.EnumerateFiles(_Front, "*.razor", SearchOption.AllDirectories))
        {
            var razor = File.ReadAllText(file);
            if (!PageDirective().IsMatch(razor))
                continue;
            var code = razor + "\n" + ComponentCode(file);
            var markupEnd = razor.IndexOf("\n@code", StringComparison.Ordinal);
            yield return (Path.GetRelativePath(_Front, file).Replace('\\', '/'), markupEnd < 0 ? razor : razor[..markupEnd], code);
        }
    }

    private static List<string> Problems((string Path, string Markup, string Code) page)
    {
        var problems = new List<string>();
        var spinner = Spinner().Match(page.Markup);
        var header = Header().Match(page.Markup);
        if (spinner.Success && (!header.Success || header.Index > spinner.Index))
            problems.Add("roue de chargement avant l'en-tête de la page");
        foreach (var method in new[] { "OnInitializedAsync", "OnParametersSetAsync" })
            if (BlockingAwait(page.Code, method) is { } line)
                problems.Add($"{method} attend « {line} » avant le premier affichage");
        return problems;
    }

    /// <summary>First read awaited before the prerendering guard, or null.</summary>
    private static string? BlockingAwait(string code, string method)
    {
        var match = Regex.Match(code, $@"override\s+(?:async\s+)?Task\s+{method}\s*\(\s*\)\s*(\{{|=>)");
        if (!match.Success)
            return null;
        string body;
        if (match.Groups[1].Value == "=>")
        {
            body = code[match.Index..code.IndexOf(';', match.Index + match.Length)];
            return body.Contains("RendererInfo.IsInteractive", StringComparison.Ordinal) ? null : body[(body.IndexOf("=>", StringComparison.Ordinal) + 2)..].Trim();
        }

        var (start, depth, end) = (match.Index + match.Length, 1, match.Index + match.Length);
        for (; depth > 0 && end < code.Length; end++)
            depth += code[end] switch { '{' => 1, '}' => -1, _ => 0 };
        body = code[start..(end - 1)];
        foreach (var line in body.Split('\n'))
        {
            if (line.Contains("RendererInfo.IsInteractive", StringComparison.Ordinal))
                return null;
            if (line.Contains("await ", StringComparison.Ordinal) && !ShellOnly().IsMatch(line))
                return line.Trim();
        }

        return null;
    }

    [GeneratedRegex(@"^@page", RegexOptions.Multiline)]
    private static partial Regex PageDirective();

    [GeneratedRegex(@"<LoadingSpinner(?![^>]*\bInline\b)|<SectionLoad[\s/>]")]
    private static partial Regex Spinner();

    [GeneratedRegex(@"<h1[\s>]|class=""[^""]*\b(page-header|sheet-head)\b|<\w*(?:Header|Hero)[\s/>]")]
    private static partial Regex Header();

    [GeneratedRegex(@"AuthenticationState|GetAuthenticationStateAsync|\(await AuthState\)|\.EnsureLoadedAsync\(|Task\.Yield")]
    private static partial Regex ShellOnly();
}
