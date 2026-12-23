using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Profile ready to be put on a target: resolved rules (variables replaced, mark in the note), policies and activation.</summary>
public sealed record FirewallProfileResolved(
    string Key,
    string Name,
    IReadOnlyList<FirewallRuleRequest> Rules,
    string? PolicyIn,
    string? PolicyOut,
    bool EnableFirewall);

/// <summary>
///     What applying profiles changes on a target: marked rules removed (positions, from highest to lowest), rules added (in their final
///     order, to be sent at the top from last to first), the preview lines and the resulting rules.
/// </summary>
public sealed record FirewallProfilePlan(
    IReadOnlyList<int> Deletes,
    IReadOnlyList<FirewallRuleRequest> Adds,
    IReadOnlyList<FirewallProfileLineDto> Lines,
    IReadOnlyList<FirewallRuleDto> Result)
{
    /// <summary>The profiles' rules are already those of the target: no rule is written.</summary>
    public bool RulesUnchanged => Deletes.Count == 0 && Adds.Count == 0;
}

/// <summary>
///     Firewall profiles (Tools › Firewall profiles), tested pure core: mark of the rules put in place, key of a name, variables replaced,
///     combined profiles (refused if two set the same policy differently), application plan (only the rules marked by the chosen profiles
///     are removed then put back, never the hand-written ones) and the eight shipped templates.
/// </summary>
public static partial class FirewallProfileRules
{
    public const string MarkerPrefix = "[wilco-profil:";
    public const int MaxKeyLength = 40;
    public const int MaxNameLength = 64;

    /// <summary>
    ///     Name of the n-th copy ("X (copy)", then "X (copy n)"), with the original name shortened BEFORE the suffix: cut afterwards, the copy
    ///     of a long name took the original name or that of another copy.
    /// </summary>
    public static string CopyName(string source, int n)
    {
        ArgumentNullException.ThrowIfNull(source);
        string Named(string stem) => n <= 1
            ? string.Format(CultureInfo.CurrentCulture, Messages.FwProfile_CopyName, stem)
            : string.Format(CultureInfo.CurrentCulture, Messages.FwProfile_CopyNameN, stem, n);
        var room = Math.Max(1, MaxNameLength - Named("").Length);
        return Named(source.Length > room ? source[..room].TrimEnd() : source);
    }
    public const int MaxRules = 50;

    [GeneratedRegex(@"^\[wilco-profil:(?<key>[a-z0-9-]{1,40})\]\s?")]
    private static partial Regex MarkerPattern();

    [GeneratedRegex(@"\{(?<name>[a-z0-9-]{1,32})\}")]
    private static partial Regex VariablePattern();

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,31}$")]
    public static partial Regex VariableName();

    /// <summary>Mark put at the start of a rule's note.</summary>
    public static string Marker(string key) => $"{MarkerPrefix}{key}]";

    /// <summary>Key of the profile that added the rule (from its note); null: hand-written rule.</summary>
    public static string? KeyOf(string? comment) =>
        comment is not null && MarkerPattern().Match(comment) is { Success: true } match ? match.Groups["key"].Value : null;

    /// <summary>Note without the mark (the screen shows the profile badge instead); null if it said nothing else.</summary>
    public static string? Strip(string? comment)
    {
        if (comment is null)
            return null;
        var text = MarkerPattern().Replace(comment, "").Trim();
        return text.Length == 0 ? null : text;
    }

    /// <summary>Note written: the mark, then the profile's note.</summary>
    public static string MarkedComment(string key, string? comment) =>
        string.IsNullOrWhiteSpace(comment) ? Marker(key) : $"{Marker(key)} {comment.Trim()}";

    /// <summary>Key derived from a name ("Site web" → "site-web"), suffixed "-2", "-3"… if it is taken.</summary>
    public static string Slug(string name, IReadOnlyCollection<string> taken)
    {
        ArgumentNullException.ThrowIfNull(taken);
        var normalized = (name ?? "").Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder();
        foreach (var c in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;
            var lower = char.ToLowerInvariant(c);
            if (char.IsAsciiLetterOrDigit(lower))
                builder.Append(lower);
            else if (builder.Length > 0 && builder[^1] != '-')
                builder.Append('-');
        }

        var slug = builder.ToString().Trim('-');
        if (slug.Length > MaxKeyLength - 4)
            slug = slug[..(MaxKeyLength - 4)].Trim('-');
        if (slug.Length == 0)
            slug = "profil";
        var key = slug;
        for (var n = 2; taken.Contains(key); n++)
            key = $"{slug}-{n}";
        return key;
    }

    /// <summary>Variables referenced by the rules ("{ports}"), in order of first appearance.</summary>
    public static IReadOnlyList<string> CitedVariables(IEnumerable<FirewallProfileRuleDto> rules) =>
        rules.SelectMany(r => new[] { r.Dport, r.Source, r.Dest })
            .Where(v => v is not null)
            .SelectMany(v => VariablePattern().Matches(v!).Select(m => m.Groups["name"].Value))
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>Retained answer of a variable: the one given, otherwise the suggested value; empty if none.</summary>
    public static string Answer(FirewallProfileVariableDto variable, IReadOnlyDictionary<string, string>? values)
    {
        ArgumentNullException.ThrowIfNull(variable);
        var given = values?.GetValueOrDefault(variable.Name);
        return (string.IsNullOrWhiteSpace(given) ? variable.Default : given)?.Trim() ?? "";
    }

    /// <summary>The variable needs an answer that the preview does not allow to be left empty (the screen marks it with an asterisk).</summary>
    public static bool AnswerRequired(FirewallProfileVariableDto variable)
    {
        ArgumentNullException.ThrowIfNull(variable);
        return variable.Required || (variable.Kind == FirewallProfileVariableKinds.Ports && string.IsNullOrWhiteSpace(variable.Default));
    }

    /// <summary>
    ///     Rules of the profile with the answers: variables replaced (an empty address leaves "all", empty ports are refused), mark in the
    ///     note. Refused (message) if a required answer is missing or if an answer makes a rule invalid.
    /// </summary>
    public static (FirewallProfileResolved? Profile, string? Error) Resolve(FirewallProfileDto profile, IReadOnlyDictionary<string, string>? values)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var answers = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var variable in profile.Variables)
        {
            var answer = Answer(variable, values);
            if (answer.Length == 0 && (variable.Required || variable.Kind == FirewallProfileVariableKinds.Ports))
                return (null, F(Messages.FwProfile_AnswerMissing, variable.Label, profile.Name));
            answers[variable.Name] = answer;
        }

        var rules = new List<FirewallRuleRequest>();
        foreach (var rule in profile.Rules)
        {
            var request = new FirewallRuleRequest
            {
                Type = rule.Type, Action = rule.Action, Enabled = rule.Enabled, Macro = TextRules.NullIfBlank(rule.Macro), Proto = TextRules.NullIfBlank(rule.Proto),
                Dport = TextRules.NullIfBlank(Fill(rule.Dport, answers)), Source = TextRules.NullIfBlank(Fill(rule.Source, answers)), Dest = TextRules.NullIfBlank(Fill(rule.Dest, answers)),
                Comment = MarkedComment(profile.Key, rule.Comment)
            };
            if (Validation.FirewallValidator.Rule(request) is { } error)
                return (null, F(Messages.FwProfile_RuleInvalid, profile.Name, error));
            rules.Add(request);
        }

        return (new FirewallProfileResolved(profile.Key, profile.Name, rules, profile.PolicyIn, profile.PolicyOut, profile.EnableFirewall), null);
    }

    /// <summary>Combined profiles (inbound and outbound): refused if two of them set the same policy differently; null: they combine.</summary>
    public static string? Conflict(IReadOnlyList<FirewallProfileResolved> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        if (profiles.Select(p => p.Key).Distinct(StringComparer.Ordinal).Count() != profiles.Count)
            return Messages.FwProfile_ChosenTwice;
        foreach (var (pick, word) in new (Func<FirewallProfileResolved, string?> Pick, string Word)[]
                 {
                     (p => p.PolicyIn, Messages.FwProfile_PolicyInWord), (p => p.PolicyOut, Messages.FwProfile_PolicyOutWord)
                 })
        {
            var setters = profiles.Where(p => pick(p) is not null).ToList();
            if (setters.Select(pick).Distinct(StringComparer.Ordinal).Count() > 1)
            {
                var other = setters.First(p => !string.Equals(pick(p), pick(setters[0]), StringComparison.Ordinal));
                return F(Messages.FwProfile_PolicyConflict, setters[0].Name, other.Name, word);
            }
        }

        return null;
    }

    /// <summary>Combined policy (the only one set, or null: "Do not change").</summary>
    public static string? PolicyIn(IEnumerable<FirewallProfileResolved> profiles) => profiles.Select(p => p.PolicyIn).FirstOrDefault(p => p is not null);

    public static string? PolicyOut(IEnumerable<FirewallProfileResolved> profiles) => profiles.Select(p => p.PolicyOut).FirstOrDefault(p => p is not null);

    /// <summary>
    ///     Plan on the rules read from the target: the rules marked by one of the chosen profiles are removed, the profiles' rules are put at
    ///     the top (in the order of the profiles, then of their rules); the others (hand-written, other profiles) keep their order. Nothing is
    ///     written if the marked rules are already those of the profiles, in order and at the top.
    /// </summary>
    public static FirewallProfilePlan Plan(IReadOnlyList<FirewallRuleDto> current, IReadOnlyList<FirewallProfileResolved> profiles)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(profiles);
        var keys = profiles.Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
        var ordered = current.OrderBy(r => r.Pos).ToList();
        var old = ordered.Where(r => KeyOf(r.Comment) is { } key && keys.Contains(key)).ToList();
        var others = ordered.Where(r => !(KeyOf(r.Comment) is { } key && keys.Contains(key))).ToList();
        var wanted = profiles.SelectMany(p => p.Rules.Select(r => (p.Key, Rule: r))).ToList();
        var wantedRules = wanted.Select(w => ClusterFirewallRules.ToRule(w.Rule, 0)).ToList();

        var lines = new List<FirewallProfileLineDto>();
        var unmatched = old.ToList();
        for (var i = 0; i < wanted.Count; i++)
        {
            var same = unmatched.FirstOrDefault(o => SameRule(o, wantedRules[i]));
            if (same is not null)
                unmatched.Remove(same);
            lines.Add(new FirewallProfileLineDto
            {
                Rule = wantedRules[i] with { Pos = i, Comment = Strip(wantedRules[i].Comment) }, State = same is null ? FirewallProfileLineState.Added : FirewallProfileLineState.Same,
                ProfileKey = wanted[i].Key
            });
        }

        lines.AddRange(unmatched.Select(o => new FirewallProfileLineDto
        {
            Rule = o with { Comment = Strip(o.Comment) }, State = FirewallProfileLineState.Replaced, ProfileKey = KeyOf(o.Comment)
        }));
        lines.AddRange(others.Select(o => new FirewallProfileLineDto { Rule = o with { Comment = Strip(o.Comment) }, State = FirewallProfileLineState.Kept, ProfileKey = KeyOf(o.Comment) }));

        // Already in place: same rules, same order, at the top of the list.
        var inPlace = old.Count == wantedRules.Count && old.Select((o, i) => SameRule(o, wantedRules[i]) && ordered.IndexOf(o) == i).All(x => x);
        if (inPlace)
            return new FirewallProfilePlan([], [], lines, ordered);
        var result = Renumber([.. wantedRules, .. others]);
        return new FirewallProfilePlan([.. old.Select(o => o.Pos).OrderDescending()], [.. wanted.Select(w => w.Rule)], lines, result);
    }

    /// <summary>
    ///     Removal of a profile from a target: only the rules marked by THIS profile are removed (positions from highest to lowest), never the
    ///     hand-written ones nor those of another profile; nothing to remove: <c>RulesUnchanged</c>.
    /// </summary>
    public static FirewallProfilePlan RemovalPlan(IReadOnlyList<FirewallRuleDto> current, string profileKey)
    {
        ArgumentNullException.ThrowIfNull(current);
        var ordered = current.OrderBy(r => r.Pos).ToList();
        var mine = ordered.Where(r => KeyOf(r.Comment) == profileKey).ToList();
        var others = ordered.Where(r => KeyOf(r.Comment) != profileKey).ToList();
        var lines = mine.Select(o => new FirewallProfileLineDto { Rule = o with { Comment = Strip(o.Comment) }, State = FirewallProfileLineState.Replaced, ProfileKey = profileKey })
            .Concat(others.Select(o => new FirewallProfileLineDto { Rule = o with { Comment = Strip(o.Comment) }, State = FirewallProfileLineState.Kept, ProfileKey = KeyOf(o.Comment) }))
            .ToList();
        return new FirewallProfilePlan([.. mine.Select(o => o.Pos).OrderDescending()], [], lines, Renumber(others));
    }

    /// <summary>Preview warnings: SSH open to any address.</summary>
    public static IReadOnlyList<string> Warnings(FirewallProfilePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.Lines.Any(l => l.State is FirewallProfileLineState.Added or FirewallProfileLineState.Same && ClusterFirewallRules.OpensSshToAll(l.Rule))
            ? [Messages.FwProfile_SshOpenToAll]
            : [];
    }

    /// <summary>Same rule, position and source port aside; notes compared with their mark.</summary>
    public static bool SameRule(FirewallRuleDto a, FirewallRuleDto b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return a with { Pos = 0, Sport = null, Iface = null } == b with { Pos = 0, Sport = null, Iface = null };
    }

    private static List<FirewallRuleDto> Renumber(IEnumerable<FirewallRuleDto> rules) => rules.Select((r, i) => r with { Pos = i }).ToList();

    private static string? Fill(string? value, IReadOnlyDictionary<string, string> answers) =>
        value is null ? null : VariablePattern().Replace(value, m => answers.GetValueOrDefault(m.Groups["name"].Value, m.Value));

    // ------------------------------------------------------------------ shipped templates

    /// <summary>
    ///     The nine shipped templates: Website, SSH server only, Application (only the requested ports), Windows remote desktop (source
    ///     required), Database (only its port, source required), Ping, Application server (8080 and 8443 over TCP, editable), Unrestricted
    ///     outbound, Minimal outbound (DNS, NTP, HTTPS, HTTP, ping). Seeded at install, deletable; "Restore templates" seeds the missing ones
    ///     again.
    /// </summary>
    public static IReadOnlyList<FirewallProfileDto> Builtins()
    {
        var admin = new FirewallProfileVariableDto { Name = "admin", Label = Messages.FwProfile_Var_Admin, Kind = FirewallProfileVariableKinds.Address };
        var source = new FirewallProfileVariableDto { Name = "source", Label = Messages.FwProfile_Var_Source, Kind = FirewallProfileVariableKinds.Address };
        var ssh = new FirewallProfileRuleDto { Macro = "SSH", Source = "{admin}", Comment = "SSH" };
        var ping = new FirewallProfileRuleDto { Macro = "Ping", Comment = "ping" };
        return
        [
            Builtin("site-web", Messages.FwProfile_Builtin_Web, Messages.FwProfile_Builtin_Web_Desc, "DROP", null,
                [new() { Macro = "HTTP", Comment = "HTTP" }, new() { Macro = "HTTPS", Comment = "HTTPS" }, ssh, ping], [admin]),
            Builtin("ssh-seul", Messages.FwProfile_Builtin_Ssh, Messages.FwProfile_Builtin_Ssh_Desc, "DROP", null, [ssh, ping], [admin]),
            Builtin("application", Messages.FwProfile_Builtin_App, Messages.FwProfile_Builtin_App_Desc, "DROP", null,
            [
                new() { Proto = "tcp", Dport = "{ports}", Source = "{source}", Comment = Messages.FwProfile_Builtin_App }
            ], [new() { Name = "ports", Label = Messages.FwProfile_Var_Ports, Required = true }, source]),
            Builtin("bureau-a-distance", Messages.FwProfile_Builtin_Rdp, Messages.FwProfile_Builtin_Rdp_Desc, "DROP", null,
                [new() { Macro = "RDP", Source = "{source}", Comment = "RDP" }, ping], [source with { Required = true }]),
            Builtin("base-de-donnees", Messages.FwProfile_Builtin_Db, Messages.FwProfile_Builtin_Db_Desc, "DROP", null,
            [
                new() { Proto = "tcp", Dport = "{ports}", Source = "{source}", Comment = Messages.FwProfile_Builtin_Db }
            ], [new() { Name = "ports", Label = Messages.FwProfile_Var_Ports, Default = "5432", Required = true }, source with { Required = true }]),
            // Ping is separate: Application and Database only open the requested ports, SSH and ping are ticked in addition.
            Builtin("ping", Messages.FwProfile_Builtin_Ping, Messages.FwProfile_Builtin_Ping_Desc, null, null, [ping], []),
            // Application server: example ports 8080 and 8443, editable.
            Builtin("serveur-application", Messages.FwProfile_Builtin_AppServer, Messages.FwProfile_Builtin_AppServer_Desc, "DROP", null,
                [new() { Proto = "tcp", Dport = "{ports}", Source = "{source}", Comment = Messages.FwProfile_Builtin_AppServer }, ping],
                [new() { Name = "ports", Label = Messages.FwProfile_Var_Ports, Default = "8080,8443", Required = true }, source]),
            Builtin("sortie-libre", Messages.FwProfile_Builtin_OutFree, Messages.FwProfile_Builtin_OutFree_Desc, null, "ACCEPT", [], []),
            Builtin("sortie-minimale", Messages.FwProfile_Builtin_OutMin, Messages.FwProfile_Builtin_OutMin_Desc, null, "DROP",
            [
                new() { Type = "out", Macro = "DNS", Comment = "DNS" }, new() { Type = "out", Macro = "NTP", Comment = "NTP" },
                new() { Type = "out", Macro = "HTTPS", Comment = "HTTPS" }, new() { Type = "out", Macro = "HTTP", Comment = Messages.FwProfile_Builtin_Repos },
                new() { Type = "out", Macro = "Ping", Comment = "ping" }
            ], [])
        ];
    }

    /// <summary>
    ///     Name and description to display: an unmodified shipped template (text seeded in French or English) reads in the interface language;
    ///     a modified or user-created template keeps its own words.
    /// </summary>
    public static (string Name, string? Description) Display(FirewallProfileDto profile)
    {
        if (profile.BuiltinKey is not { } key)
            return (profile.Name, profile.Description);
        var current = Builtins().FirstOrDefault(b => b.BuiltinKey == key);
        if (current is null)
            return (profile.Name, profile.Description);
        var seeded = new[] { Languages.FrenchCulture, Languages.EnglishCulture }.Select(c => BuiltinsIn(c).FirstOrDefault(b => b.BuiltinKey == key)).OfType<FirewallProfileDto>().ToList();
        var name = seeded.Any(b => b.Name == profile.Name) ? current.Name : profile.Name;
        var description = profile.Description is null || seeded.Any(b => b.Description == profile.Description) ? current.Description : profile.Description;
        return (name, description);
    }

    /// <summary>
    ///     Label of a variable to display: that of a shipped template whose label is still the seeded one (French or English) reads in the
    ///     interface language; a modified label, or one from a user-created profile, stays as it is.
    /// </summary>
    public static string VariableLabel(FirewallProfileDto profile, FirewallProfileVariableDto variable)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(variable);
        if (profile.BuiltinKey is not { } key || Builtins().FirstOrDefault(b => b.BuiltinKey == key)?.Variables.FirstOrDefault(v => v.Name == variable.Name) is not { } current)
            return variable.Label;
        var seeded = new[] { Languages.FrenchCulture, Languages.EnglishCulture }
            .Select(c => BuiltinsIn(c).FirstOrDefault(b => b.BuiltinKey == key)?.Variables.FirstOrDefault(v => v.Name == variable.Name)?.Label);
        return seeded.Contains(variable.Label) ? current.Label : variable.Label;
    }

    /// <summary>Refusal of an answer to a variable, read once: the rule's message already names the thing ("Ports: …"), the label is only added if it is not there.</summary>
    public static string AnswerError(FirewallProfileVariableDto variable, string error)
    {
        ArgumentNullException.ThrowIfNull(variable);
        ArgumentNullException.ThrowIfNull(error);
        return error.StartsWith(variable.Label, StringComparison.OrdinalIgnoreCase) ? error : $"{variable.Label} : {error}";
    }

    private static IReadOnlyList<FirewallProfileDto> BuiltinsIn(CultureInfo culture)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = culture;
            return Builtins();
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    private static FirewallProfileDto Builtin(string key, string name, string description, string? policyIn, string? policyOut,
        IReadOnlyList<FirewallProfileRuleDto> rules, IReadOnlyList<FirewallProfileVariableDto> variables) =>
        new()
        {
            Key = key, BuiltinKey = key, Name = name, Description = description, PolicyIn = policyIn, PolicyOut = policyOut, EnableFirewall = true,
            Rules = rules, Variables = variables, Version = 1
        };
}
