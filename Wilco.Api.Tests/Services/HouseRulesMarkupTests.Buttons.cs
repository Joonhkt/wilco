using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Text buttons are 40 px (small ones 34 px), icon buttons keep 34 px (small ones 30 px).
/// </summary>
public sealed partial class HouseRulesMarkupTests
{
    [GeneratedRegex(@"(--btn-(?:icon-)?h(?:-sm)?)\s*:\s*([^;]+);")]
    private static partial Regex ButtonHeightToken();

    [Test]
    public void ButtonHeights_WhenSkinRead_ShouldKeepTextButtonsAt40AndSmallAt34AndIconButtonsAt34And30()
    {
        var skin = WebFiles(".css").Single(f => f.EndsWith("skin.css", StringComparison.Ordinal));
        var root = CssRules(skin).First(r => r.Selector == ":root").Body;
        var tokens = ButtonHeightToken().Matches(root).ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value.Trim(), StringComparer.Ordinal);

        Assert.Multiple(() =>
        {
            // Root at 15 px (html 93.75%): true 40 and 34 px (2.5rem measured 37.5 px).
            Assert.That(tokens.GetValueOrDefault("--btn-h"), Is.EqualTo("calc(40rem / 15)"), "Bouton à texte = 40 px");
            Assert.That(tokens.GetValueOrDefault("--btn-h-sm"), Is.EqualTo("calc(34rem / 15)"), "Petit bouton à texte = 34 px");
            Assert.That(tokens.GetValueOrDefault("--btn-icon-h"), Is.EqualTo("calc(34rem / 15)"), "Bouton d'icône = 34 px vrais (2,125rem mesurait 31,9 px)");
            Assert.That(tokens.GetValueOrDefault("--btn-icon-h-sm"), Is.EqualTo("calc(30rem / 15)"), "Petit bouton d'icône = 30 px");
        });
    }

    /// <summary>Files whose send guard is not in place yet (to be removed as soon as it is).</summary>
    private static readonly HashSet<string> SendGuardsPending = new(StringComparer.Ordinal)
    {
    };

    [GeneratedRegex(@"(?:@onclick|@onsubmit|OnValidSubmit|OnClick|OnSubmit)=""([^""]*)""")]
    private static partial Regex SendHandlerAttribute();

    [GeneratedRegex(@"\b[A-Z]\w*Async\b")]
    private static partial Regex AsyncName();

    [GeneratedRegex(@"_Api\.(\w+Async)\(")]
    private static partial Regex ApiCall();

    [GeneratedRegex(@"public (?:async )?Task<[^\n]*?\s(\w+Async)\(")]
    private static partial Regex ClientMethod();

    [GeneratedRegex(@"\b(?:PostAsync|PutAsync|PostModuleAsync|http\.(?:PutAsJsonAsync|DeleteAsync|PostAsync|PostAsJsonAsync|PutAsync)|HttpMethod\.(?:Post|Put|Delete|Patch))\b")]
    private static partial Regex ClientWrite();

    [GeneratedRegex(@"if\s*\(([^;{]*)\)\s*(?:return\b|\{[^{}]*\breturn\b)")]
    private static partial Regex EarlyReturn();

    [GeneratedRegex(@"\b_[A-Z]\w*")]
    private static partial Regex FieldName();

    [GeneratedRegex(@"^await\s+(?:_Dialogs\.|_Runner\.Run(?:Async|JobAsync|ClientAsync|BulkAsync|JobsAsync|MixedAsync)\()")]
    private static partial Regex AwaitConfirm();

    [GeneratedRegex(@"^await\s+([A-Z]\w*Async)\(")]
    private static partial Regex AwaitLocal();

    /// <summary>
    ///     Double click on "Create" = 2 keys: a click that writes through the API ignores the second click while the first one runs.
    ///     Guarded: before the first <c>await</c>, an <c>if (_Drapeau…) return</c> on a flag that the method sets to <c>true</c> (or an
    ///     <c>if (!_Garde.TryEnter()) return</c>, <c>SendGuard</c>: bounce after the send); or a
    ///     confirmation first (only one dialog at a time); or a guarded local method awaited first. Outside the rule: a method also
    ///     called by the code (reread after a change) and the "last one wins" read (<c>.Renew()</c>).
    /// </summary>
    [Test]
    public void SendHandlers_WhenScanned_ShouldIgnoreASecondClickWhileRunning()
    {
        var writes = Files("Wilco.Web", ".cs").Where(f => Path.GetFileName(f).StartsWith("ProxmoxApiClient", StringComparison.Ordinal))
            .SelectMany(f => ClientWrites(File.ReadAllText(f))).ToHashSet(StringComparer.Ordinal);
        var unguarded = new List<string>();
        foreach (var file in WebFiles(".razor"))
        {
            var code = ComponentWithBase(file);
            var names = SendHandlerAttribute().Matches(code).SelectMany(m => AsyncName().Matches(m.Groups[1].Value)).Select(m => m.Value).Distinct();
            foreach (var name in names)
            {
                if (MethodBody(code, name) is not { } body || !ApiCall().Matches(body).Any(c => writes.Contains(c.Groups[1].Value))
                    || CalledByCode(code, name) || body.Contains(".Renew()", StringComparison.Ordinal))
                    continue;
                if (!Guarded(code, body, 0))
                    unguarded.Add($"{WebRelative(file)} {name}");
            }
        }

        // A queued click handled after the end of a short send (2nd click of a double click) went out again; stopped for all buttons.
        var dialogs = File.ReadAllText(Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "js", "dialog-helper.js"));

        Assert.Multiple(() =>
        {
            Assert.That(dialogs, Does.Contain("e.detail > 1").And.Contain("stopImmediatePropagation"), "2e clic d'un double clic arrêté avant Blazor");
            Assert.That(writes, Has.Count.GreaterThan(300), "méthodes d'écriture du client lues");
            Assert.That(unguarded.Where(u => !SendGuardsPending.Contains(u)), Is.Empty,
                "un second clic doit être ignoré tant que l'envoi tourne : if (_Busy) return; puis _Busy = true avant le premier await");
        });
    }

    /// <summary>Migration dialogs: their reset will follow.</summary>
    private static readonly HashSet<string> OpenResetPending = new(StringComparer.Ordinal)
    {
    };

    /// <summary>
    ///     "Give a mandate" reopened without reloading kept "Continue" greyed out forever (guard left raised
    ///     after a successful send, until closing). Any dialog whose send is guarded by a flag sets it back to false on opening.
    /// </summary>
    [Test]
    public void DialogOpen_WhenAGuardFlagExists_ShouldClearIt()
    {
        var stale = new List<string>();
        foreach (var file in WebFiles(".razor"))
        {
            var code = ComponentWithBase(file);
            var flags = EarlyReturn().Matches(code).Select(m => m.Groups[1].Value.Trim()).Where(c => Regex.IsMatch(c, @"^_[A-Z]\w*$"))
                .Where(f => Regex.IsMatch(code, @"\bbool\s+" + f + @"\b") && Regex.IsMatch(code, @"\b" + f + @"\s*=\s*true")).Distinct().ToList();
            if (flags.Count == 0 || OpenResetPending.Contains(WebRelative(file)))
                continue;
            foreach (Match open in Regex.Matches(code, @"public\s+(?:override\s+)?(?:async\s+)?Task\s+(\w+)\s*\([^)]*\)\s*\{"))
            {
                if (MethodBody(code, open.Groups[1].Value) is { } body
                    && (body.Contains(".ShowAsync(", StringComparison.Ordinal) || body.Contains("base.OpenAsync(", StringComparison.Ordinal)))
                    stale.AddRange(flags.Where(f => !Regex.IsMatch(body, @"\b" + f + @"\s*=\s*false")).Select(f => $"{WebRelative(file)} {open.Groups[1].Value} {f}"));
            }
        }

        Assert.That(stale, Is.Empty, "à l'ouverture : _Busy = false (un envoi réussi l'a laissé levé jusqu'à la fermeture)");
    }

    private static IEnumerable<string> ClientWrites(string source)
    {
        foreach (Match m in ClientMethod().Matches(source))
        {
            var next = source.IndexOf("\n    public ", m.Index + m.Length, StringComparison.Ordinal);
            if (ClientWrite().IsMatch(source[(m.Index + m.Length)..(next > 0 ? next : source.Length)]))
                yield return m.Groups[1].Value;
        }
    }

    /// <summary>Markup and code of a component, with its base class of Shared/Components/Dialog if it has one: the send and its guard may be there (GuestPanelForm).</summary>
    private static string ComponentWithBase(string file)
    {
        var code = RazorComment().Replace(ReadSource(file), "") + (File.Exists(file + ".cs") ? "\n" + ReadSource(file + ".cs") : "");
        var parent = Path.Combine(RepositoryRoot(), "Wilco.Web", "Shared", "Components", "Dialog", Regex.Match(code, @"@inherits (\w+)").Groups[1].Value + ".cs");
        return File.Exists(parent) ? code + "\n" + ReadSource(parent) : code;
    }

    private static string? MethodBody(string code, string name)
    {
        var m = Regex.Match(code, @"(?:private|protected|internal|public)[^\n;=]*\basync\s+Task(?:<[^>]*>)?\s+" + name + @"(?:<\w+>)?\s*\([^)]*\)(?:\s*where[^{]*)?\s*\{");
        if (!m.Success)
            return null;
        var (i, depth) = (m.Index + m.Length, 1);
        for (; depth > 0 && i < code.Length; i++)
            depth += code[i] switch { '{' => 1, '}' => -1, _ => 0 };
        return code[(m.Index + m.Length)..(i - 1)];
    }

    private static bool CalledByCode(string code, string name) =>
        Regex.Count(code, @"(?<![\w"".])" + name + @"\(") - Regex.Count(code, @"Task(?:<[^>]*>)?\s+" + name + @"\s*\(") - Regex.Count(code, @"=""[^""]*\b" + name + @"\(") > 0;

    private static bool SetsTrue(string body, string field) =>
        body.Contains(field + ".TryEnter()", StringComparison.Ordinal) || body.Split(';').Any(s => s.IndexOf('=', StringComparison.Ordinal) is var eq and > 0 && Regex.IsMatch(s, @"\b" + field + @"\b")
                                 && s.IndexOf(field, StringComparison.Ordinal) < eq && Regex.IsMatch(s[eq..], @"\btrue\b"));

    private static bool Guarded(string code, string body, int depth)
    {
        var first = body.IndexOf("await ", StringComparison.Ordinal);
        if (first < 0)
            return true;
        var (head, tail) = (body[..first], body[first..]);
        if (EarlyReturn().Matches(head).Any(m => FieldName().Matches(m.Groups[1].Value).Any(f => SetsTrue(body, f.Value))) || AwaitConfirm().IsMatch(tail))
            return true;
        return depth < 3 && AwaitLocal().Match(tail) is { Success: true } local && MethodBody(code, local.Groups[1].Value) is { } inner && Guarded(code, inner, depth + 1);
    }
}
