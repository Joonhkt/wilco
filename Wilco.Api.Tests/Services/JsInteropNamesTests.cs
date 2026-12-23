using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Guard of JavaScript calls: each name called from C# exists in <c>Wilco.Web/wwwroot/js</c>, on the page (script loaded
///     by App.razor, <c>window.objet.fonction</c>) or in the imported module (<c>export function</c>). A missing name only shows on click:
///     "Passkey unavailable in this browser" instead of the passkey (<c>passkeyHelper.assert</c>, never defined).
/// </summary>
[TestFixture]
public sealed partial class JsInteropNamesTests
{
    // Browser functions called as is (window.confirm, window.print…), without a wwwroot/js file.
    private static readonly HashSet<string> BrowserRoots = new(StringComparer.Ordinal)
    {
        "confirm", "import", "localStorage", "navigator", "open", "print", "sessionStorage",
    };

    // IJSRuntime receivers (call of a page function); those containing "Module" are imported modules; the others
    // (EventCallback.InvokeAsync…) are not JavaScript calls.
    private static readonly HashSet<string> RuntimeReceivers = new(StringComparer.Ordinal) { "_Js", "js", "Js", "JS", "_JS", "jsRuntime", "JsRuntime" };

    [Test]
    public void PasskeyHelperCalls_WhenReadFromSources_ShouldExistInPasskeyJs()
    {
        var calls = Calls().Where(c => c.Name.StartsWith("passkeyHelper.", StringComparison.Ordinal)).ToList();

        Assert.That(calls, Has.Count.GreaterThanOrEqualTo(4), "Appels passkeyHelper introuvables : la lecture des sources a changé.");
        var missing = calls.Where(c => !GlobalExists(c.Name)).Select(c => c.ToString()).Distinct().ToList();
        Assert.That(missing, Is.Empty, "Fonction absente de wwwroot/js/passkey.js (passkeyHelper ne connaît que create et get).");
    }

    [Test]
    public void JsInteropCalls_WhenReadFromSources_ShouldExistInWwwrootJs()
    {
        var calls = Calls();

        Assert.That(calls.Count(c => c.Modules is null), Is.GreaterThan(150), "Appels de la page introuvables : la lecture des sources a changé.");
        Assert.That(calls.Count(c => c.Modules is not null), Is.GreaterThan(20), "Appels de modules introuvables : la lecture des sources a changé.");
        Assert.That(calls.Where(c => c.Name == "confirm").Select(c => c.ToString()), Is.Empty, "jamais la fenêtre native du navigateur : celle de l'application (IDialogService)");
        var missing = calls.Where(c => c.Modules is null ? !GlobalExists(c.Name) : !ModuleExports(c.Modules, c.Name))
            .Select(c => c.ToString()).Distinct().Order(StringComparer.Ordinal).ToList();
        Assert.That(missing, Is.Empty, "Fonction appelée depuis C# absente de wwwroot/js (ou script non chargé par App.razor, ou module non importé).");
    }

    private static List<Call> Calls()
    {
        var web = Path.Combine(RepositoryRoot(), "Wilco.Web");
        var calls = new List<Call>();
        foreach (var file in Directory.EnumerateFiles(web, "*.*", SearchOption.AllDirectories)
                     .Where(f => f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                                 && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            var text = File.ReadAllText(file);
            var modules = ImportedModule().Matches(text).Select(m => m.Groups[1].Value).Distinct().ToList();
            var relative = Path.GetRelativePath(web, file).Replace('\\', '/');
            foreach (Match m in InteropCall().Matches(text))
            {
                var receiver = m.Groups["recv"].Value;
                var isModule = receiver.Contains("module", StringComparison.OrdinalIgnoreCase);
                if (isModule || RuntimeReceivers.Contains(receiver))
                    calls.Add(new Call(relative, m.Groups["name"].Value, isModule ? modules : null));
            }
        }

        return calls;
    }

    /// <summary>True if <paramref name="name" /> ("object.function" or "function") is defined by a script loaded on the page, or by the
    /// browser.</summary>
    private static bool GlobalExists(string name)
    {
        var parts = name.Split('.');
        if (BrowserRoots.Contains(parts[0]))
            return true;

        foreach (var script in PageScripts())
        {
            var start = Regex.Match(script, $@"(?m)^\s*window\.{Regex.Escape(parts[0])}\s*=|^function\s+{Regex.Escape(parts[0])}\b");
            if (!start.Success)
                continue;
            if (parts.Length == 1)
                return true;

            // The body of the object: up to the next "window.x =" of the file.
            var next = Regex.Match(script[(start.Index + start.Length)..], @"(?m)^\s*window\.\w+\s*=");
            var body = next.Success ? script.Substring(start.Index, start.Length + next.Index) : script[start.Index..];
            var member = Regex.Escape(parts[1]);
            if (Regex.IsMatch(body, $@"(?<![\w.]){member}\s*[:(]|\b{Regex.Escape(parts[0])}\.{member}\s*=|[{{,]\s*{member}\s*[,}}]"))
                return true;
        }

        return false;
    }

    /// <summary>True if one of the modules imported by the file exports <paramref name="name" />.</summary>
    private static bool ModuleExports(IReadOnlyList<string> modules, string name) =>
        modules.Any(module =>
        {
            var path = Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "js", module);
            return File.Exists(path)
                   && Regex.IsMatch(File.ReadAllText(path), $@"export\s+(async\s+)?function\s+{Regex.Escape(name)}\b|export\s+(const|let)\s+{Regex.Escape(name)}\b|export\s*\{{[^}}]*\b{Regex.Escape(name)}\b");
        });

    /// <summary>Classic scripts of the page: those App.razor loads, plus its inline script.</summary>
    private static List<string> PageScripts()
    {
        var app = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "App.razor"));
        var scripts = LoadedScript().Matches(app).Select(m => m.Groups[1].Value).Distinct()
            .Select(f => ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "js", f))).ToList();
        scripts.Add(app);
        return scripts;
    }

    [GeneratedRegex("""(?<recv>\w+)[!?]?\s*\.\s*(?:Invoke(?:Void)?|TryVoid)Async(?:<[^()"]*?>)?\(\s*"(?<name>[^"]+)"\s*[,)]""")]
    private static partial Regex InteropCall();

    [GeneratedRegex("""InvokeAsync<IJSObjectReference>\(\s*"import"\s*,\s*"\./js/([\w.-]+\.js)"\s*\)""")]
    private static partial Regex ImportedModule();

    [GeneratedRegex("""<script\s+src="@Assets\["js/([\w.-]+\.js)"\]"></script>""")]
    private static partial Regex LoadedScript();

    /// <summary>A call read in the sources; <see cref="Modules" /> = modules imported by the file (null: call of a page function).</summary>
    private sealed record Call(string File, string Name, IReadOnlyList<string>? Modules)
    {
        public override string ToString() => $"{File} : {Name}{(Modules is null ? "" : $" (module {string.Join(", ", Modules)})")}";
    }
}
