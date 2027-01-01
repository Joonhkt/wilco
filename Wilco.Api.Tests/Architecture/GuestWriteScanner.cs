using System.Text;
using System.Text.RegularExpressions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Architecture;

/// <summary>
///     Analysis of the Wilco.Api sources, method by method: each call that hits a machine (write action of <see cref="IGuestOperationsService" />
///     on a typed receiver, or direct Proxmox write on a VM path) must go through the identity gate before it, in the same method and the
///     same job step; otherwise the method is in a named list (file:method) with its reason. Comments are removed before any
///     search; the gate is recognized by its type (<see cref="IGuestGate" />, ToolGate), never by a method name alone.
/// </summary>
internal static partial class GuestWriteScanner
{
    /// <summary>Reads and confirmations of the operations service (in addition to the "Get…"): any other member of the interface counts as a write.</summary>
    private static readonly HashSet<string> _Reads = new(StringComparer.Ordinal)
    {
        "LiveStateAsync", "CutCopyAsync", "CheckMigrationAsync", "CaptureIdentityAsync", "ConfirmShownAsync", "EnsureSameGuestAsync", "EnsureRestartedAsync", "EnsureStoppedAsync", "EnsureBackupShownAsync", "EnsureBackupOwnedAsync", "IsBackupProvenAsync", "DumpCloudInitAsync",
        "PlanSnapshotLastAsync", "PreviewFirewallProfilesAsync", "PendingPutBackAsync", "RunningTargetsAsync", "WaitUnlockedAsync", "RelocationNetworkAsync",
        // Console: vncproxy of the arming allow list, no write on the machine.
        "OpenConsoleAsync", "OpenClientConsoleAsync"
    };

    /// <summary>Creations under a new number (no existing machine hit): the source of a clone is only read.</summary>
    private static readonly HashSet<string> _Creates = new(StringComparer.Ordinal)
    {
        "CreateVmAsync", "CreateContainerAsync", "CloneAsync", "CloneTemplateAsync", "RestoreToNewAsync"
    };

    /// <summary>Write actions: any member of the interface that is neither a read nor a creation (a new member is a write by default).</summary>
    public static IReadOnlySet<string> Writes { get; } = typeof(IGuestOperationsService).GetMethods().Select(m => m.Name)
        .Where(n => !n.StartsWith("Get", StringComparison.Ordinal) && !_Reads.Contains(n) && !_Creates.Contains(n)).ToHashSet(StringComparer.Ordinal);

    /// <summary>Sources of the write surface itself (internal calls there have no receiver).</summary>
    private static bool IsSurface(string path) => Path.GetFileName(path).StartsWith("GuestOperationsService", StringComparison.Ordinal);

    [GeneratedRegex(@"^    (?:public|private|internal|protected)\b[^\n;=]*?(?<=\s)(\w+)\s*(?:<[^()\n]*>)?\s*\(", RegexOptions.Multiline)]
    private static partial Regex Member();

    [GeneratedRegex(@"\b(?:class|record|interface|struct)\s+(\w+)")]
    private static partial Regex TypeName();

    /// <summary>Top-level type (column 0, file-scoped namespace): each file is split into one chunk per declared type.</summary>
    [GeneratedRegex(@"^(?:(?:public|internal|private|protected|sealed|static|abstract|partial|readonly|file|ref|unsafe|new)\s+)*(?:class|record|interface|struct)\s+(\w+)",
        RegexOptions.Multiline)]
    private static partial Regex TopType();

    /// <summary>
    ///     Local function ("async Task&lt;string?&gt; KillAsync(CancellationToken token) => …") or lambda stored in a variable
    ///     ("Func&lt;…&gt; kill = async token => …"): its body runs when it is called, maybe in a step much later.
    /// </summary>
    [GeneratedRegex(@"^ {8,}(?:static\s+)?(?:async\s+)?(?:Task|ValueTask|void|IEnumerable|IAsyncEnumerable|Func|Action)\b[^=;\n(]*\s\w+\s*\(|\b\w+\s*=\s*(?:async\s+)?(?:\w+|\([^()]*\))\s*=>",
        RegexOptions.Multiline)]
    private static partial Regex LocalBody();

    [GeneratedRegex(@"\bI?GuestOperationsService\??\s+(\w+)\b")]
    private static partial Regex GuestsId();

    /// <summary>Service stored in a variable without a type ("var ops = sp.GetRequiredService&lt;IGuestOperationsService&gt;()").</summary>
    [GeneratedRegex(@"\b(\w+)\s*=\s*[^;=]*\bI?GuestOperationsService\b")]
    private static partial Regex GuestsVar();

    /// <summary>Write client stored in a variable ("var writer = clients.CreateWriter(dc)").</summary>
    [GeneratedRegex(@"\b(\w+)\s*=\s*[^;=]*\bCreateWriter\(")]
    private static partial Regex WriterVar();

    /// <summary>VM path stored in a variable ("var path = $"nodes/{node}/qemu/{vmId}"").</summary>
    [GeneratedRegex(@"\b(\w+)\s*=\s*[^;]*(?:/qemu/|/lxc/|context\.Path|\{kind\}|GuestPath)")]
    private static partial Regex PathVar();

    [GeneratedRegex(@"\b(?:IGuestGate|ToolGate)\??\s+(\w+)\b")]
    private static partial Regex GateId();

    [GeneratedRegex(@"\bTask<(?:IGuestGate|ToolGate)>\s+(\w+)\s*\(")]
    private static partial Regex GateFactory();

    [GeneratedRegex(@"\b(?:IProxmoxClient|ProxmoxClient)\??\s+(\w+)\b")]
    private static partial Regex ClientId();

    [GeneratedRegex(@"\.(PostAsync|PutAsync|DeleteAsync)\(([^,;]*)")]
    private static partial Regex RawWrite();

    [GeneratedRegex(@"/qemu/|/lxc/|context\.Path|\{kind\}|ha/resources|GuestPath")]
    private static partial Regex GuestPath();

    /// <summary>
    ///     What leaves a request: job step ("new JobStep(" or target-typed "new(" with a lambda), background task, wait, loop over
    ///     several targets (including Task.WhenAll and ForEachAsync), queue.
    /// </summary>
    [GeneratedRegex(@"new JobStep\(|\bnew\s*\((?=[^;]*=>)|Task\.Run\(|\bStartAsync\(|Task\.Delay\(|\bforeach\s*\(|\bfor\s*\(|\bwhile\s*\(|\.WaitAsync\(|Parallel\.|\bEnqueue\(|Task\.WhenAll\(|\.ForEachAsync\(")]
    private static partial Regex Deferred();

    /// <summary>
    ///     Start of a step ("new JobStep(", target-typed "new(" with a lambda) or what separates the gate from the action: loop, wait. The gate
    ///     must be passed after the last of these markers before the action (same step, same loop iteration, no wait between the two).
    /// </summary>
    [GeneratedRegex(@"new JobStep\(|\bnew\s*\((?=[^;]*=>)|Task\.Delay\(|\bforeach\s*\(|\bfor\s*\(|\bwhile\s*\(|\.WaitAsync\(|\.Select\(\s*(?:async\s*)?\(?\s*\w+\s*\)?\s*=>")]
    private static partial Regex Barrier();

    /// <summary>A call found: file, method, action, line, and whether the method leaves the request (job, background, wait, loop).</summary>
    internal sealed record Site(string Path, string Method, string Call, int Line, bool Deferred, bool Gated)
    {
        /// <summary>Type that declares the method (partial classes merged).</summary>
        public string Type { get; init; } = "";

        /// <summary>Call of a method of the same type that hits a machine (null: direct action).</summary>
        public string? Via { get; init; }

        public string Key => $"{Path}:{Method}";
    }

    /// <summary>All calls that hit a machine, with the gate seen or not before them.</summary>
    public static IReadOnlyList<Site> Scan(IEnumerable<(string Path, string Source)> files)
    {
        var parsed = files.Select(f => (f.Path, Code: StripComments(f.Source))).Select(f => (f.Path, f.Code, Types: Types(f.Code, f.Path))).ToList();
        // Typed fields and parameters gathered by type, from the declaration of each type (never the first type of the file: an interface
        // declared before the partial class does not hide the primary constructor from the other partial files).
        var byType = parsed.SelectMany(f => f.Types.Select(t => (t.Type, Code: f.Code[t.Start..t.End])))
            .GroupBy(t => t.Type, StringComparer.Ordinal).ToDictionary(g => g.Key, g => string.Join('\n', g.Select(t => t.Code)), StringComparer.Ordinal);
        var contexts = new Dictionary<(string, bool), Context>();
        Context ContextOf(string type, bool surface)
        {
            if (!contexts.TryGetValue((type, surface), out var context))
                contexts[(type, surface)] = context = Build(byType[type], surface);
            return context;
        }

        var sites = new List<Site>();
        foreach (var (path, code, types) in parsed)
        {
            var starts = Member().Matches(code).Select(m => m.Index).ToList();
            foreach (var (from, to, type) in types)
            {
                var c = ContextOf(type, IsSurface(path));
                foreach (var (index, name) in Calls(code, c.Guests, c.Clients, c.Paths, IsSurface(path)).Where(x => x.Index >= from && x.Index < to))
                {
                    if (At(code, starts, index, name, c.Gates, c.Guests, c.Helpers, IsSurface(path)) is { } site)
                        sites.Add(site with { Path = path, Type = type });
                }
            }
        }

        // Calls, from another method of the same type, of a method that hits a machine (up to the fixed point): a helper listed as
        // "immediate" called from a step or a loop is seen at its caller, as a call or as a method group ("new JobStep("x", KillAsync)").
        var hitting = sites.Select(s => (s.Type, s.Method)).ToHashSet();
        var seen = new HashSet<(string, string, int)>();
        bool grown;
        do
        {
            grown = false;
            foreach (var (path, code, types) in parsed.Where(f => !IsSurface(f.Path)))
            {
                var starts = Member().Matches(code).Select(m => m.Index).ToList();
                foreach (var (from, to, type) in types)
                {
                    var names = hitting.Where(h => h.Type == type).Select(h => h.Method).ToHashSet(StringComparer.Ordinal);
                    if (names.Count == 0)
                        continue;
                    var c = ContextOf(type, false);
                    foreach (Match m in Regex.Matches(code[..to], @"(?:(?<![.\w])|\bthis\.)(\w+)(?:\(|(?=\s*[,)\]]))"))
                    {
                        var callee = m.Groups[1].Value;
                        if (m.Index < from || !names.Contains(callee) || !seen.Add((path, callee, m.Index)))
                            continue;
                        if (At(code, starts, m.Groups[1].Index, "→" + callee, c.Gates, c.Guests, c.Helpers, false) is not { } site || site.Method == callee)
                            continue;
                        sites.Add(site with { Path = path, Type = type, Via = callee });
                        grown = hitting.Add((type, site.Method)) || grown;
                    }
                }
            }
        }
        while (grown);

        return sites;
    }

    /// <summary>Receivers and gates of a type (all its parts merged).</summary>
    private sealed record Context(HashSet<string> Guests, HashSet<string> Clients, HashSet<string> Paths, HashSet<string> Gates, HashSet<string> Helpers);

    private static Context Build(string all, bool surface)
    {
        var guests = Ids(GuestsId(), all);
        guests.UnionWith(Ids(GuestsVar(), all));
        var clients = Ids(ClientId(), all);
        clients.UnionWith(Ids(WriterVar(), all));
        var factories = Ids(GateFactory(), all);
        var gates = Ids(GateId(), all);
        gates.UnionWith(Regex.Matches(all, @"\b(\w+)\s*=\s*(?:new ToolGate\(|await\s+(?:[\w.]+\.)?(\w+)\()").Where(m => !m.Groups[2].Success
            || m.Groups[2].Value == "ConfirmShownAsync" || factories.Contains(m.Groups[2].Value)).Select(m => m.Groups[1].Value));
        return new Context(guests, clients, Ids(PathVar(), all), gates, GatedHelpers(Members(all), gates, guests, surface));
    }

    /// <summary>Chunks of the file, one per top-level type (the first starts at the beginning of the file); without a top-level type, the whole file.</summary>
    private static List<(int Start, int End, string Type)> Types(string code, string path)
    {
        var tops = TopType().Matches(code).Select(m => (Index: m.Index, Name: m.Groups[1].Value)).ToList();
        if (tops.Count == 0)
            return [(0, code.Length, TypeName().Match(code) is { Success: true } t ? t.Groups[1].Value : path)];
        return [.. tops.Select((t, i) => (i == 0 ? 0 : t.Index, i + 1 < tops.Count ? tops[i + 1].Index : code.Length, t.Name))];
    }

    /// <summary>Call site at <paramref name="index" />: enclosing method, line, deferred or not, gate passed since the last marker.</summary>
    private static Site? At(string code, List<int> starts, int index, string name, HashSet<string> gates, HashSet<string> guests, HashSet<string> helpers,
        bool surface)
    {
        var start = starts.LastOrDefault(i => i < index, -1);
        if (start < 0)
            return null;
        var header = Member().Match(code, start);
        var method = header.Groups[1].Value;
        if (index < header.Index + header.Length)
            return null;
        var end = starts.FirstOrDefault(i => i > index, code.Length);
        var body = code[start..end];
        // Gate looked for after the last start of a step, loop or await before the action (a gate passed once at the top does not count
        // for an action written after an await or inside a loop over other numbers).
        var barrier = Barrier().Matches(code[start..index]).LastOrDefault() is { } b ? start + b.Index : start;
        // Local function or lambda in a variable that holds the action: its gate must be in its body (a gate at launch does not count
        // for a step that calls it later).
        foreach (Match fn in LocalBody().Matches(code[start..index]))
        {
            if (start + fn.Index > barrier && StatementEnd(code, start + fn.Index) > index)
                barrier = start + fn.Index;
        }

        var before = code[barrier..index];
        return new Site("", method, name, code[..index].Count(c => c == '\n') + 1, Deferred().IsMatch(body), IsGate(before, gates, guests, helpers, surface));
    }

    /// <summary>End of the statement that starts before <paramref name="from" />: closing ";" or "}" at level 0.</summary>
    private static int StatementEnd(string code, int from)
    {
        var depth = 0;
        for (var i = from; i < code.Length; i++)
        {
            switch (code[i])
            {
                case '(' or '[' or '{':
                    depth++;
                    break;
                case ')' or ']' or '}':
                    if (--depth < 0)
                        return i;
                    if (depth == 0 && code[i] == '}')
                        return i;
                    break;
                case ';' when depth == 0:
                    return i;
            }
        }

        return code.Length;
    }

    /// <summary>
    ///     Defects: call without a gate and not in the list; method in the immediate-actions list that leaves the request; list entry with no call
    ///     (stale).
    /// </summary>
    public static IEnumerable<string> Faults(IReadOnlyList<Site> sites, IReadOnlyDictionary<string, string> immediate, IReadOnlyDictionary<string, string> proven,
        bool checkStale = true)
    {
        // "Immediate" methods that hit without a gate, and their callers that are immediate too (fixed point): called from a deferred context
        // (step, loop, background), it is the caller that must pass the gate or be listed.
        var instant = sites.Where(s => s.Via is null && !s.Gated && immediate.ContainsKey(s.Key)).Select(s => (s.Type, s.Method)).ToHashSet();
        bool grown;
        do
        {
            grown = false;
            foreach (var via in sites.Where(s => s.Via is not null && !s.Gated && !s.Deferred && instant.Contains((s.Type, s.Via))))
                grown = instant.Add((via.Type, via.Method)) || grown;
        }
        while (grown);

        foreach (var via in sites.Where(s => s.Via is not null && !s.Gated && s.Deferred && instant.Contains((s.Type, s.Via!)) && !proven.ContainsKey(s.Key)))
            yield return $"{via.Path} : {via.Method} appelle {via.Via} (listée « immédiate ») depuis une étape, une boucle ou le fond, sans porte (ligne {via.Line})";

        foreach (var site in sites.Where(s => s.Via is null && !s.Gated))
        {
            if (immediate.ContainsKey(site.Key))
            {
                if (site.Deferred)
                    yield return $"{site.Path} : {site.Method} listée « immédiate » mais sort de la requête (job, fond, attente ou boucle) : {site.Call} ligne {site.Line}";
            }
            else if (!proven.ContainsKey(site.Key))
                yield return $"{site.Path} : {site.Method} : {site.Call} sans porte{(site.Deferred ? " [différé]" : "")} (ligne {site.Line})";
        }

        if (!checkStale)
            yield break;
        var keys = sites.Where(s => !s.Gated).Select(s => s.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var stale in immediate.Keys.Concat(proven.Keys).Where(k => !keys.Contains(k)))
            yield return $"{stale} : entrée de liste sans geste sans porte, à retirer";
    }

    private static HashSet<string> Ids(Regex regex, string code) =>
        regex.Matches(code).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);

    /// <summary>Calls that hit a machine: write action on a typed receiver (or with no receiver in the surface), Proxmox write on a VM path.</summary>
    private static IEnumerable<(int Index, string Name)> Calls(string code, HashSet<string> guests, HashSet<string> clients, HashSet<string> paths, bool surface)
    {
        foreach (Match m in Regex.Matches(code, @"(?:\b(\w+)\s*\??\.\s*)?\b(\w+Async)\("))
        {
            var name = m.Groups[2].Value;
            if (!Writes.Contains(name))
                continue;
            if (m.Groups[1].Success ? guests.Contains(m.Groups[1].Value) || m.Groups[1].Value == "this" && surface : surface && IsCall(code, m.Index))
                yield return (m.Index, name);
        }

        foreach (Match m in RawWrite().Matches(code))
        {
            var receiver = code[Math.Max(0, m.Index - 80)..m.Index];
            var target = m.Groups[2].Value;
            if ((GuestPath().IsMatch(target) || Regex.Match(target, @"^\s*(\w+)\b") is { Success: true } v && paths.Contains(v.Groups[1].Value)) && !m.Groups[2].Value.Contains("agent/ping", StringComparison.Ordinal) && (Regex.IsMatch(receiver, @"CreateWriter\([^;]*\)\s*$") || clients.Any(c => receiver.EndsWith(c, StringComparison.Ordinal))
                    || Regex.IsMatch(receiver, @"\bw$")))
                yield return (m.Index, m.Groups[1].Value + " " + m.Groups[2].Value.Trim());
        }
    }

    /// <summary>Call (and not a "Type Name(" declaration): preceded by await, return, =>, an operator or an opening.</summary>
    private static bool IsCall(string code, int index)
    {
        var before = code[Math.Max(0, index - 12)..index].TrimEnd();
        return before.EndsWith("=>", StringComparison.Ordinal) || Regex.IsMatch(before, @"(?:\bawait|\breturn|[(=,?:!&|{;])$");
    }

    /// <summary>Gate passed within <paramref name="before" />: PassAsync on a typed gate receiver, the service's EnsureSameGuestAsync, or a helper method that passes it.</summary>
    private static bool IsGate(string before, HashSet<string> gates, HashSet<string> guests, HashSet<string> helpers, bool surface)
    {
        foreach (Match m in Regex.Matches(before, @"(\w+|\))\s*\??\.\s*PassAsync\("))
        {
            if (Swallowed(before, m.Index))
                continue;
            if (m.Groups[1].Value != ")")
            {
                if (gates.Contains(m.Groups[1].Value))
                    return true;
                continue;
            }

            // (run.Gate ?? throw …).PassAsync( : parenthesized receiver whose first member is a typed gate.
            var open = Open(before, m.Groups[1].Index);
            if (open >= 0 && Regex.Match(before[(open + 1)..], @"^\s*(?:\w+\.)*(\w+)") is { Success: true } r && gates.Contains(r.Groups[1].Value))
                return true;
        }

        if (Regex.Matches(before, @"(?:\b(\w+)\s*\??\.\s*)?\bEnsureSameGuestAsync\(").Any(m => m.Groups[1].Success ? guests.Contains(m.Groups[1].Value) : surface))
            return true;
        return Regex.Matches(before, @"(?<![.\w])(\w+)\(").Any(m => helpers.Contains(m.Groups[1].Value));
    }

    /// <summary>
    ///     Gate refusal swallowed: the gate at <paramref name="at" /> is inside a "try" one of whose "catch" blocks (before the action) has neither
    ///     return nor throw: the action goes through after the refusal.
    /// </summary>
    private static bool Swallowed(string before, int at)
    {
        foreach (Match t in Regex.Matches(before[..at], @"\btry\s*\{"))
        {
            var next = BlockEnd(before, t.Index + t.Length) + 1;
            if (next <= at || next >= before.Length)
                continue;
            while (Regex.Match(before[next..], @"^\s*catch\b[^{]*\{") is { Success: true } c)
            {
                var body = next + c.Index + c.Length;
                var end = BlockEnd(before, body);
                if (end >= before.Length)
                    break;
                if (!Regex.IsMatch(before[body..end], @"\breturn\b|\bthrow\b"))
                    return true;
                next = end + 1;
            }
        }

        return false;
    }

    /// <summary>Brace that closes the block opened just before <paramref name="from" /> (text length if it is not there).</summary>
    private static int BlockEnd(string code, int from)
    {
        var depth = 0;
        for (var i = from; i < code.Length; i++)
        {
            if (code[i] == '{')
                depth++;
            else if (code[i] == '}' && --depth < 0)
                return i;
        }

        return code.Length;
    }

    private static int Open(string text, int close)
    {
        var depth = 0;
        for (var i = close; i >= 0; i--)
        {
            depth += text[i] switch { ')' => 1, '(' => -1, _ => 0 };
            if (depth == 0)
                return i;
        }

        return -1;
    }

    private static List<(string Name, string Body)> Members(string code)
    {
        var starts = Member().Matches(code).ToList();
        return starts.Select((m, i) =>
        {
            // Body bounded to the member itself (closing brace at indentation 4, or the final ";" of a "=>" member): never the text that follows.
            var next = i + 1 < starts.Count ? starts[i + 1].Index : code.Length;
            var from = m.Index + m.Length;
            var block = code.IndexOf("\n    {", from, StringComparison.Ordinal);
            var arrow = code.IndexOf(";\n", from, StringComparison.Ordinal);
            var end = block >= 0 && (arrow < 0 || block < arrow) ? code.IndexOf("\n    }", block + 1, StringComparison.Ordinal) : arrow;
            return (m.Groups[1].Value, code[from..Math.Min(next, end < 0 ? next : end + 1)]);
        }).ToList();
    }

    /// <summary>
    ///     Never the gate of a method that goes through them: the first compares the machine with that of just before a wait, inside every write, not
    ///     with the one confirmed; the second passes the gate for its own deletions, on one answer among others.
    /// </summary>
    private static readonly string[] _OwnGate = ["WaitInJobAsync", "DeleteBlockingSnapshotsAsync"];

    /// <summary>Methods of the type that pass the gate (up to the fixed point: a helper that calls a gated helper is one).</summary>
    private static HashSet<string> GatedHelpers(List<(string Name, string Body)> members, HashSet<string> gates, HashSet<string> guests, bool surface)
    {
        var helpers = new HashSet<string>(StringComparer.Ordinal);
        bool grown;
        do
        {
            grown = false;
            foreach (var (name, body) in members)
                if (!_OwnGate.Contains(name) && !helpers.Contains(name) && !Writes.Contains(name) && IsGate(body, gates, guests, helpers, surface))
                    grown = helpers.Add(name) || grown;
        }
        while (grown);

        return helpers;
    }

    /// <summary>
    ///     Source without comments (// and /* */), strings kept (regular, verbatim, interpolated with their holes, raw): a comment
    ///     never passes the gate, a "//" inside a string does not hide what follows. Line breaks are kept (line numbers stay right).
    /// </summary>
    public static string StripComments(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var output = new StringBuilder(source.Length);
        // Stack of open interpolated strings: (verbatim, braces open in the current hole).
        var holes = new Stack<(bool Verbatim, int Braces)>();
        var i = 0;
        while (i < source.Length)
        {
            var c = source[i];
            var next = i + 1 < source.Length ? source[i + 1] : '\0';
            if (holes.Count > 0 && c == '}' && holes.Peek().Braces == 0)
            {
                var (verbatim, _) = holes.Pop();
                output.Append(c);
                i = String(source, i + 1, verbatim, true, output, holes);
                continue;
            }

            if (holes.Count > 0 && c is '{' or '}')
            {
                var (verbatim, braces) = holes.Pop();
                holes.Push((verbatim, braces + (c == '{' ? 1 : -1)));
            }

            if (c == '/' && next == '/')
            {
                while (i < source.Length && source[i] != '\n')
                    i++;
                continue;
            }

            if (c == '/' && next == '*')
            {
                var close = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                var stop = close < 0 ? source.Length : close + 2;
                output.Append('\n', source[i..stop].Count(ch => ch == '\n'));
                i = stop;
                continue;
            }

            if (c == '"' && next == '"' && i + 2 < source.Length && source[i + 2] == '"')
            {
                var close = source.IndexOf("\"\"\"", i + 3, StringComparison.Ordinal);
                var stop = close < 0 ? source.Length : close + 3;
                output.Append(source, i, stop - i);
                i = stop;
                continue;
            }

            if (c == '\'')
            {
                var j = i + 1;
                while (j < source.Length && source[j] != '\'')
                    j += source[j] == '\\' ? 2 : 1;
                output.Append(source, i, Math.Min(j + 1, source.Length) - i);
                i = j + 1;
                continue;
            }

            var prefix = c == '$' || c == '@' ? (next == '$' || next == '@' ? 2 : 1) : 0;
            if (prefix > 0 && i + prefix < source.Length && source[i + prefix] == '"' || c == '"')
            {
                var head = source.Substring(i, c == '"' ? 0 : prefix);
                output.Append(source, i, head.Length + 1);
                i = String(source, i + head.Length + 1, head.Contains('@', StringComparison.Ordinal), head.Contains('$', StringComparison.Ordinal), output, holes);
                continue;
            }

            output.Append(c);
            i++;
        }

        return output.ToString();
    }

    /// <summary>Body of a string from <paramref name="i" />: copied up to the closing quote, or up to an interpolation hole (pushed).</summary>
    private static int String(string source, int i, bool verbatim, bool interpolated, StringBuilder output, Stack<(bool, int)> holes)
    {
        while (i < source.Length)
        {
            var c = source[i];
            if (!verbatim && c == '\\' && i + 1 < source.Length)
            {
                output.Append(source, i, 2);
                i += 2;
                continue;
            }

            if (c == '"' && verbatim && i + 1 < source.Length && source[i + 1] == '"')
            {
                output.Append("\"\"");
                i += 2;
                continue;
            }

            if (interpolated && c is '{' or '}' && i + 1 < source.Length && source[i + 1] == c)
            {
                output.Append(source, i, 2);
                i += 2;
                continue;
            }

            output.Append(c);
            i++;
            if (c == '"')
                return i;
            if (interpolated && c == '{')
            {
                holes.Push((verbatim, 0));
                return i;
            }
        }

        return i;
    }
}
