using System.Text.Json;
using System.Text.Json.Serialization;
using Wilco.Api.Proxmox;

namespace Wilco.Api.LinkedModules;

// Rows of the PBS module, and the shape of the API of PBS that each one takes.

internal sealed record PbsStatusRow(
    string? Version, string? Release, double? Cpu, long? Uptime, int? Cores, long? MemoryUsed, long? MemoryTotal, string? Kernel, bool Partial)
{
    public PbsNodeStatus AsState() => new()
    {
        Cpu = Cpu, Uptime = Uptime, Memory = new PbsMemory(MemoryTotal, MemoryUsed), CurrentKernel = new PbsKernel(Kernel), Cpuinfo = new PbsCpuInfo(Cores)
    };
}

internal sealed record PbsStoreRows([property: JsonRequired] IReadOnlyList<PbsStoreRow> Datastores);

internal sealed record PbsStoreRow
{
    [JsonRequired]
    public string Name { get; init; } = "";

    public string? Comment { get; init; }
    public string? Maintenance { get; init; }
    public string? MaintenanceMessage { get; init; }
    public string? Path { get; init; }
    public string? CleanupSchedule { get; init; }
    public long? FullAt { get; init; }
    public string? Error { get; init; }
    public long? Total { get; init; }
    public long? Used { get; init; }
    public long? Free { get; init; }
    public Dictionary<string, PbsCountRow>? Counts { get; init; }
    public double? Deduplication { get; init; }

    [JsonIgnore]
    public PbsDatastoreUsage Usage => new() { Store = Name, Total = Total, Used = Used, Avail = Free, EstimatedFullDate = FullAt, Error = Error };

    // Maintenance as PBS writes it in its configuration.
    [JsonIgnore]
    public PbsDatastoreListItem Item => new()
    {
        Store = Name, Comment = Comment, Maintenance = Maintenance is null || MaintenanceMessage is null ? Maintenance : $"type={Maintenance},message=\"{MaintenanceMessage}\""
    };

    [JsonIgnore]
    public PbsDatastoreConfigItem Config => new() { Name = Name, Path = Path, GcSchedule = CleanupSchedule, Comment = Comment };

    /// <summary>Its counts of every kind together: the core only shows their sum.</summary>
    public PbsDatastoreStatus AsStatus() => new()
    {
        Total = Total, Used = Used, Avail = Free, GcStatus = new PbsGcStatus { Deduplication = Deduplication },
        Counts = Counts is null ? null : new PbsDatastoreCounts { Other = new PbsTypeCounts(Counts.Values.Sum(c => c.Groups ?? 0), Counts.Values.Sum(c => c.Backups ?? 0)) }
    };
}

internal sealed record PbsCountRow(long? Groups, long? Backups);

internal sealed record PbsNamespaceRows([property: JsonRequired] IReadOnlyList<PbsNamespaceRow> Namespaces, bool Partial);

internal sealed record PbsNamespaceRow(string? Namespace, string? Comment);

internal sealed record PbsGroupRows([property: JsonRequired] IReadOnlyList<PbsGroupRow> Groups, bool Partial);

internal sealed record PbsGroupRow([property: JsonRequired] string Kind, [property: JsonRequired] string Id, int? Count, string? Owner, string? Comment, long? Last)
{
    public PbsGroup AsPbs() => new() { BackupType = Kind, BackupId = Id, LastBackup = Last, BackupCount = Count, Owner = Owner, Comment = Comment };
}

/// <param name="Backups">Those that were read.</param>
/// <param name="Unreadable">Backups without a date.</param>
/// <param name="Partial">Some are missing.</param>
/// <param name="Shown">Digest of this whole group, which goes back with its deletion.</param>
/// <param name="ShownProtected">The same, of the protected ones.</param>
internal sealed record PbsBackupRows([property: JsonRequired] IReadOnlyList<PbsBackupRow> Backups, int Unreadable, bool Partial, string? Shown, string? ShownProtected)
{
    /// <summary>Some are missing, for either reason.</summary>
    public bool IsPartial => Partial || Unreadable > 0;
}

/// <param name="Kind">vm, ct, host.</param>
/// <param name="Id">Identifier of its group.</param>
/// <param name="Time">Its date, that names it in its group.</param>
/// <param name="Size">Size.</param>
/// <param name="Owner">Owner.</param>
/// <param name="Comment">Note.</param>
/// <param name="Protected">Never deleted by a prune.</param>
/// <param name="Verified">State of its last verification.</param>
/// <param name="Encrypted">Fingerprint of its key, <c>1</c> when the key is not known.</param>
internal sealed record PbsBackupRow(
    [property: JsonRequired] string Kind, [property: JsonRequired] string Id, [property: JsonRequired] long Time, long? Size, string? Owner, string? Comment,
    [property: JsonRequired] bool Protected, string? Verified, string? Encrypted)
{
    public PbsSnapshot AsPbs() => new()
    {
        BackupType = Kind, BackupId = Id, BackupTime = Time, Size = Size, Protected = Protected, Comment = Comment, Owner = Owner,
        Verification = Verified is null ? null : JsonSerializer.SerializeToElement(new { state = Verified }),
        Fingerprint = Encrypted is "1" ? null : Encrypted, Files = Encrypted is "1" ? [new PbsSnapshotFile { CryptMode = "encrypt" }] : null
    };
}

internal sealed record PbsJobRows([property: JsonRequired] IReadOnlyList<PbsJobRow> Jobs, [property: JsonRequired] IReadOnlyList<PbsJobError> Errors);

internal sealed record PbsJobError(string Kind, string Text);

internal sealed record PbsJobRow
{
    [JsonRequired]
    public string Kind { get; init; } = "";

    public string? Id { get; init; }
    public string? Store { get; init; }
    public string? Namespace { get; init; }
    public int? Depth { get; init; }
    public string? Schedule { get; init; }
    public string? Comment { get; init; }

    [JsonRequired]
    public bool Enabled { get; init; }

    public string? LastTask { get; init; }
    public string? LastResult { get; init; }
    public string? LastMessage { get; init; }
    public long? LastEnded { get; init; }
    public long? Next { get; init; }
    public string? Remote { get; init; }
    public string? RemoteStore { get; init; }
    public string? RemoteNamespace { get; init; }
    public bool? RemoveVanished { get; init; }
    public JsonElement? Rate { get; init; }
    public int? KeepLast { get; init; }
    public int? KeepHourly { get; init; }
    public int? KeepDaily { get; init; }
    public int? KeepWeekly { get; init; }
    public int? KeepMonthly { get; init; }
    public int? KeepYearly { get; init; }
    public bool? IgnoreVerified { get; init; }
    public int? OutdatedAfter { get; init; }

    /// <summary>As "admin/{type}" gives it.</summary>
    public PbsJob WithRun() => new()
    {
        Id = Id, Store = Store, Ns = Namespace, MaxDepth = Depth, Schedule = Schedule, Comment = Comment, Disable = !Enabled,
        LastRunState = PbsTaskRow.Words(LastResult, LastMessage), LastRunEndTime = LastEnded, LastRunUpid = LastTask, NextRun = Next, KeepLast = KeepLast,
        KeepHourly = KeepHourly, KeepDaily = KeepDaily, KeepWeekly = KeepWeekly, KeepMonthly = KeepMonthly, KeepYearly = KeepYearly
    };

    /// <summary>As "config/{type}" gives it.</summary>
    public PbsJobConfigItem AsSet() => new()
    {
        Id = Id ?? "", Store = Store, Ns = Namespace, MaxDepth = Depth, Schedule = Schedule, Comment = Comment, Disable = !Enabled, Remote = Remote,
        RemoteStore = RemoteStore, RemoteNs = RemoteNamespace, RemoveVanished = RemoveVanished, RateIn = Rate, KeepLast = KeepLast, KeepHourly = KeepHourly,
        KeepDaily = KeepDaily, KeepWeekly = KeepWeekly, KeepMonthly = KeepMonthly, KeepYearly = KeepYearly, IgnoreVerified = IgnoreVerified, OutdatedAfter = OutdatedAfter
    };
}

internal sealed record PbsRemoteRows([property: JsonRequired] IReadOnlyList<PbsRemoteRow> Remotes);

internal sealed record PbsRemoteRow([property: JsonRequired] string Name, string? Host, int? Port, string? Account, string? Fingerprint, string? Comment)
{
    public PbsRemoteItem AsPbs() => new() { Name = Name, Host = Host, Port = Port, AuthId = Account, Fingerprint = Fingerprint, Comment = Comment };
}

internal sealed record PbsDiskRows([property: JsonRequired] IReadOnlyList<PbsDiskRow> Disks);

internal sealed record PbsDiskRow(
    [property: JsonRequired] string Name, long? Size, string? Model, string? Vendor, string? Serial, string? Used, string? Type, string? Health, string? Datastore,
    IReadOnlyList<PbsPartitionItem>? Partitions)
{
    // The path of the device and the kind of its table are not given: unknown.
    public PbsDiskItem AsPbs() => new()
    {
        Name = Name, Size = Size, Model = Model, Vendor = Vendor, Serial = Serial, Used = Used, DiskType = Type, Status = Health, Datastore = Datastore,
        Partitions = [.. Partitions ?? []]
    };
}

internal sealed record PbsTaskRows([property: JsonRequired] IReadOnlyList<PbsTaskRow> Tasks);

/// <param name="Task">Its identifier.</param>
/// <param name="Kind">Its type.</param>
/// <param name="Object">What it works on.</param>
/// <param name="Account">Who started it.</param>
/// <param name="Started">Its start.</param>
/// <param name="Ended">Its end.</param>
/// <param name="Running">Still in progress.</param>
/// <param name="Result">Absent while it runs.</param>
/// <param name="Message">The words of PBS.</param>
internal sealed record PbsTaskRow(
    string? Task, string? Kind, string? Object, string? Account, long? Started, long? Ended, [property: JsonRequired] bool Running, string? Result, string? Message)
{
    /// <summary>How a task ended, in the words of PBS that the screens and their rules read. Without them, only a success is told as one.</summary>
    public static string? Words(string? result, string? message) => result is null ? null : message ?? (result == "succeeded" ? "OK" : result);

    public PbsTaskListItem AsItem() => new()
    {
        Upid = Task, WorkerType = Kind, WorkerId = Object, User = Account, StartTime = Started, EndTime = Ended, Status = Words(Result, Message)
    };

    public PveTaskStatus AsState() => new()
    {
        Status = Running ? "running" : "stopped", ExitStatus = Words(Result, Message), Type = Kind, Id = Object, User = Account, StartTime = Started
    };
}

internal sealed record PbsLogRow([property: JsonRequired] IReadOnlyList<string> Lines, long? Total);

internal sealed record PbsUpdateRow(string? Package, string? Installed, string? Available, string? Title, string? Origin)
{
    public PveAptPackage AsPbs() => new() { Package = Package ?? "", OldVersion = Installed, Version = Available, Title = Title, Origin = Origin };
}

internal sealed record PbsRightsRow([property: JsonRequired] IReadOnlyList<string> Privileges);

internal sealed record PbsCertificateRow(
    string? Subject, string? Issuer, string? Fingerprint, IReadOnlyList<string>? Names, long? Starts, long? Ends, [property: JsonRequired] bool Served)
{
    public object AsPbs() => new
    {
        filename = Served ? "proxy.pem" : "", subject = Subject, issuer = Issuer, fingerprint = Fingerprint, san = Names, notbefore = Starts, notafter = Ends
    };
}

internal static class PbsNetwork
{
    /// <summary>An interface with the names that PBS gives to its fields.</summary>
    public static Dictionary<string, JsonElement> AsPbs(Dictionary<string, JsonElement> row) => row.Where(f => f.Value.ValueKind != JsonValueKind.Null).ToDictionary(f => f.Key switch
    {
        "ports" => "bridge_ports",
        "vlan" => "vlan-id",
        "vlanDevice" => "vlan-raw-device",
        "comment" => "comments",
        _ => f.Key
    }, f => f.Value);
}

internal sealed record PbsLoadRow(
    [property: JsonRequired] long Time, double? Cpu, double? MemoryUsed, double? MemoryTotal, double? NetworkIn, double? NetworkOut, double? Read, double? Written,
    double? Used, double? Total)
{
    public PbsRrdPoint AsPbs() => new()
    {
        Time = Time, Cpu = Cpu, MemUsed = MemoryUsed, MemTotal = MemoryTotal, Netin = NetworkIn, Netout = NetworkOut, ReadBytes = Read, WriteBytes = Written, Used = Used,
        Total = Total
    };
}
