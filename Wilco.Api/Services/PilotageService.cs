using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>Usage of a datacenter in a snapshot (bytes).</summary>
internal sealed record DatacenterUsageSample(
    string Id,
    string Name,
    bool Reachable,
    long MemUsed,
    long MemTotal,
    long MemConfigured,
    long StorageUsed,
    long StorageTotal,
    long? HardwareRam = null,
    long? HardwareStorage = null)
{
    /// <summary>RAM for the cost: that of all nodes, offline ones included (hardware costs even when off), otherwise that of the online nodes.</summary>
    public long CostRam => HardwareRam ?? MemTotal;

    /// <summary>Storage for the cost: that of all nodes, offline ones included, otherwise the shared storage read.</summary>
    public long CostStorage => HardwareStorage ?? StorageTotal;
}

/// <summary>Lab usage of a team or a profile in a snapshot.</summary>
internal sealed record TeamUsageSample(string Name, TeamSource Source, int People, int Environments, long RamMb);

/// <summary>Lab usage in a snapshot.</summary>
internal sealed record LaboUsageSample
{
    /// <summary>Environnements actifs (hors suppression en cours).</summary>
    public int Environments { get; init; }

    /// <summary>Rows of the environments table (deletions in progress included): used to count the day's deletions.</summary>
    public int Rows { get; init; }

    public int People { get; init; }
    public long RamMb { get; init; }
    public long? CeilingMb { get; init; }
    public int Created { get; init; }
    public int Deleted { get; init; }
    public IReadOnlyList<TeamUsageSample> Teams { get; init; } = [];
    public IReadOnlyList<TeamUsageSample> Profiles { get; init; } = [];
}

/// <summary>Content of a daily snapshot (JSON column of usage_snapshots).</summary>
internal sealed record UsageSnapshotData
{
    public IReadOnlyList<DatacenterUsageSample> Datacenters { get; init; } = [];
    public LaboUsageSample? Labo { get; init; }

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}

public interface IPilotageService
{
    /// <summary>Steering dashboard: Lab usage per team, capacity, costs, history, purchase projection, return on investment.</summary>
    Task<PilotageDto> GetAsync(CancellationToken ct);
}

/// <summary>
///     Steering (management), read-only: reads the Lab tables (environments, settings), the permissions (groups, profiles), the
///     capacity of the datacenters and the daily snapshots. Never modifies the Lab or Proxmox.
/// </summary>
internal sealed class PilotageService(
    IDbContextFactory<WilcoDbContext> contexts,
    IDbContextFactory<AuditDbContext> audits,
    IDatacenterRepository datacenters,
    IInventoryService inventory,
    ILaboService labo,
    ISettingsService settings,
    TimeProvider time,
    ILogger<PilotageService> logger) : IPilotageService
{
    /// <summary>Days of history returned (30 / 90 day trend, parameter "pilotage.historique.jours").</summary>
    private int HistoryDays => (int)Math.Max(1, settings.GetInteger(PilotageSettings.HistoryDays));

    /// <summary>Profiles ordered from the most "Lab" to the least: the first one the person has gives their role in the ranking by profile.</summary>
    private static readonly string[] _ProfileOrder =
        [Profiles.Developpeur, Profiles.SupportClient, Profiles.OperateurClient, Profiles.AdminInfra, Profiles.Direction];

    public async Task<PilotageDto> GetAsync(CancellationToken ct)
    {
        var hypotheses = Hypotheses();
        var laboTask = ReadLaboAsync(ct);
        var infraTask = ReadInfraAsync(ct);
        var (capacity, owners, _) = await laboTask;
        var infra = await infraTask;
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);

        var rows = await ReadSnapshotsAsync(today.AddDays(-366), ct);
        var history = rows.Select(ToDay).ToList();
        var laboCost = PilotageCalculator.Money(capacity.ReservedGb * hypotheses.RamCostPerGbMonth);
        var infraUsage = infra.Select(d => ToInfra(d, hypotheses)).ToList();

        return new PilotageDto
        {
            GeneratedAt = time.GetUtcNow(),
            Hypotheses = hypotheses,
            Labo = capacity,
            Teams = PilotageCalculator.ByTeam(owners, hypotheses.RamCostPerGbMonth),
            Profiles = PilotageCalculator.ByProfile(owners, hypotheses.RamCostPerGbMonth),
            TopUsers = PilotageCalculator.Top(owners, (int)settings.GetInteger(PilotageSettings.TopUsers), hypotheses.RamCostPerGbMonth),
            Infrastructure = infraUsage,
            InfraMonthlyCost = PilotageCalculator.Money(infraUsage.Sum(d => d.MonthlyCost)),
            LaboMonthlyCost = laboCost,
            History = history.Where(d => d.Day > today.AddDays(-HistoryDays)).ToList(),
            Purchase = PilotageCalculator.Purchase(history, capacity, hypotheses, hypotheses.ExtraPeople, today),
            Roi = PilotageCalculator.Roi(history, hypotheses, laboCost, today)
        };
    }

    /// <summary>
    ///     Measurement of the moment for the daily snapshot: RAM and storage of each datacenter, Lab usage per team and per profile, and
    ///     environments created since <paramref name="since" /> (first audit entry of each environment: those created then deleted
    ///     between two snapshots count too).
    /// </summary>
    internal async Task<UsageSnapshotData> MeasureAsync(DateTimeOffset since, LaboUsageSample? previous, CancellationToken ct)
    {
        var (capacity, owners, rowCount) = await ReadLaboAsync(ct);
        var infra = await ReadInfraAsync(ct);
        var now = time.GetUtcNow();
        int created;
        await using (var db = await audits.CreateDbContextAsync(ct))
        {
            created = await db.AuditLog.AsNoTracking()
                .Where(a => a.Action == AuditActions.LaboEnvironment && a.EntityType == AuditEntityTypes.LaboEnvironment)
                .GroupBy(a => a.EntityId)
                .Select(g => g.Min(a => a.Timestamp))
                .CountAsync(first => first > since && first <= now, ct);
        }

        static TeamUsageSample Sample(TeamUsageDto t, IEnumerable<LaboOwnerUsage> members) =>
            new(t.Name, t.Source, t.People, t.Environments, members.Sum(o => o.RamMb));

        var teams = PilotageCalculator.ByTeam(owners, 0)
            .Select(t => Sample(t, owners.Where(o => o.Team == t.Name && o.TeamSource == t.Source))).ToList();
        var profiles = PilotageCalculator.ByProfile(owners, 0)
            .Select(t => Sample(t, owners.Where(o => (o.Profile ?? Messages.Pilotage_NoProfile) == t.Name))).ToList();
        return new UsageSnapshotData
        {
            Datacenters = infra,
            Labo = new LaboUsageSample
            {
                Environments = capacity.Environments,
                Rows = rowCount,
                People = capacity.People,
                RamMb = owners.Sum(o => o.RamMb),
                CeilingMb = capacity.CeilingGb is { } ceiling ? (long)Math.Round(ceiling * 1024) : null,
                Created = created,
                Deleted = PilotageCalculator.Deleted(previous?.Rows, created, rowCount),
                Teams = teams,
                Profiles = profiles
            }
        };
    }

    internal async Task<IReadOnlyList<UsageSnapshotRow>> ReadSnapshotsAsync(DateOnly from, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.UsageSnapshots.AsNoTracking().Where(s => s.Day >= from).OrderBy(s => s.Day).ToListAsync(ct);
    }

    internal static UsageSnapshotData? Parse(UsageSnapshotRow row)
    {
        try
        {
            return JsonSerializer.Deserialize<UsageSnapshotData>(row.DataJson, UsageSnapshotData.Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private PilotageHypothesesDto Hypotheses() => new()
    {
        RamCostPerGbMonth = settings.GetDecimal(PilotageSettings.RamCostPerGbMonth),
        StorageCostPerTbMonth = settings.GetDecimal(PilotageSettings.StorageCostPerTbMonth),
        NodeRamGb = settings.GetInteger(PilotageSettings.NodeRamGb),
        MinutesSavedPerEnvironment = (int)settings.GetInteger(PilotageSettings.MinutesSavedPerEnvironment),
        HourlyCost = settings.GetDecimal(PilotageSettings.HourlyCost),
        ExtraPeople = (int)settings.GetInteger(PilotageSettings.ExtraPeople),
        ProjectionDays = (int)settings.GetInteger(PilotageSettings.ProjectionWindowDays)
    };

    /// <summary>
    ///     Lab, read-only: environments (excluding deletion in progress) per person, team and profile of each, RAM ceiling. The
    ///     ceiling set in Settings wins; failing that, the RAM of the online nodes of the Lab cluster minus that of the other running
    ///     VMs.
    /// </summary>
    private async Task<(PilotageLaboRamDto Capacity, IReadOnlyList<LaboOwnerUsage> Owners, int Rows)> ReadLaboAsync(CancellationToken ct)
    {
        var laboSettings = await labo.GetSettingsAsync(ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.LaboEnvironments.AsNoTracking().ToListAsync(ct);
        var active = rows.Where(e => e.State != LaboState.Deleting).ToList();
        var groups = await db.Groups.AsNoTracking().ToDictionaryAsync(g => g.Id, g => g.Name, ct);
        var members = await db.GroupMembers.AsNoTracking().ToListAsync(ct);
        var assignments = await db.RoleAssignments.AsNoTracking().ToListAsync(ct);

        var owners = active.GroupBy(e => e.OwnerId, StringComparer.Ordinal).Select(g =>
        {
            var localId = AccountRules.LocalId(g.Key);
            var principal = localId ?? g.Key;
            List<string> groupIds = localId is null ? [] : members.Where(m => m.UserId == localId).Select(m => m.GroupId).ToList();
            var profiles = assignments
                .Where(a => (a.PrincipalType == PrincipalType.User && a.PrincipalId == principal)
                            || (a.PrincipalType == PrincipalType.Group && groupIds.Contains(a.PrincipalId)))
                .Select(a => a.Profile).Distinct(StringComparer.Ordinal)
                .OrderBy(ProfileRank)
                .Select(ProfileLabel).ToList();
            var (team, source) = PilotageCalculator.TeamOf(groupIds.Where(groups.ContainsKey).Select(id => groups[id]), profiles);
            var latest = g.OrderByDescending(e => e.CreatedAt).First();
            return new LaboOwnerUsage(string.IsNullOrWhiteSpace(latest.OwnerName) ? g.Key : latest.OwnerName, team, source,
                profiles.FirstOrDefault(), g.Count(), g.Sum(e => e.MemoryMb));
        }).ToList();

        var reservedGb = PilotageCalculator.GbFromMb(active.Sum(e => e.MemoryMb));
        var capacity = new PilotageLaboRamDto
        {
            Configured = laboSettings.DatacenterId is not null,
            Environments = active.Count,
            People = owners.Count,
            ReservedGb = PilotageCalculator.Round(reservedGb)
        };

        var ceilingSetting = settings.GetInteger(PilotageSettings.LaboRamCeilingGb);
        DatacenterRecord? datacenter = laboSettings.DatacenterId is { } id ? await datacenters.GetAsync(id, ct) : null;
        capacity = capacity with { DatacenterName = datacenter?.Name };
        // The safeguard of the Lab settings is the ceiling actually applied to creations: it takes precedence over the steering parameter.
        if (laboSettings.LaboRamMaxGb > 0)
            return (capacity with { CeilingGb = laboSettings.LaboRamMaxGb, CeilingSource = CeilingSource.LaboSettings }, owners, rows.Count);
        if (ceilingSetting > 0)
            return (capacity with { CeilingGb = ceilingSetting, CeilingSource = CeilingSource.Setting }, owners, rows.Count);
        if (datacenter is null)
            return (capacity, owners, rows.Count);

        try
        {
            var nodes = await inventory.GetNodesAsync(datacenter, ct);
            var guests = await inventory.GetGuestsAsync(datacenter, ct);
            var laboVmIds = (await db.LaboVms.AsNoTracking().Select(v => v.VmId).ToListAsync(ct)).ToHashSet();
            var clusterGb = PilotageCalculator.Gb(nodes.Where(n => n.Online).Sum(n => n.MemTotal));
            var othersGb = PilotageCalculator.Gb(guests.Where(g => g is { IsRunning: true, IsTemplate: false } && !laboVmIds.Contains(g.VmId)).Sum(g => g.MemTotal));
            return (capacity with
            {
                CeilingGb = PilotageCalculator.Round(Math.Max(0, clusterGb - othersGb)), CeilingSource = CeilingSource.Cluster,
                ClusterRamGb = PilotageCalculator.Round(clusterGb), OtherVmsRamGb = PilotageCalculator.Round(othersGb)
            }, owners, rows.Count);
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Cluster du labo {Datacenter} illisible pour le pilotage : {Message}", datacenter.Name, ex.Message);
            return (capacity, owners, rows.Count);
        }
    }

    /// <summary>RAM and storage of each datacenter; an unreachable datacenter is counted as zero (marked unreachable).</summary>
    private async Task<IReadOnlyList<DatacenterUsageSample>> ReadInfraAsync(CancellationToken ct) =>
        await Task.WhenAll((await datacenters.GetAllAsync(ct)).OrderBy(d => d.Name, StringComparer.CurrentCulture).Select(async dc =>
        {
            try
            {
                var totals = await inventory.GetTotalsAsync(dc, ct);
                var guests = await inventory.GetGuestsAsync(dc, ct);
                var configured = guests.Where(g => g is { IsRunning: true, IsTemplate: false }).Sum(g => g.MemTotal);
                var (hardwareRam, hardwareStorage) = InventoryMapper.HardwareTotals(await inventory.GetNodesAsync(dc, ct), await inventory.GetStoragesAsync(dc, ct));
                return new DatacenterUsageSample(dc.Id, dc.Name, true, totals.MemUsed, totals.MemTotal, configured, totals.StorageUsed, totals.StorageTotal,
                    hardwareRam, hardwareStorage);
            }
            catch (ApiException ex)
            {
                logger.LogInformation("Datacenter {Datacenter} illisible pour le pilotage : {Message}", dc.Name, ex.Message);
                return new DatacenterUsageSample(dc.Id, dc.Name, false, 0, 0, 0, 0, 0);
            }
        }));

    private static InfraUsageDto ToInfra(DatacenterUsageSample d, PilotageHypothesesDto h)
    {
        var ramGb = PilotageCalculator.Gb(d.CostRam);
        var storageTb = PilotageCalculator.Tb(d.CostStorage);
        return new InfraUsageDto
        {
            Datacenter = d.Name, Reachable = d.Reachable, RamUsedGb = PilotageCalculator.Round(PilotageCalculator.Gb(d.MemUsed)),
            RamTotalGb = PilotageCalculator.Round(ramGb), RamConfiguredGb = PilotageCalculator.Round(PilotageCalculator.Gb(d.MemConfigured)),
            StorageUsedTb = Math.Round(PilotageCalculator.Tb(d.StorageUsed), 2), StorageTotalTb = Math.Round(storageTb, 2),
            MonthlyCost = PilotageCalculator.InfraCost(ramGb, storageTb, h.RamCostPerGbMonth, h.StorageCostPerTbMonth)
        };
    }

    private static UsageDayDto ToDay(UsageSnapshotRow row)
    {
        var data = Parse(row) ?? new UsageSnapshotData();
        var reachable = data.Datacenters.Where(d => d.Reachable).ToList();
        return new UsageDayDto
        {
            Day = row.Day,
            LaboRamGb = PilotageCalculator.Round(PilotageCalculator.GbFromMb(data.Labo?.RamMb ?? 0)),
            LaboEnvironments = data.Labo?.Environments ?? 0,
            LaboPeople = data.Labo?.People ?? 0,
            Created = data.Labo?.Created ?? 0,
            Deleted = data.Labo?.Deleted ?? 0,
            LaboCeilingGb = data.Labo?.CeilingMb is { } ceiling ? PilotageCalculator.Round(PilotageCalculator.GbFromMb(ceiling)) : null,
            InfraRamUsedGb = PilotageCalculator.Round(PilotageCalculator.Gb(reachable.Sum(d => d.MemUsed))),
            InfraRamTotalGb = PilotageCalculator.Round(PilotageCalculator.Gb(reachable.Sum(d => d.MemTotal)))
        };
    }

    private static int ProfileRank(string profile)
    {
        var index = Array.IndexOf(_ProfileOrder, profile);
        return index < 0 ? int.MaxValue : index;
    }

    private static string ProfileLabel(string profile) => profile switch
    {
        Profiles.AdminInfra => Messages.Profile_AdminInfra,
        Profiles.OperateurClient => Messages.Profile_OperateurClient,
        Profiles.SupportClient => Messages.Profile_SupportClient,
        Profiles.Developpeur => Messages.Profile_Developpeur,
        Profiles.Direction => Messages.Profile_Direction,
        _ => profile
    };
}
