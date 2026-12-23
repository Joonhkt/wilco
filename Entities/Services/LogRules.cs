using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>A line read, before filtering and grouping: time, host, level, text ("process[pid]: message").</summary>
public sealed record LogEntry(DateTimeOffset At, string Host, LogLineLevel Level, string Message);

/// <summary>
///     Logs, pure core: parsing of lines (node syslog, VM journalctl and Windows, docker logs with
///     timestamps), level from the text, "text" and "field:value" search, grouping of consecutive identical lines, pattern derived
///     from a line, histogram, Top 5 and context.
/// </summary>
public static partial class LogRules
{
    /// <summary>Context lines on either side of a line ("Context").</summary>
    public const int ContextLines = 20;

    /// <summary>Bars of the histogram.</summary>
    public const int Buckets = 24;

    /// <summary>Blocks of a Top.</summary>
    public const int TopCount = 5;

    private const char Separator = '|';

    private static readonly string[] _ShortFormats = ["MMM d HH:mm:ss", "MMM dd HH:mm:ss"];

    /// <summary>Total shown before the reading that just finished, when it finds fewer (the figure drops: we say so); null otherwise.</summary>
    public static int? LoweredFrom(int? before, int? now) => before is { } b && now is { } n && b > n ? b : null;

    /// <summary>
    ///     Proxmox (syslog) returns the FIRST lines since <c>since</c> and their total: beyond <paramref name="lines" />, the reread starts from
    ///     this rank (skipped lines) to return the last ones; null: everything fits in the first reading.
    /// </summary>
    public static int? TailStart(int total, int lines) => total > lines ? total - lines : null;

    // --- Sources ---

    public static string SourceId(LogSourceKind kind, string datacenterId, string name, int vmId = 0) => kind switch
    {
        LogSourceKind.Node => $"n{Separator}{datacenterId}{Separator}{name}",
        LogSourceKind.Vm => $"v{Separator}{datacenterId}{Separator}{vmId.ToString(CultureInfo.InvariantCulture)}",
        _ => $"c{Separator}{datacenterId}{Separator}{vmId.ToString(CultureInfo.InvariantCulture)}{Separator}{name}"
    };

    /// <summary>
    ///     Two sources of the same kind and name (two VMs "test-debian3") are indistinguishable in the list: the label then gets the Id of the
    ///     VM and its node (container: the Id of its VM; node: its datacenter). A unique name stays as is.
    /// </summary>
    public static IReadOnlyList<LogSourceDto> Disambiguate(IReadOnlyList<LogSourceDto> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var duplicated = sources.GroupBy(s => (s.Kind, s.Name)).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        if (duplicated.Count == 0)
            return sources;
        return [.. sources.Select(s => duplicated.Contains((s.Kind, s.Name)) ? s with { Name = Suffixed(s) } : s)];
    }

    private static string Suffixed(LogSourceDto s)
    {
        var parsed = ParseSourceId(s.Id);
        return s.Kind switch
        {
            LogSourceKind.Vm => $"{s.Name} (VM {parsed?.VmId.ToString(CultureInfo.InvariantCulture)}{(s.Node.Length > 0 ? $" · {s.Node}" : "")})",
            LogSourceKind.Container => $"{s.Name} (VM {parsed?.VmId.ToString(CultureInfo.InvariantCulture)})",
            _ => $"{s.Name} ({s.DatacenterName})"
        };
    }

    /// <summary>Reads a source key: kind, datacenter, node or container, VM; null if it is malformed.</summary>
    public static (LogSourceKind Kind, string DatacenterId, string Name, int VmId)? ParseSourceId(string? id)
    {
        var parts = (id ?? "").Split(Separator);
        if (parts.Length < 3 || parts[1].Length == 0 || parts[2].Length == 0)
            return null;
        return parts[0] switch
        {
            "n" when parts.Length == 3 => (LogSourceKind.Node, parts[1], parts[2], 0),
            "v" when parts.Length == 3 && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var vm) && vm > 0 => (LogSourceKind.Vm, parts[1], "", vm),
            "c" when parts.Length == 4 && parts[3].Length > 0 && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var host) && host > 0 =>
                (LogSourceKind.Container, parts[1], parts[3], host),
            _ => null
        };
    }

    /// <summary>
    ///     A pattern alert is shown to a limited reader if it targets all sources (none ticked) or at least one source in their scope:
    ///     node = their whole datacenter, VM or container = covered by the command permission (pool unknown here: only a datacenter or VM permission counts).
    /// </summary>
    public static bool AlertVisible(IReadOnlyCollection<string> sources, AccessScope nodes, AccessScope guests)
    {
        if (sources.Count == 0 || (nodes.IsEverything && guests.IsEverything))
            return true;
        return sources.Select(ParseSourceId).Any(p => p is { } s && (s.Kind == LogSourceKind.Node ? nodes.CoversNode(s.DatacenterId, s.Name) || nodes.CoversDatacenter(s.DatacenterId)
            : guests.CoversGuest(s.DatacenterId, s.VmId, null)));
    }

    // --- Analyse ---

    /// <summary>
    ///     Lines of a text log: "Nov 01 14:32:08 host proc[pid]: …" (syslog, journalctl), "2026-11-01T14:32:08+0100 host …"
    ///     (short-iso), "2026-11-01 14:32:08 …" (Windows, without host). The "-- …" headers and lines without a time are skipped. Without a year,
    ///     the year of <paramref name="now" /> (the previous one if the date falls more than a day after); without a time zone, that of <paramref name="offset" />.
    ///     <paramref name="forced" />: imposed level (journalctl -p err: all errors).
    /// </summary>
    public static IReadOnlyList<LogEntry> ParseText(string? text, DateTimeOffset now, TimeSpan offset, LogLineLevel? forced = null) =>
        ParseText(text, now, _ => offset, forced);

    /// <summary>
    ///     Like <see cref="ParseText(string?, DateTimeOffset, TimeSpan, LogLineLevel?)" />, but the offset of lines without a time zone is that of
    ///     <paramref name="zone" /> at the date of each line (a line from before a daylight saving change does not have today's offset).
    /// </summary>
    public static IReadOnlyList<LogEntry> ParseText(string? text, DateTimeOffset now, TimeZoneInfo zone, LogLineLevel? forced = null)
    {
        ArgumentNullException.ThrowIfNull(zone);
        return ParseText(text, now, zone.GetUtcOffset, forced);
    }

    private static IReadOnlyList<LogEntry> ParseText(string? text, DateTimeOffset now, Func<DateTime, TimeSpan> offsetAt, LogLineLevel? forced)
    {
        var entries = new List<LogEntry>();
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0 || line.StartsWith("--", StringComparison.Ordinal))
                continue;
            if (ParseLine(line, now, offsetAt) is { } entry)
                entries.Add(forced is { } level ? entry with { Level = level } : entry);
        }

        return entries;
    }

    /// <summary>Unreadable sources grouped by reason ("3 nodes: Sys.Syslog permission missing from the token"); the missing permission first.</summary>
    public static IReadOnlyList<LogErrorGroup> GroupErrors(IReadOnlyList<LogSourceErrorDto> errors) =>
        [.. errors.GroupBy(e => (e.Reason, e.MissingRight, e.ReadOnly))
            .Select(g => new LogErrorGroup(g.Key.Reason, [.. g.Select(e => e.SourceId)], g.Key.MissingRight, g.Key.ReadOnly))
            .OrderByDescending(g => g.MissingRight)];

    /// <summary>
    ///     Read-only datacenters that prevented the reading (a single message for several sources): one per datacenter, in the order of the
    ///     errors, with its number of sources; the datacenter comes from the source key, never from the reason text.
    /// </summary>
    public static IReadOnlyList<LogReadOnlyDatacenter> ReadOnlyDatacenters(IReadOnlyList<LogSourceErrorDto> errors) =>
        [.. errors.Where(e => e.ReadOnly).Select(e => ParseSourceId(e.SourceId)?.DatacenterId).OfType<string>()
            .GroupBy(id => id, StringComparer.Ordinal).Select(g => new LogReadOnlyDatacenter(g.Key, g.Count()))];

    /// <summary>A line of "docker logs --timestamps": RFC 3339 time (nanoseconds possible), then the text; host = container.</summary>
    public static IReadOnlyList<LogEntry> ParseDocker(string? text, string container)
    {
        var entries = new List<LogEntry>();
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var space = line.IndexOf(' ', StringComparison.Ordinal);
            if (space <= 0)
                continue;
            var stamp = line[..space];
            // .NET reads at most 7 decimals: Docker's nanoseconds are cut off.
            if (stamp.IndexOf('.', StringComparison.Ordinal) is var dot and > 0)
            {
                var end = stamp.IndexOfAny(['Z', '+', '-'], dot);
                var fraction = end < 0 ? stamp[(dot + 1)..] : stamp[(dot + 1)..end];
                stamp = stamp[..(dot + 1)] + fraction[..Math.Min(7, fraction.Length)] + (end < 0 ? "" : stamp[end..]);
            }

            if (!DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
                continue;
            var message = line[(space + 1)..].Trim();
            if (message.Length > 0)
                entries.Add(new LogEntry(at, container, LevelOf(message), message));
        }

        return entries;
    }

    private static LogEntry? ParseLine(string line, DateTimeOffset now, Func<DateTime, TimeSpan> offsetAt)
    {
        // short-iso: 2026-11-01T14:32:08+0100 host rest
        var iso = IsoStamp().Match(line);
        if (iso.Success && DateTimeOffset.TryParse(Normalize(iso.Groups[1].Value), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var isoAt))
            return WithHost(isoAt, line[iso.Length..]);
        // Windows: 2026-11-01 14:32:08 rest (VM local time)
        var win = WindowsStamp().Match(line);
        if (win.Success && DateTime.TryParseExact(win.Groups[1].Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
        {
            var message = line[win.Length..].Trim();
            return message.Length == 0 ? null : new LogEntry(new DateTimeOffset(local, offsetAt(local)), "", LevelOf(message), message);
        }

        // short: Nov 01 14:32:08 host rest
        var shortStamp = ShortStamp().Match(line);
        if (!shortStamp.Success)
            return null;
        var text = TextRules.Spaces().Replace(shortStamp.Groups[1].Value, " ");
        if (!DateTime.TryParseExact(text, _ShortFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            return null;
        var stamp = new DateTime(now.Year, day.Month, day.Day, day.Hour, day.Minute, day.Second, DateTimeKind.Unspecified);
        var at = new DateTimeOffset(stamp, offsetAt(stamp));
        if (at > now.AddDays(1))
        {
            stamp = stamp.AddYears(-1);
            at = new DateTimeOffset(stamp, offsetAt(stamp));
        }
        return WithHost(at, line[shortStamp.Length..]);
    }

    private static string Normalize(string stamp) =>
        // +0100 → +01:00 (DateTimeOffset wants it that way)
        stamp.Length > 5 && stamp[^5] is '+' or '-' && stamp[^3] != ':' ? stamp[..^2] + ":" + stamp[^2..] : stamp;

    private static LogEntry? WithHost(DateTimeOffset at, string rest)
    {
        rest = rest.Trim();
        var space = rest.IndexOf(' ', StringComparison.Ordinal);
        if (space <= 0)
            return null;
        var message = rest[(space + 1)..].Trim();
        return message.Length == 0 ? null : new LogEntry(at, rest[..space], LevelOf(message), message);
    }

    /// <summary>Level from the words of the text: error (error, failed, refused, denied…), warning (warning, timeout…), otherwise info.</summary>
    public static LogLineLevel LevelOf(string message) =>
        ErrorWords().IsMatch(message) ? LogLineLevel.Error : WarningWords().IsMatch(message) ? LogLineLevel.Warning : LogLineLevel.Info;

    /// <summary>Words of an error (syntax common to .NET and RE2: the same expression goes into Loki's LogQL filter).</summary>
    public const string ErrorWordsPattern = @"\b(error|errors|err|failed|failure|fatal|crit|critical|panic|emerg|segfault|refused|denied|unable to|out of memory|oom-kill|exception)\b";

    /// <summary>Words of a warning (same common .NET and RE2 syntax).</summary>
    public const string WarningWordsPattern = @"\b(warn|warning|deprecated|timeout|timed out|retry|retrying|not online|degraded|unreachable)\b";

    // --- Recherche ---

    /// <summary>A parsed search: free texts (all present) and the fields source:, niveau:, hôte: (one of the values of each field).</summary>
    public sealed record LogSearch(IReadOnlyList<string> Terms, IReadOnlyList<string> Sources, IReadOnlyList<LogLineLevel> Levels, IReadOnlyList<string> Hosts)
    {
        public bool IsEmpty => Terms.Count == 0 && Sources.Count == 0 && Levels.Count == 0 && Hosts.Count == 0;
    }

    /// <summary>
    ///     Splits the search: "\"Connection refused\" source:nginx niveau:erreur hôte:pve-paris-1". Quotes for a text with spaces;
    ///     unknown field: kept as text. Levels: erreur/error, avertissement/attention/warning, info.
    /// </summary>
    public static LogSearch ParseSearch(string? search)
    {
        List<string> terms = [], sources = [], hosts = [];
        List<LogLineLevel> levels = [];
        foreach (Match token in SearchToken().Matches(search ?? ""))
        {
            var field = token.Groups["field"].Value.ToLowerInvariant();
            var value = token.Groups["quoted"].Success ? token.Groups["quoted"].Value : token.Groups["word"].Value;
            if (value.Length == 0)
                continue;
            switch (field)
            {
                case "source":
                    sources.Add(value);
                    break;
                case "hôte" or "hote" or "host":
                    hosts.Add(value);
                    break;
                case "niveau" or "level" when LevelWord(value) is { } level:
                    levels.Add(level);
                    break;
                case "":
                    terms.Add(value);
                    break;
                default:
                    terms.Add($"{token.Groups["field"].Value}:{value}");
                    break;
            }
        }

        return new LogSearch(terms, sources, levels, hosts);
    }

    private static LogLineLevel? LevelWord(string value) => value.ToLowerInvariant() switch
    {
        "erreur" or "erreurs" or "error" or "errors" or "err" => LogLineLevel.Error,
        "avertissement" or "attention" or "warning" or "warn" => LogLineLevel.Warning,
        "info" => LogLineLevel.Info,
        _ => null
    };

    /// <summary>Does the line match the search? <paramref name="sourceName" />: displayed name of its source (source: looks for it inside).</summary>
    public static bool Matches(LogSearch search, LogEntry entry, string sourceName)
    {
        ArgumentNullException.ThrowIfNull(search);
        ArgumentNullException.ThrowIfNull(entry);
        return search.Terms.All(t => entry.Message.Contains(t, StringComparison.OrdinalIgnoreCase))
               && (search.Sources.Count == 0 || search.Sources.Any(s => sourceName.Contains(s, StringComparison.OrdinalIgnoreCase)))
               && (search.Hosts.Count == 0 || search.Hosts.Any(h => entry.Host.Contains(h, StringComparison.OrdinalIgnoreCase)))
               && (search.Levels.Count == 0 || search.Levels.Contains(entry.Level));
    }

    /// <summary>
    ///     Lines already read that match the typed search (filter as you type, without rereading the sources); empty search: all of them.
    ///     <paramref name="sourceName" /> gives the displayed name of a source ("source:" looks for it inside).
    /// </summary>
    public static IReadOnlyList<LogLineDto> FilterLines(IReadOnlyList<LogLineDto> lines, LogSearch search, Func<string, string> sourceName)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(search);
        ArgumentNullException.ThrowIfNull(sourceName);
        return [.. lines.Where(l => Matches(search, new LogEntry(l.At, l.Host, l.Level, l.Message), sourceName(l.SourceId)))];
    }

    /// <summary>
    ///     Reason for a failed source next to its chip: without the VM name that the chip already repeats ("t-vm: read failed" becomes
    ///     "read failed"), so that the VM is named only once per line.
    /// </summary>
    public static string ReasonBesideSource(string reason, string? sourceName)
    {
        ArgumentNullException.ThrowIfNull(reason);
        if (string.IsNullOrEmpty(sourceName))
            return reason;
        // The actual reason starts with "VM 216 vm-win1:" (or "CT …"): the number and type precede the chip name.
        var place = PlacePrefix().Match(reason);
        // Two namesakes: the chip shows "name (VM 12 · node)" (Disambiguate) but the reason only repeats the bare name.
        var bare = Decoration().Replace(sourceName, "");
        foreach (var name in bare == sourceName ? new[] { sourceName } : [sourceName, bare])
        foreach (var start in place.Success ? new[] { place.Length, 0 } : [0])
        foreach (var separator in new[] { " : ", ": " })
        {
            var prefix = name + separator;
            if (string.Compare(reason, start, prefix, 0, prefix.Length, StringComparison.OrdinalIgnoreCase) == 0 && reason.Length > start + prefix.Length)
                return reason[(start + prefix.Length)..];
        }

        return reason;
    }

    [GeneratedRegex(@" \([^()]+\)$")]
    private static partial Regex Decoration();

    [GeneratedRegex(@"^(?:VM|CT) \d+ ")]
    private static partial Regex PlacePrefix();

    // --- Regroupement, Top, histogramme, contexte ---

    /// <summary>
    ///     Consecutive identical lines from the same source merged into one ("× 14", the time of the most recent); all sorted from newest
    ///     to oldest, sources interleaved by time. At the same time (log precise to the second), the reading order of the source is
    ///     reversed too: the last one written at the top, never one second the right way up under a reversed list.
    /// </summary>
    public static IReadOnlyList<LogLineDto> Group(IEnumerable<(string SourceId, LogEntry Entry)> lines)
    {
        var groups = new List<(LogLineDto Line, int Rank)>();
        foreach (var source in lines.GroupBy(l => l.SourceId, StringComparer.Ordinal))
        {
            LogLineDto? current = null;
            foreach (var (_, entry) in source.OrderBy(l => l.Entry.At))
            {
                if (current is not null && current.Message == entry.Message && current.Level == entry.Level)
                {
                    current = current with { At = entry.At, Count = current.Count + 1 };
                    continue;
                }

                if (current is not null)
                    groups.Add((current, groups.Count));
                current = new LogLineDto { At = entry.At, SourceId = source.Key, Level = entry.Level, Host = entry.Host, Message = entry.Message };
            }

            if (current is not null)
                groups.Add((current, groups.Count));
        }

        return [.. groups.OrderByDescending(g => g.Line.At).ThenBy(g => g.Line.SourceId, StringComparer.Ordinal).ThenByDescending(g => g.Rank).Select(g => g.Line)];
    }

    /// <summary>
    ///     Actual start of the reading when a source returned <paramref name="maxLines" /> lines (cut to its last ones): the most recent of their
    ///     first times, if it falls after <paramref name="from" />; otherwise <c>null</c> (the whole period is read). Example: 24 h requested, 4 min read.
    /// </summary>
    public static DateTimeOffset? CutFrom(IEnumerable<IReadOnlyList<LogEntry>> reads, int maxLines, DateTimeOffset from)
    {
        DateTimeOffset? cut = null;
        foreach (var entries in reads)
            if (entries.Count >= maxLines && entries.Count > 0 && entries.Min(e => e.At) is var first && first > from && (cut is null || first > cut))
                cut = first;
        return cut;
    }

    /// <summary>Time of a Logs reading: the oldest of the kept readings reused, otherwise <paramref name="now" />.</summary>
    public static DateTimeOffset ReadAt(DateTimeOffset now, IEnumerable<DateTimeOffset?> kept) =>
        kept.Aggregate(now, (oldest, at) => at is { } k && k < oldest ? k : oldest);

    /// <summary>Number of lines per equal slice of the period (histogram bars).</summary>
    public static IReadOnlyList<LogBucketDto> Histogram(IEnumerable<DateTimeOffset> times, DateTimeOffset from, DateTimeOffset to, int buckets = Buckets)
    {
        if (to <= from || buckets < 1)
            return [];
        var step = (to - from) / buckets;
        var counts = new int[buckets];
        foreach (var at in times)
        {
            if (at < from || at > to)
                continue;
            counts[Math.Min(buckets - 1, (int)((at - from) / step))]++;
        }

        return [.. counts.Select((c, i) => new LogBucketDto(from + (step * i), from + (step * (i + 1)), c))];
    }

    /// <summary>The <see cref="TopCount" /> most frequent keys (on a tie, alphabetical order).</summary>
    public static IReadOnlyList<LogTopDto> Top(IEnumerable<(string Key, string Label)> items, int count = TopCount) =>
    [
        .. items.GroupBy(i => i.Key, StringComparer.Ordinal)
            .Select(g => new LogTopDto(g.Key, g.First().Label, g.Count()))
            .OrderByDescending(t => t.Count).ThenBy(t => t.Label, StringComparer.Ordinal)
            .Take(count)
    ];

    /// <summary>Maximum length of the message sent in the "Context" address: a very long line does not exceed the accepted address size.</summary>
    public const int ContextMessageLimit = 400;

    /// <summary>Start of a line's message, as it goes into the "Context" address (the line is found again by this start, its time and its source).</summary>
    public static string ClipContext(string? message) =>
        message is null || message.Length <= ContextMessageLimit ? message ?? "" : message[..(char.IsHighSurrogate(message[ContextMessageLimit - 1]) ? ContextMessageLimit - 1 : ContextMessageLimit)];

    /// <summary>The lines before and after the line found (same time and same start of text), in time order; empty if it is no longer there.</summary>
    public static IReadOnlyList<LogEntry> Context(IReadOnlyList<LogEntry> entries, DateTimeOffset at, string message, int around = ContextLines)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var ordered = entries.OrderBy(e => e.At).ToList();
        var wanted = ClipContext(message);
        var index = ordered.FindLastIndex(e => e.At == at && ClipContext(e.Message) == wanted);
        if (index < 0)
            return [];
        var start = Math.Max(0, index - around);
        return ordered.GetRange(start, Math.Min(ordered.Count, index + around + 1) - start);
    }

    // --- Motif ---

    /// <summary>
    ///     Pattern derived from a line: without the leading "process[pid]: ", each word containing a digit or an "@" (address, account, no., identifier)
    ///     replaced by "*" ("rhost=172.22.0.14" becomes "rhost=*"); consecutive "*" are merged into one.
    /// </summary>
    public static string PatternOf(string message)
    {
        var text = ProcessPrefix().Replace(message ?? "", "").Trim();
        var words = new List<string>();
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var replaced = Variable(word);
            if (replaced == "*" && words.Count > 0 && words[^1] == "*")
                continue;
            words.Add(replaced);
        }

        return string.Join(' ', words);
    }

    private static string Variable(string word)
    {
        if (!word.Any(char.IsDigit) && !word.Contains('@', StringComparison.Ordinal))
            return word;
        var equals = word.IndexOf('=', StringComparison.Ordinal);
        if (equals > 0 && !word[..equals].Any(char.IsDigit))
            return word[..(equals + 1)] + "*";
        // Trailing punctuation kept ("172.18.0.4," → "*,").
        var tail = new StringBuilder();
        for (var i = word.Length - 1; i >= 0 && word[i] is ',' or ';' or ':' or ')' or '"' or '\''; i--)
            tail.Insert(0, word[i]);
        return "*" + tail;
    }

    [GeneratedRegex(@"^(\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:?\d{2})?)\s")]
    private static partial Regex IsoStamp();

    [GeneratedRegex(@"^(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2})\s")]
    private static partial Regex WindowsStamp();

    [GeneratedRegex(@"^([A-Z][a-z]{2}\s+\d{1,2} \d{2}:\d{2}:\d{2})\s")]
    private static partial Regex ShortStamp();

    [GeneratedRegex(ErrorWordsPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ErrorWords();

    [GeneratedRegex(WarningWordsPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WarningWords();

    [GeneratedRegex(@"(?:(?<field>[\p{L}]+):)?(?:""(?<quoted>[^""]*)""|(?<word>\S+))")]
    private static partial Regex SearchToken();

    /// <summary>Punctuation left alone at the head or tail of a pattern piece (") Échec", "(id ").</summary>
    private static readonly char[] Orphans = ['(', ')', '[', ']', '{', '}', ',', ';', ':', ' '];

    /// <summary>
    ///     What the search can find from a Top 5 pattern: the longest piece between "*", stripped of orphan leading and trailing
    ///     punctuation, in quotes if it has spaces.
    /// </summary>
    public static string LiteralOf(string? pattern)
    {
        var part = (pattern ?? "").Split('*').Select(p => p.Trim(Orphans)).OrderByDescending(p => p.Length).FirstOrDefault() ?? "";
        return part.Contains(' ', StringComparison.Ordinal) ? $"\"{part}\"" : part;
    }

    /// <summary>
    ///     "Alert on this pattern": alerts only read the nodes; offered only if a line read from a node carries the pattern (same
    ///     matching as the alert: "*" for any text, case-insensitive).
    /// </summary>
    public static bool CanAlert(string? pattern, IEnumerable<LogLineDto> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var match = LogAlertRules.Matcher(pattern ?? "", false, TimeSpan.FromMilliseconds(100));
        return lines.Any(l => ParseSourceId(l.SourceId)?.Kind == LogSourceKind.Node && match(l.Message));
    }

    /// <summary>
    ///     Outcome of reading a VM ("Last errors"): <c>null</c> = lines to keep (empty output and code 0: no error); otherwise the
    ///     source error reason: command cut off by its timeout, or non-zero exit code without output. Never a silent "0 lines".
    /// </summary>
    public static string? VmReadOutcome(GuestCommandResultDto result, string vmName)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.TimedOut)
            return string.Format(CultureInfo.CurrentCulture, Resources.Messages.Logs_Read_Timeout,
                Math.Max(1, (int)Math.Round(result.Seconds)).ToString(CultureInfo.CurrentCulture));
        return result.ExitCode is { } code and not 0 && string.IsNullOrWhiteSpace(result.Output)
            ? string.Format(CultureInfo.CurrentCulture, Resources.Messages.Logs_Read_ExitCode, vmName, code)
            : null;
    }

    [GeneratedRegex(@"^[\w.\-/]+\[\d+\]:\s*")]
    private static partial Regex ProcessPrefix();
}
