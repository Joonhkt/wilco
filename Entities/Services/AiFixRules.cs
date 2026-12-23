using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Answer once read: the text without its solution lines, the solutions kept, and the reason for each line discarded.</summary>
public sealed record AiFixParse(string Text, IReadOnlyList<AiSolutionDto> Solutions, IReadOnlyList<string> Rejected);

/// <summary>What the text to copy includes: everything is already redacted by the API.</summary>
public sealed record AiHandoffInput(
    string Subject,
    string Sent,
    string? FullLog,
    IReadOnlyList<AiSolutionDto> Tried,
    AiSolutionAction? Gesture,
    string? GestureOutcome,
    IReadOnlyList<AiSolutionAction> Actions,
    IReadOnlyList<AiScreen> Screens,
    string? Run = null);

/// <summary>
///     Pure core of the "Explain" solutions: the format of the solution lines ("ACTION: title :: action", "COMMANDE: title ::
///     command", "LIEN: title :: screen"), the same for the {app} AI and for another AI's answer pasted by hand; its parsing (an
///     action or a screen outside the allowed list is discarded), the "It doesn't work" instructions and the ready-to-copy text after the last
///     attempt. The AI only suggests: an action opens in its usual window (arming, rights rechecked, audit), a command is
///     copied, never run.
/// </summary>
public static partial class AiFixRules
{
    public const int MaxSolutions = 2;
    public const int MaxTitle = 80;
    public const int MaxCommand = 300;

    /// <summary>Longest pasted answer read (characters).</summary>
    public const int MaxPaste = 20_000;

    /// <summary>Full log kept for the text to copy (the last characters, where the error is).</summary>
    public const int MaxFullLog = 60_000;

    public const int MaxOutcome = 300;

    public const string ActionWord = "ACTION";
    public const string CommandWord = "COMMANDE";
    public const string LinkWord = "LIEN";
    public const string Separator = " :: ";

    /// <summary>Placeholders of a command, filled in by {app} on display: the VM number and its node (the real name is never sent).</summary>
    public const string VmIdSlot = "{vmid}";

    public const string NodeSlot = "{noeud}";

    private const string NoAction = "aucune";

    /// <summary>Word for each screen in the instructions and the answer.</summary>
    public static IReadOnlyDictionary<AiScreen, string> ScreenKeys { get; } = new Dictionary<AiScreen, string>
    {
        [AiScreen.Health] = "sante",
        [AiScreen.Tasks] = "taches",
        [AiScreen.Guest] = "fiche-vm",
        [AiScreen.Datacenter] = "datacenter"
    };

    /// <summary>Screens that can be suggested: Health and Tasks always; VM page and datacenter when the explanation targets a VM.</summary>
    public static IReadOnlyList<AiScreen> Screens(bool hasTarget) =>
        hasTarget ? [AiScreen.Health, AiScreen.Tasks, AiScreen.Guest, AiScreen.Datacenter] : [AiScreen.Health, AiScreen.Tasks];

    /// <summary>Format instructions, the same for the {app} AI and in the text to copy: allowed actions and screens, one line per solution.</summary>
    public static string Guide(IReadOnlyList<AiSolutionAction> actions, IReadOnlyList<AiScreen> screens)
    {
        ArgumentNullException.ThrowIfNull(actions);
        ArgumentNullException.ThrowIfNull(screens);
        var lines = new List<string> { F(Messages.Ai_Fix_Guide, MaxSolutions) };
        var gestures = actions.Distinct().Where(AiSolutionRules.Keys.ContainsKey).Select(a => AiSolutionRules.Keys[a]).ToList();
        if (gestures.Count > 0)
            lines.Add(F(Messages.Ai_Fix_GuideAction, $"{ActionWord}: <titre>{Separator}<geste>", string.Join(", ", gestures)));
        lines.Add(F(Messages.Ai_Fix_GuideCommand, $"{CommandWord}: <titre>{Separator}<commande>", VmIdSlot, NodeSlot));
        lines.Add(F(Messages.Ai_Fix_GuideLink, $"{LinkWord}: <titre>{Separator}<écran>",
            string.Join(", ", screens.Distinct().Where(ScreenKeys.ContainsKey).Select(s => ScreenKeys[s]))));
        lines.Add(Messages.Ai_Fix_GuideNone);
        return string.Join('\n', lines);
    }

    /// <summary>
    ///     Reads an answer: each "ACTION:", "COMMANDE:" or "LIEN:" line (Markdown formatting tolerated, "ACTION: demarrer" alone
    ///     or at the end of a sentence accepted) is removed from the text; an action or a screen outside <paramref name="actions" /> /
    ///     <paramref name="screens" />, a command that is empty, multi-line or too long are discarded with their reason; duplicates ignored,
    ///     <see cref="MaxSolutions" /> at most.
    /// </summary>
    public static AiFixParse Parse(string? answer, IReadOnlyList<AiSolutionAction> actions, IReadOnlyList<AiScreen> screens)
    {
        ArgumentNullException.ThrowIfNull(actions);
        ArgumentNullException.ThrowIfNull(screens);
        if (string.IsNullOrWhiteSpace(answer))
            return new AiFixParse("", [], []);
        var text = new List<string>();
        var solutions = new List<AiSolutionDto>();
        var rejected = new List<string>();
        var number = 0;
        foreach (var raw in answer.Replace("\r", "", StringComparison.Ordinal).Split('\n'))
        {
            number++;
            var line = raw;
            Match match = SolutionLine().Match(line);
            if (!match.Success && ActionAtEnd().Match(line) is { Success: true } tail)
            {
                // "Relancez-la. ACTION: demarrer": the sentence stays, the end is read.
                text.Add(line[..tail.Index]);
                match = SolutionLine().Match(line[tail.Index..].Trim());
            }
            else if (!match.Success)
            {
                text.Add(line);
                continue;
            }

            if (!match.Success)
                continue;
            var (solution, reason) = Read(match.Groups["kind"].Value.ToUpperInvariant(), match.Groups["rest"].Value, actions, screens, number);
            if (reason is not null)
                rejected.Add(reason);
            else if (solution is not null && solutions.Count < MaxSolutions && !solutions.Any(s => Same(s, solution)))
                solutions.Add(solution);
        }

        return new AiFixParse(string.Join('\n', text).Trim(), solutions, rejected);
    }

    /// <summary>
    ///     Answer pasted by hand (from another AI): the solutions, or the reason for the refusal (empty, too long, line discarded, no
    ///     solution line).
    /// </summary>
    public static (IReadOnlyList<AiSolutionDto> Solutions, string? Error) ParsePasted(string? pasted, IReadOnlyList<AiSolutionAction> actions,
        IReadOnlyList<AiScreen> screens)
    {
        if (string.IsNullOrWhiteSpace(pasted))
            return ([], Messages.Ai_Paste_Empty);
        if (pasted.Length > MaxPaste)
            return ([], F(Messages.Ai_Paste_TooLong, MaxPaste));
        var parsed = Parse(pasted, actions, screens);
        if (parsed.Rejected.Count > 0)
            return ([], parsed.Rejected[0]);
        return parsed.Solutions.Count == 0 ? ([], Messages.Ai_Paste_NoSolution) : (parsed.Solutions, null);
    }

    /// <summary>Solution lines in the format read by <see cref="Parse" /> (lossless round trip).</summary>
    public static string Format(IEnumerable<AiSolutionDto> solutions) => string.Join('\n', solutions.Select(Line));

    /// <summary>A solution on one line: "ACTION: Forcer l'arrêt :: forcer-arret".</summary>
    public static string Line(AiSolutionDto solution)
    {
        ArgumentNullException.ThrowIfNull(solution);
        var (word, value) = solution.Kind switch
        {
            AiSolutionKind.Action => (ActionWord, solution.Action is { } a ? AiSolutionRules.Keys[a] : NoAction),
            AiSolutionKind.Command => (CommandWord, solution.Command ?? ""),
            _ => (LinkWord, solution.Screen is { } s ? ScreenKeys[s] : "")
        };
        return solution.Title.Length > 0 ? $"{word}: {solution.Title}{Separator}{value}" : $"{word}: {value}";
    }

    /// <summary>
    ///     Command as displayed: "{vmid}" and "{noeud}" replaced with the number and node of the targeted VM; when unknown (item covering several
    ///     VMs on different nodes), they become "&lt;number of the VM&gt;" and "&lt;node of the VM&gt;" to adapt, never a raw template;
    ///     without a targeted VM (<paramref name="vmTargeted" /> false: Load page, task), "&lt;VM number&gt;" and "&lt;node&gt;" (resource labels).
    /// </summary>
    public static string Fill(string command, int? vmId, string? node, bool vmTargeted = true)
    {
        ArgumentNullException.ThrowIfNull(command);
        var id = vmId is { } known ? known.ToString(CultureInfo.InvariantCulture) : vmTargeted ? Messages.Ai_Fix_SlotVmId : Messages.Ai_Fix_SlotVmIdAny;
        var place = node is { Length: > 0 } ? node : vmTargeted ? Messages.Ai_Fix_SlotNode : Messages.Ai_Fix_SlotNodeAny;
        return command.Replace(VmIdSlot, id, StringComparison.OrdinalIgnoreCase).Replace(NodeSlot, place, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     Can the command change something? Yes unless each of its parts (separated by "|", ";", "&amp;", "&amp;&amp;", a line break) is a
    ///     known read (status, config, list, journalctl, df…) without redirection to a file: a warning is then displayed.
    /// </summary>
    public static bool ChangesSomething(string command)
    {
        ArgumentNullException.ThrowIfNull(command);
        // "<( … )" also runs a command.
        if (command.Contains('>', StringComparison.Ordinal) || command.Contains('`', StringComparison.Ordinal) || command.Contains("$(", StringComparison.Ordinal)
            || command.Contains("<(", StringComparison.Ordinal))
            return true;
        var parts = CommandSplit().Split(command).Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        return parts.Count == 0 || !parts.All(IsReading);
    }

    /// <summary>
    ///     "It doesn't work" message: the original message (already redacted), the solutions already suggested, the action run and its outcome, the
    ///     attempt number, then the format instructions; <paramref name="run" />: the last read command run ("Run") and the end of its
    ///     output, already redacted.
    /// </summary>
    public static string RetryPrompt(string sent, IReadOnlyList<AiSolutionDto> tried, AiSolutionAction? gesture, string? outcome, int attempt, int max,
        string guide, string? run = null)
    {
        ArgumentNullException.ThrowIfNull(tried);
        var text = new StringBuilder(sent.TrimEnd()).Append('\n');
        text.Append('\n').Append(Messages.Ai_Fix_Tried).Append('\n');
        foreach (var solution in tried)
            text.Append("- ").Append(Line(solution)).Append('\n');
        if (gesture is { } g)
            text.Append(F(Messages.Ai_Fix_Gesture, AiSolutionRules.Keys[g], string.IsNullOrWhiteSpace(outcome) ? "?" : outcome.Trim())).Append('\n');
        if (!string.IsNullOrWhiteSpace(run))
            text.Append(Messages.Ai_Fix_Run).Append("\n<sortie>\n").Append(run.Trim()).Append("\n</sortie>\n");
        text.Append(F(Messages.Ai_Fix_Retry, attempt, max)).Append('\n');
        return text.Append(guide).ToString();
    }

    /// <summary>
    ///     Ready-to-copy text after the last "It doesn't work" (for another AI or support): the instructions (role, {app}, what is
    ///     redacted), the context sent, what was tried and its outcome, the full log, then the answer format that {app} can read back as
    ///     buttons. Everything is already redacted.
    /// </summary>
    public static string Handoff(AiHandoffInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var text = new StringBuilder();
        text.Append("# ").Append(F(Messages.Ai_Handoff_Title, input.Subject)).Append("\n\n");
        text.Append(F(Messages.Ai_Handoff_Role, AppIdentity.Name)).Append("\n\n");
        text.Append("## ").Append(Messages.Ai_Handoff_Context).Append('\n').Append(input.Sent.Trim()).Append("\n\n");
        text.Append("## ").Append(Messages.Ai_Handoff_TriedTitle).Append('\n');
        foreach (var solution in input.Tried)
            text.Append("- ").Append(Line(solution)).Append('\n');
        if (input.Tried.Count == 0)
            text.Append("- ").Append(Messages.Ai_Handoff_Nothing).Append('\n');
        if (input.Gesture is { } g)
            text.Append(F(Messages.Ai_Fix_Gesture, AiSolutionRules.Keys[g], string.IsNullOrWhiteSpace(input.GestureOutcome) ? "?" : input.GestureOutcome.Trim()))
                .Append('\n');
        if (!string.IsNullOrWhiteSpace(input.Run))
            text.Append(Messages.Ai_Fix_Run).Append("\n<sortie>\n").Append(input.Run.Trim()).Append("\n</sortie>\n");
        if (!string.IsNullOrWhiteSpace(input.FullLog))
            text.Append("\n## ").Append(Messages.Ai_Handoff_Logs).Append("\n<journal>\n").Append(input.FullLog.Trim()).Append("\n</journal>\n");
        text.Append("\n## ").Append(Messages.Ai_Handoff_Format).Append('\n').Append(F(Messages.Ai_Handoff_Paste, AppIdentity.Name)).Append('\n')
            .Append(Guide(input.Actions, input.Screens)).Append('\n');
        return text.ToString();
    }

    /// <summary>Full log kept for the text to copy: its last characters, <see cref="MaxFullLog" /> at most.</summary>
    public static string? CutLog(string? log) =>
        string.IsNullOrWhiteSpace(log) ? null : log.Length <= MaxFullLog ? log : log[^MaxFullLog..];

    /// <summary>Same solution (same action, same command, same screen): a solution already tried is not suggested again.</summary>
    public static bool Same(AiSolutionDto a, AiSolutionDto b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return a.Kind == b.Kind && a.Action == b.Action && a.Screen == b.Screen
               && string.Equals(TextRules.Spaces().Replace(a.Command ?? "", " ").Trim(), TextRules.Spaces().Replace(b.Command ?? "", " ").Trim(), StringComparison.Ordinal);
    }

    private static (AiSolutionDto? Solution, string? Reason) Read(string kind, string rest, IReadOnlyList<AiSolutionAction> actions,
        IReadOnlyList<AiScreen> screens, int number)
    {
        var (title, value) = SplitTitle(kind, rest);
        title = Title(title);
        value = value.Trim();
        switch (kind)
        {
            case ActionWord:
            {
                var key = Word(value);
                if (key == NoAction)
                    return (null, null);
                var found = AiSolutionRules.Keys.FirstOrDefault(k => k.Value == key);
                return found.Value is not null && actions.Contains(found.Key)
                    ? (new AiSolutionDto { Kind = AiSolutionKind.Action, Action = found.Key, Title = title }, null)
                    : (null, F(Messages.Ai_Paste_UnknownGesture, number, TextRules.Cut(value, 40)));
            }
            case LinkWord:
            {
                var key = Word(value);
                var found = ScreenKeys.FirstOrDefault(k => k.Value == key);
                return found.Value is not null && screens.Contains(found.Key)
                    ? (new AiSolutionDto { Kind = AiSolutionKind.Link, Screen = found.Key, Title = title }, null)
                    : (null, F(Messages.Ai_Paste_UnknownScreen, number, TextRules.Cut(value, 40)));
            }
            default:
            {
                var command = value.Trim('`').Trim();
                return command.Length is 0 or > MaxCommand || command.Any(char.IsControl)
                    ? (null, F(Messages.Ai_Paste_BadCommand, number, MaxCommand))
                    : (new AiSolutionDto { Kind = AiSolutionKind.Command, Command = command, Title = title }, null);
            }
        }
    }

    /// <summary>
    ///     Title and value of a line: split at the separator with spaces ("title :: command"). Without it, for a command, a "::" only
    ///     separates if it touches a space on one side, or if what precedes it is a single word ("Title::command"); "ping6 fe80::1" or
    ///     "perl -MFoo::Bar" remain a whole command. For an action or a screen, the last "::" separates.
    /// </summary>
    private static (string Title, string Value) SplitTitle(string kind, string rest)
    {
        var at = rest.IndexOf(Separator, StringComparison.Ordinal);
        if (at >= 0)
            return (rest[..at], rest[(at + Separator.Length)..]);
        var bare = Separator.Trim();
        // An action or screen value never contains "::": the last one, without spaces, always separates the title.
        if (kind is ActionWord or LinkWord)
        {
            at = rest.LastIndexOf(bare, StringComparison.Ordinal);
            return at > 0 && rest[(at + bare.Length)..].Trim().Length > 0 ? (rest[..at], rest[(at + bare.Length)..]) : ("", rest);
        }

        at = rest.IndexOf(bare, StringComparison.Ordinal);
        if (at <= 0)
            return ("", rest);
        var (left, right) = (rest[..at], rest[(at + bare.Length)..]);
        var touchesSpace = char.IsWhiteSpace(left[^1]) || (right.Length > 0 && char.IsWhiteSpace(right[0]));
        return right.Trim().Length > 0 && (touchesSpace || !left.Trim().Any(char.IsWhiteSpace)) ? (left, right) : ("", rest);
    }

    private static bool IsReading(string part)
    {
        if (Expands(part))
            return false;
        var unquoted = part.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Unquote).ToArray();
        // A disguised word (`-de''lete`, `\-delete`, `${X:--delete}`, `{-delete,}`) can become an option: "may change".
        if (unquoted.Any(w => w is null))
            return false;
        var words = unquoted.OfType<string>().ToArray();
        var first = words[0];
        if (first == "sudo" && words.Length > 1)
            return IsReading(string.Join(' ', words[1..]));
        if (_ReadOnly.TryGetValue(first, out var reads))
            return reads(words[1..]);
        if (!_ReadOnlySub.TryGetValue(first, out var subs) || words.Length < 2)
            return false;
        var sub = words[1];
        // "qm agent 103 ping": the guest agent subcommand follows the number.
        if (sub == "agent" && first is "qm" && words.Length >= 4)
            return words[3] is "ping" or "info" or "network-get-interfaces" or "get-osinfo" or "get-fsinfo" or "get-time";
        if (!subs.Contains(sub))
            return false;
        // The word after the subcommand counts too ("ceph osd out 3", "corosync-cfgtool -s -k 2"); in doubt = "may change".
        return !_ReadOnlyNext.TryGetValue($"{first} {sub}", out var next) || words.Length == 2 || next.Contains(words[2]);
    }

    /// <summary>
    ///     Word as the shell will read it: outer quotes removed ("'-delete'" becomes "-delete"); <see langword="null" /> if the word still has a
    ///     quote or a backslash in the middle ("-de''lete", "\-delete").
    /// </summary>
    private static string? Unquote(string word)
    {
        var bare = word.Trim('\'', '"');
        return bare.IndexOfAny(['\'', '"', '\\']) >= 0 ? null : bare;
    }

    /// <summary>
    ///     "$" or "{" outside single quotes (`$X`, `"${X}"`, `$((…))`, `''{-delete,-print}`), wildcard "*", "?", "[" outside
    ///     quotes ("find / -name x *", "[-]delete"): the shell replaces or expands it, it can become any option (a
    ///     file named "-delete" in the folder). The quoting state is tracked character by character, like the shell; only the brace of a
    ///     single-quoted passage ("awk '{print $1}'") stays literal. A pattern goes in quotes ("-name '*.gz'").
    /// </summary>
    private static bool Expands(string part)
    {
        var (single, dbl) = (false, false);
        foreach (var c in part)
        {
            if (c == '\'' && !dbl)
                single = !single;
            else if (c == '"' && !single)
                dbl = !dbl;
            else if ((c is '$' or '{') && !single)
                return true;
            else if ((c is '*' or '?' or '[') && !single && !dbl)
                return true;
        }

        return false;
    }

    private const string GrepLetters = "inrRvclLwxEFohHABCeqsPaImz";

    private const string GrepLongs = "color,colour,include,exclude,exclude-dir,line-number,ignore-case,recursive,count,invert-match,word-regexp,only-matching,"
        + "files-with-matches,extended-regexp,fixed-strings,max-count,context,after-context,before-context,no-filename,with-filename,quiet,silent,text";

    private const string LvmLetters = "aoOvS";

    private const string LvmLongs = "all,options,sort,units,noheadings,nosuffix,separator,segments,reportformat,select,binary,rows,aligned,nameprefixes,"
        + "headings,readonly";

    private static readonly HashSet<string> _FindReads = new(StringComparer.Ordinal)
    {
        "-name", "-iname", "-type", "-xtype", "-mtime", "-mmin", "-atime", "-amin", "-ctime", "-cmin", "-newer", "-used", "-size", "-maxdepth", "-mindepth",
        "-path", "-ipath", "-wholename", "-iwholename", "-regex", "-iregex", "-lname", "-ilname", "-user", "-group", "-uid", "-gid", "-nouser",
        "-nogroup", "-perm", "-links", "-inum", "-samefile", "-readable", "-writable", "-executable", "-empty", "-fstype", "-xdev", "-mount", "-L", "-H",
        "-P", "-follow", "-daystart", "-depth", "-not", "-a", "-o", "-and", "-or", "-true", "-false", "-prune", "-quit", "-print", "-print0", "-printf",
        "-ls"
    };

    private static readonly HashSet<string> _OpenSslReads = new(StringComparer.Ordinal)
    {
        "-in", "-noout", "-text", "-subject", "-issuer", "-dates", "-enddate", "-startdate", "-fingerprint", "-sha256", "-sha1", "-serial", "-connect",
        "-servername", "-showcerts", "-CAfile", "-purpose", "-brief", "-ext", "-nameopt", "-checkend", "-inform", "-modulus", "-pubkey", "-hash", "-a",
        "-v"
    };

    private static readonly HashSet<string> _ChronycReads = new(StringComparer.Ordinal)
    {
        "tracking", "sources", "sourcestats", "activity", "ntpdata", "serverstats", "selectdata", "authdata", "-n", "-c", "-v", "-4", "-6"
    };

    private static readonly HashSet<string> _IpOptions = new(StringComparer.Ordinal)
    {
        "-br", "-brief", "-c", "-color", "-4", "-6", "-s", "-stats", "-d", "-details", "-j", "-json", "-p", "-pretty", "-o", "-oneline"
    };

    private static readonly HashSet<string> _IpObjects = new(StringComparer.Ordinal) { "a", "addr", "address", "l", "link", "r", "route", "n", "neigh", "rule" };

    /// <summary>
    ///     Read commands and their read options: allowlist, any other option counts as "may change". Words without
    ///     "-" (path, name, number) are neutral, except for commands that take none.
    /// </summary>
    private static readonly Dictionary<string, Func<string[], bool>> _ReadOnly = new(StringComparer.Ordinal)
    {
        ["cat"] = Options("nAbeEsTv"),
        ["ls"] = Options("lahAtrSdR1iFnGcu", "color,human-readable,all,almost-all,time-style,full-time,sort"),
        ["df"] = Options("hHTilakmPxt", "output,total,type,human-readable,inodes,local"),
        ["du"] = Options("shacxdkmbL", "max-depth,summarize,human-readable,apparent-size,total"),
        ["free"] = Options("hmgkbtwsc", "human,si,total,wide,mega,giga,kilo,bytes"),
        ["ps"] = Options("efauxoplwHLCTjFMyAN", "forest,sort,format,no-headers,pid,ppid"),
        ["uptime"] = Options("ps", "pretty,since", positional: false),
        // "swapon --show" / "-s" read; "swapon /dev/sdb2", "swapon -a" enable a swap: only the read, without a device.
        ["swapon"] = args => args.Any(a => a is "-s" or "--summary" or "--show" || a.StartsWith("--show=", StringComparison.Ordinal))
            && args.All(a => a is "-s" or "--summary" or "--show" or "--bytes" or "--noheadings" or "--raw" or "-h" or "--help" or "-V" or "--version"
                || a.StartsWith("--show=", StringComparison.Ordinal)),
        ["grep"] = Options(GrepLetters, GrepLongs), ["egrep"] = Options(GrepLetters, GrepLongs),
        ["tail"] = Options("nfFcqv", "lines,follow,bytes,quiet,retry"),
        ["head"] = Options("ncqv", "lines,bytes,quiet"),
        ["less"] = Options("SRNiXF"),
        ["wc"] = Options("lwcmL", "lines,words,bytes,chars,max-line-length"),
        ["sort"] = Options("nrkthufbgVMsz", "numeric-sort,reverse,key,field-separator,human-numeric-sort,unique,version-sort"),
        ["uniq"] = args => Options("cduiD", "count,repeated,unique,ignore-case")(args) && args.Count(a => !a.StartsWith('-')) <= 1,
        ["journalctl"] = Options("unfbexkprqoaSUgtmF",
            "since,until,unit,lines,no-pager,boot,priority,follow,reverse,output,list-boots,disk-usage,grep,utc,identifier,system,user,dmesg,catalog,all,quiet,no-hostname,pager-end,merge,field,case-sensitive,output-fields"),
        ["dmesg"] = Options("THxkuwetLrlf", "ctime,human,decode,kernel,userspace,follow,level,facility,time-format,color,notime,raw"),
        ["ping"] = Options("cWwqn46isI"),
        ["ss"] = Options("tulnpaemoisx46rwH", "tcp,udp,listening,numeric,processes,all,extended,memory,options,info,summary,unix,ipv4,ipv6,resolve"),
        ["lsblk"] = Options("fabdlopSmnJPrtOzeix", "output,fs,json,list,paths,nodeps,all,bytes,noheadings,raw,tree,topology,scsi"),
        ["lsof"] = Options("inPputcalws"),
        ["top"] = Options("bndcHpui1oweE"),
        ["htop"] = Options("upCtsdH", "user,pid,tree,sort-key,delay,no-color"),
        ["date"] = Date,
        ["hostname"] = Options("fiIsdAa", "fqdn,ip-address,all-ip-addresses,short,domain,all-fqdns,alias", positional: false),
        ["whoami"] = Options("", positional: false),
        ["id"] = Options("ugGnrz", "user,group,groups,name,real"),
        ["dig"] = Options("x46tcqp"),
        ["nslookup"] = Options(""),
        ["traceroute"] = Options("nITmqw46pU"),
        ["mtr"] = Options("rwcnbz46uTi", "report,report-wide,report-cycles,no-dns,show-ips,aslookup,tcp,udp,interval"),
        ["curl"] = Options("sSkILvifm46w", "silent,show-error,insecure,head,location,verbose,include,fail,max-time,connect-timeout,write-out,ipv4,ipv6"),
        ["pveversion"] = Options("v", "verbose", positional: false),
        ["pvereport"] = Options("", positional: false),
        ["qm-status"] = Options(""),
        // An awk program can run a command: "system" and "getline" count as "may change" (">" and "|" already do).
        ["awk"] = args => Options("Fv", "field-separator,assign")(args)
            && !args.Any(a => a.Contains("system", StringComparison.Ordinal) || a.Contains("getline", StringComparison.Ordinal)),
        ["cut"] = Options("dfcbsz", "delimiter,fields,characters,bytes,only-delimited,output-delimiter,complement"),
        ["find"] = args => args.All(a => Neutral(a) || _FindReads.Contains(a)),
        ["stat"] = Options("cfLt", "format,printf,file-system,dereference,terse"),
        ["findmnt"] = Options("lnotrDTSsfaAuJPbceikMNRUvx",
            "list,noheadings,output,types,raw,df,target,source,first-only,all,ascii,json,pairs,bytes,evaluate,invert,kernel,mountpoint,real,submounts,verbose,verify,tree"),
        ["mount"] = args => args.Length == 0,
        ["blkid"] = Options("ospiltULk", "output,match-tag,probe,info,list-one,match-token,label,uuid"),
        ["smartctl"] = Options("aiHAxcljdq", "all,info,health,attributes,xall,capabilities,log,json,device,scan"),
        ["iostat"] = Options("xdkmctyzhNp", "human,dec,pretty"),
        ["vmstat"] = Options("adfmnsDpStwy", "active,disk,forks,slabs,stats,partition,unit,timestamp,wide"),
        ["nproc"] = Options("", "all", positional: false),
        ["lscpu"] = Options("aebcpJxyB", "extended,parse,json,all,online,offline,bytes,hex"),
        ["lspci"] = Options("vkntDsdmqxbP"),
        ["ip"] = Ip,
        ["getent"] = Options("s", "service"),
        ["openssl"] = args => args.Length > 0 && args[0] is "x509" or "s_client" or "verify" or "version"
            && args[1..].All(a => Neutral(a) || _OpenSslReads.Contains(a)),
        ["timedatectl"] = args => args is [] or ["status"] or ["show"] or ["list-timezones"] or ["timesync-status"] or ["show-timesync"],
        ["chronyc"] = args => args.All(_ChronycReads.Contains),
        ["pveperf"] = Options(""),
        ["lvs"] = Options(LvmLetters, LvmLongs), ["vgs"] = Options(LvmLetters, LvmLongs), ["pvs"] = Options(LvmLetters, LvmLongs)
    };

    /// <summary>Allowed words: short options (letters from <paramref name="letters" />, digits) or long ones ("--name", "--name=value"); without "-" if <paramref name="positional" />.</summary>
    private static Func<string[], bool> Options(string letters, string longs = "", bool positional = true)
    {
        var names = longs.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        return args => args.All(a => Neutral(a)
            ? positional
            : a.StartsWith("--", StringComparison.Ordinal)
                ? names.Contains(a[2..].Split('=')[0])
                : a[1..].All(c => char.IsAsciiDigit(c) || letters.Contains(c, StringComparison.Ordinal)));
    }

    /// <summary>Word that is not an option: no leading "-", or a negative number ("-mtime -2", "tail -50").</summary>
    private static bool Neutral(string word) => !word.StartsWith('-') || (word.Length > 1 && word[1..].All(char.IsAsciiDigit));

    /// <summary>"date", "date +%s", "date -u", "date -d @1700000000": never a date to set.</summary>
    private static bool Date(string[] args) =>
        args.Select((a, i) => a.StartsWith('+') || a is "-u" or "-R" or "-I" or "--utc" or "--rfc-email" or "--iso-8601" or "-d" or "--date"
                || (i > 0 && args[i - 1] is "-d" or "--date"))
            .All(ok => ok);

    /// <summary>"ip [options] object [show|list|ls] …"; "ip route get" reads too; any other action (add, set, del, flush) counts as "may change".</summary>
    private static bool Ip(string[] args)
    {
        var rest = args.SkipWhile(_IpOptions.Contains).ToArray();
        if (rest.Length == 0)
            return true;
        return _IpObjects.Contains(rest[0])
               && (rest.Length == 1 || rest[1] is "show" or "list" or "ls" || (rest[1] == "get" && rest[0] is "r" or "route"))
               && rest.Skip(2).All(Neutral);
    }

    private static readonly Dictionary<string, HashSet<string>> _ReadOnlySub = new(StringComparer.Ordinal)
    {
        ["qm"] = ["status", "config", "list", "pending", "showcmd", "listsnapshot"],
        ["pct"] = ["status", "config", "list", "pending", "listsnapshot", "df"],
        ["pvesm"] = ["status", "list", "path"],
        ["pvecm"] = ["status", "nodes", "expected-votes-status"],
        ["pvesh"] = ["get", "ls"],
        ["pvenode"] = ["config", "cert", "task"],
        ["ceph"] = ["status", "-s", "health", "df", "osd", "pg", "mon", "versions", "-w"],
        ["systemctl"] = ["status", "is-active", "is-enabled", "is-failed", "list-units", "show"],
        ["zpool"] = ["status", "list", "iostat"],
        ["zfs"] = ["list", "get"],
        ["proxmox-backup-manager"] = ["remote", "datastore", "sync-job", "verify-job", "prune-job", "task", "versions", "cert"],
        ["proxmox-backup-client"] = ["list", "snapshot", "status"],
        ["docker"] = ["ps", "logs", "inspect", "images", "stats", "info", "version"],
        ["apt"] = ["list", "policy", "show"],
        ["ha-manager"] = ["status", "config"],
        ["corosync-cfgtool"] = ["-s"]
    };

    /// <summary>
    ///     "tool subcommand" followed by its own action: alone, or followed by a word from this list (empty: alone). The other subcommands take
    ///     only numbers, paths or read options.
    /// </summary>
    private static readonly Dictionary<string, HashSet<string>> _ReadOnlyNext = new(StringComparer.Ordinal)
    {
        ["corosync-cfgtool -s"] = [],
        ["ceph -s"] = [], ["ceph -w"] = [], ["ceph status"] = [], ["ceph versions"] = [],
        ["ceph health"] = ["detail"],
        ["ceph df"] = ["detail"],
        ["ceph osd"] = ["tree", "df", "stat", "dump", "ls", "perf", "metadata", "find", "utilization", "blocked-by"],
        ["ceph pg"] = ["stat", "dump", "dump_stuck", "ls", "ls-by-osd", "ls-by-pool", "query"],
        ["ceph mon"] = ["stat", "dump"],
        ["pvenode config"] = ["get"],
        ["pvenode cert"] = ["info"],
        ["pvenode task"] = ["list", "log", "status"],
        ["proxmox-backup-client snapshot"] = ["list"],
        ["proxmox-backup-manager remote"] = ["list", "show"],
        ["proxmox-backup-manager datastore"] = ["list", "show"],
        ["proxmox-backup-manager sync-job"] = ["list", "show"],
        ["proxmox-backup-manager verify-job"] = ["list", "show"],
        ["proxmox-backup-manager prune-job"] = ["list", "show"],
        ["proxmox-backup-manager task"] = ["list", "log"],
        ["proxmox-backup-manager cert"] = ["info"]
    };

    private static string Title(string title)
    {
        var clean = TextRules.Spaces().Replace(title.Replace("**", "", StringComparison.Ordinal).Replace("`", "", StringComparison.Ordinal), " ").Trim(' ', '*', '_', ':', '-');
        return TextRules.Cut(clean, MaxTitle);
    }

    private static string Word(string value) => value.Trim().Trim('*', '_', '`', '.', ' ', '«', '»', '"').Trim().ToLowerInvariant();

    // Solution line, surrounding Markdown formatting tolerated ("- **ACTION:** …", "1. `COMMANDE: …`").
    [GeneratedRegex(@"^[ \t>*_`-]*(?:\d+[.)][ \t]*)?[*_`]*(?<kind>ACTION|COMMANDE|LIEN)[*_`]*[ \t]*:[ \t*_]*(?<rest>.*?)[ \t]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SolutionLine();

    // "… Relancez-la. ACTION: demarrer": uppercase only ("action :" within a sentence remains text).
    [GeneratedRegex(@"[ \t]+[*_`]*ACTION[*_`]*[ \t]*:[ \t*_`]*[\w-]+[ \t*_`.]*$", RegexOptions.CultureInvariant)]
    private static partial Regex ActionAtEnd();

    // "&" alone (background) and a line break also separate two commands.
    [GeneratedRegex(@"\|\||&&|[|;&\r\n]")]
    private static partial Regex CommandSplit();
}
