using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>Period of a report mail calculation (Proxmox history: day, week, month).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReportPeriod>))]
public enum ReportPeriod
{
    Day,
    Week,
    Month
}

/// <summary>Object of the report mail, placed wherever wanted.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReportBlockKind>))]
public enum ReportBlockKind
{
    /// <summary>Title and overview: "Weekly report", period, datacenters, PBS, VMs.</summary>
    Title,

    /// <summary>Circles: one ring per keyword.</summary>
    Rings,

    /// <summary>Recommendation of the week (AI, otherwise the most urgent rule).</summary>
    Recommendation,

    /// <summary>Hosts whose CPU or RAM went over the threshold, as squares, at their peak.</summary>
    AboveThreshold,

    /// <summary>Health items mentioned in the report ("Report" column of Parameters › Notifications).</summary>
    ToSee,

    /// <summary>Most resource-hungry VMs, per datacenter or across the whole fleet.</summary>
    Hungry,

    /// <summary>Backup runs of the period, runs not started, VMs without a backup.</summary>
    Backups,

    /// <summary>To do soon: storage almost full, packages, certificates, lab.</summary>
    ToDo,

    /// <summary>CPU, RAM and storage of each datacenter.</summary>
    UsageByDatacenter,

    /// <summary>What has changed since the previous report.</summary>
    Changes,

    /// <summary>Capacity per datacenter: axes (CPU, RAM, storage) running short or without a known trend, p95 and months before full.</summary>
    Capacity,

    /// <summary>Free text with keywords.</summary>
    Text,

    /// <summary>Free HTML with keywords.</summary>
    Html,

    /// <summary>Button to a wilco page (or an address).</summary>
    Button,

    /// <summary>Two objects side by side.</summary>
    TwoColumns
}

/// <summary>Sorting of the resource-hungry VMs.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReportSort>))]
public enum ReportSort
{
    Cpu,
    Ram,

    /// <summary>Disk reads and writes (bytes per second).</summary>
    Disk
}

/// <summary>What a custom keyword measures.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReportMeasure>))]
public enum ReportMeasure
{
    Cpu,
    Ram,
    Storage,
    Ceph,
    Pbs,
    Backups,
    Alerts,
    Operations,
    Packages
}

/// <summary>Calculation of a custom keyword over the period.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReportCalc>))]
public enum ReportCalc
{
    Average,
    Peak,

    /// <summary>Difference between the start and the end of the period, in points.</summary>
    Change,

    /// <summary>Days before full, based on the slope of the period.</summary>
    DaysToFull
}

/// <summary>Display of a custom keyword.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReportDisplay>))]
public enum ReportDisplay
{
    Percent,
    Gigabytes,
    Number
}

/// <summary>A ring of the Circles object: the keyword it shows and its label.</summary>
public sealed record ReportRingDto
{
    public string Keyword { get; init; } = "";
    public string Label { get; init; } = "";
}

/// <summary>An object placed in the mail, with its properties (those that do not concern it are ignored).</summary>
public sealed record ReportBlockDto
{
    public string Id { get; init; } = "";
    public ReportBlockKind Kind { get; init; }

    /// <summary>Title shown; empty: that of the object.</summary>
    public string? Title { get; init; }

    /// <summary>Above the threshold: threshold in % (CPU or RAM at peak).</summary>
    public int Threshold { get; init; } = 80;

    /// <summary>Resource-hungry: per datacenter (otherwise the whole fleet).</summary>
    public bool ByDatacenter { get; init; } = true;

    /// <summary>Resource-hungry: VMs per datacenter (or in total).</summary>
    public int Count { get; init; } = 2;

    public ReportSort Sort { get; init; } = ReportSort.Ram;
    public ReportPeriod Period { get; init; } = ReportPeriod.Week;

    /// <summary>Datacenters shown by the object; empty: those of the mail.</summary>
    public IReadOnlyList<string> Datacenters { get; init; } = [];

    /// <summary>Text (with keywords) or free HTML.</summary>
    public string? Text { get; init; }

    /// <summary>Button: wilco path ("/sante") or address; empty: the home page.</summary>
    public string? Url { get; init; }

    public IReadOnlyList<ReportRingDto> Rings { get; init; } = [];

    /// <summary>Two columns: subject on the left, subject on the right.</summary>
    public ReportBlockDto? Left { get; init; }

    public ReportBlockDto? Right { get; init; }
}

/// <summary>Custom keyword: measure, place (datacenter or PBS, empty: the whole fleet), calculation, period, display.</summary>
public sealed record ReportKeywordDto
{
    public string Name { get; init; } = "";
    public ReportMeasure Measure { get; init; }
    public string? Where { get; init; }
    public ReportCalc Calc { get; init; }
    public ReportPeriod Period { get; init; } = ReportPeriod.Week;
    public ReportDisplay Display { get; init; }
}

/// <summary>Layout of the report mail and custom keywords (a single mail).</summary>
public sealed record ReportLayoutDto
{
    public IReadOnlyList<ReportBlockDto> Blocks { get; init; } = [];
    public IReadOnlyList<ReportKeywordDto> Keywords { get; init; } = [];
}

/// <summary>Value of a keyword on the last figures read: text shown, ring fill (0 to 1, null: not a %), detail.</summary>
public sealed record ReportKeywordValueDto
{
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required string Text { get; init; }

    /// <summary>Numeric value (differences of "What changed"), null for a text.</summary>
    public double? Number { get; init; }

    public double? Fraction { get; init; }

    /// <summary>Detail under the ring ("12 out of 12, all week").</summary>
    public string? Detail { get; init; }

    /// <summary>Provided by wilco (otherwise custom).</summary>
    public bool Provided { get; init; }

    /// <summary>Higher is better (green ring); otherwise blue.</summary>
    public bool HigherIsBetter { get; init; }

    /// <summary>wilco page the figure leads to.</summary>
    public string? Link { get; init; }
}

/// <summary>Configurator page: layout, keywords and their values, datacenters, when the figures were read.</summary>
public sealed record ReportMailConfigDto
{
    public ReportLayoutDto Layout { get; init; } = new();
    public IReadOnlyList<ReportKeywordValueDto> Values { get; init; } = [];
    public IReadOnlyList<ReportPlaceDto> Places { get; init; } = [];
    public DateTimeOffset? ReadAt { get; init; }

    /// <summary>wilco's public address is set: without it, the mail is sent with no link or button.</summary>
    public bool HasPublicUrl { get; init; }

    /// <summary>Last scheduled sending (date and outcome), null if none.</summary>
    public string? LastSend { get; init; }
}

/// <summary>Datacenter or PBS server that can be chosen (place of a keyword, datacenters of an object).</summary>
public sealed record ReportPlaceDto(string Id, string Name, bool Pbs);

/// <summary>Preview: subject and HTML (inline images).</summary>
public sealed record ReportPreviewDto
{
    public string Subject { get; init; } = "";
    public string Html { get; init; } = "";
}

/// <summary>Result of a test: where it was sent, or why not.</summary>
public sealed record ReportTestResultDto
{
    public bool Sent { get; init; }
    public string Message { get; init; } = "";

    /// <summary>No usable address (account without an address, or invalid test recipient): the window asks for a test recipient.</summary>
    public bool NeedsRecipient { get; init; }
}
