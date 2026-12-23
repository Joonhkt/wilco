namespace Entities.Models;

/// <summary>Kind of a Logs source.</summary>
public enum LogSourceKind
{
    Node,
    Vm,
    Container
}

/// <summary>Level of a line: red, orange or neutral badge.</summary>
public enum LogLineLevel
{
    Error,
    Warning,
    Info
}

/// <summary>Severity of a pattern alert (Wazuh style, simple).</summary>
public enum LogAlertSeverity
{
    Info,
    Warning,
    Critical
}

/// <summary>A source that can be read: node, VM or container, within the person's perimeter.</summary>
public sealed record LogSourceDto
{
    /// <summary>Stable key (<c>LogRules.SourceId</c>): "n|dc|nœud", "v|dc|vmid", "c|dc|vmid|conteneur".</summary>
    public required string Id { get; init; }

    public LogSourceKind Kind { get; init; }
    public required string DatacenterId { get; init; }
    public required string DatacenterName { get; init; }

    /// <summary>Displayed name: node, VM, or "stack / container".</summary>
    public required string Name { get; init; }

    /// <summary>Node of a VM (empty for a node or a container): used to tell apart two VMs with the same name.</summary>
    public string Node { get; init; } = "";

    /// <summary>Stopped VM: nothing to read (no agent), this is not an error; it is not read.</summary>
    public bool Stopped { get; init; }
}

/// <summary>A line (or a group of identical consecutive lines from the same source: <see cref="Count" /> &gt; 1).</summary>
public sealed record LogLineDto
{
    public DateTimeOffset At { get; init; }
    public required string SourceId { get; init; }
    public LogLineLevel Level { get; init; }
    public string Host { get; init; } = "";
    public required string Message { get; init; }

    /// <summary>Grouped lines ("× 14"); the most recent one gives the time.</summary>
    public int Count { get; init; } = 1;
}

/// <summary>A source that could not be read, and why (the others are displayed).</summary>
public sealed record LogSourceErrorDto
{
    public required string SourceId { get; init; }
    public required string Reason { get; init; }

    /// <summary>The token does not have the required right (Sys.Syslog): the real fault, shown at the top and grouped.</summary>
    public bool MissingRight { get; init; }

    /// <summary>Datacenter read-only for the person (command in the VM refused without arming): the page offers to arm it.</summary>
    public bool ReadOnly { get; init; }
}

/// <summary>Sources unreadable for the same reason (<c>LogRules.GroupErrors</c>).</summary>
public sealed record LogErrorGroup(string Reason, IReadOnlyList<string> SourceIds, bool MissingRight, bool ReadOnly = false);

/// <summary>A read-only datacenter that prevented <see cref="Sources" /> sources from being read (<c>LogRules.ReadOnlyDatacenters</c>).</summary>
public sealed record LogReadOnlyDatacenter(string DatacenterId, int Sources);

/// <summary>A bar of the histogram: number of lines from <see cref="From" /> on.</summary>
public sealed record LogBucketDto(DateTimeOffset From, DateTimeOffset To, int Count);

/// <summary>A block of the "Top 5": a source or a pattern, and its number of lines (click = filter).</summary>
public sealed record LogTopDto(string Key, string Label, int Count);

/// <summary>Read request: ticked sources (empty = all those allowed), period, levels (empty = all), search.</summary>
public sealed record LogsQuery
{
    public IReadOnlyList<string> Sources { get; init; } = [];
    public int Hours { get; init; }
    public IReadOnlyList<LogLineLevel> Levels { get; init; } = [];
    public string? Search { get; init; }

    /// <summary>Narrowed period (click on a bar): explicit bounds, within the allowed period.</summary>
    public DateTimeOffset? From { get; init; }

    public DateTimeOffset? To { get; init; }

    /// <summary>Nodes only (quick read first; the page then reads the rest).</summary>
    public bool NodesOnly { get; init; }

    /// <summary>"Refresh" and "Retry": full reread, without reusing the recent reading of the VMs and containers.</summary>
    public bool Fresh { get; init; }

    /// <summary>Identifier chosen by the page to follow the steps of this read (<c>/api/logs/progress</c>); without it: no tracking.</summary>
    public string? ReadId { get; init; }
}

/// <summary>What the page shows: grouped lines, header tiles, histogram, Top 5, unreadable sources.</summary>
public sealed record LogsReadDto
{
    public DateTimeOffset ReadAt { get; init; }
    public DateTimeOffset From { get; init; }
    public DateTimeOffset To { get; init; }
    public IReadOnlyList<LogSourceDto> Sources { get; init; } = [];
    public IReadOnlyList<string> ReadSources { get; init; } = [];
    public IReadOnlyList<LogLineDto> Lines { get; init; } = [];

    /// <summary>Lines found (before grouping).</summary>
    public int Total { get; init; }

    public IReadOnlyList<LogBucketDto> Histogram { get; init; } = [];
    public IReadOnlyList<LogTopDto> TopSources { get; init; } = [];
    public IReadOnlyList<LogTopDto> TopPatterns { get; init; } = [];
    public IReadOnlyList<LogSourceErrorDto> Errors { get; init; } = [];

    /// <summary>Alert triggers over the period.</summary>
    public int Fired { get; init; }

    /// <summary>
    ///     Source cut to its last lines ("lines read per source" setting): nothing is read before this time, even if the period starts
    ///     earlier; <c>null</c> if the whole period is read.
    /// </summary>
    public DateTimeOffset? CutFrom { get; init; }
}

/// <summary>"Context" of a line: the lines before and after, from the same source.</summary>
public sealed record LogContextRequest
{
    public required string SourceId { get; init; }
    public DateTimeOffset At { get; init; }
    public required string Message { get; init; }
    public int Hours { get; init; }
}

/// <summary>A pattern alert: number, pattern, sources, threshold, severity, channels and last triggers.</summary>
public sealed record LogAlertDto
{
    public int Number { get; init; }
    public required string Pattern { get; init; }
    public bool IsRegex { get; init; }
    public IReadOnlyList<string> Sources { get; init; } = [];
    public IReadOnlyList<LogLineLevel> Levels { get; init; } = [];
    public int Threshold { get; init; }
    public int Minutes { get; init; }
    public LogAlertSeverity Severity { get; init; }
    public IReadOnlyList<IntegrationType> Systems { get; init; } = [];
    public bool Enabled { get; init; }
    public IReadOnlyList<LogAlertFiringDto> Firings { get; init; } = [];
}

/// <summary>A trigger: when, how many lines, from which sources.</summary>
public sealed record LogAlertFiringDto(DateTimeOffset At, int Count, string Sources);

/// <summary>Creation or modification of an alert (the API validates again: <c>LogAlertRules.Problem</c>).</summary>
public sealed record LogAlertRequest
{
    public string Pattern { get; init; } = "";
    public bool IsRegex { get; init; }
    public IReadOnlyList<string> Sources { get; init; } = [];
    public IReadOnlyList<LogLineLevel> Levels { get; init; } = [];
    public int Threshold { get; init; } = 5;
    public int Minutes { get; init; } = 10;
    public LogAlertSeverity Severity { get; init; } = LogAlertSeverity.Warning;
    public IReadOnlyList<IntegrationType> Systems { get; init; } = [];
    public bool Enabled { get; init; } = true;
}

/// <summary>How many times the alert would have notified over the period read, and how many lines it matches.</summary>
public sealed record LogAlertPreviewDto(IReadOnlyList<DateTimeOffset> Times, int Matches, string? Problem);
