using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>Where a person's team comes from in the management dashboard.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TeamSource>))]
public enum TeamSource
{
    /// <summary>A group from the Rights page (the first in alphabetical order if they have several).</summary>
    Group,

    /// <summary>Without a group: their profile (Developer, Customer support…).</summary>
    Profile,

    /// <summary>No known group or profile (Entra identity without a direct assignment, deleted account).</summary>
    None
}

/// <summary>Where the lab RAM cap comes from.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CeilingSource>))]
public enum CeilingSource
{
    /// <summary>Set explicitly ("Lab RAM cap" setting).</summary>
    Setting,

    /// <summary>"Max total lab RAM" guardrail of the lab settings (takes priority: it is the cap the lab enforces).</summary>
    LaboSettings,

    /// <summary>RAM of the online nodes of the lab cluster, minus that of the other running VMs of this cluster.</summary>
    Cluster,

    /// <summary>Lab not configured, or lab cluster unreadable.</summary>
    Unknown
}

/// <summary>Lab usage of a team (or profile): people, environments, reserved RAM, monthly cost.</summary>
public sealed record TeamUsageDto
{
    public required string Name { get; init; }
    public TeamSource Source { get; init; }
    public int People { get; init; }
    public int Environments { get; init; }
    public double RamGb { get; init; }
    public double MonthlyCost { get; init; }
}

/// <summary>Lab usage of a person (top users).</summary>
public sealed record UserUsageDto
{
    public required string Name { get; init; }
    public string Team { get; init; } = "";
    public int Environments { get; init; }
    public double RamGb { get; init; }
    public double MonthlyCost { get; init; }
}

/// <summary>Capacity of a datacenter and its estimated monthly cost.</summary>
public sealed record InfraUsageDto
{
    public required string Datacenter { get; init; }
    public bool Reachable { get; init; }
    public double RamUsedGb { get; init; }
    public double RamTotalGb { get; init; }

    /// <summary>Configured RAM of the running VMs (what the VMs may request).</summary>
    public double RamConfiguredGb { get; init; }

    public double StorageUsedTb { get; init; }
    public double StorageTotalTb { get; init; }
    public double MonthlyCost { get; init; }
}

/// <summary>One day of the history (daily snapshot).</summary>
public sealed record UsageDayDto
{
    public DateOnly Day { get; init; }
    public double LaboRamGb { get; init; }
    public int LaboEnvironments { get; init; }
    public int LaboPeople { get; init; }

    /// <summary>Environments created since the previous snapshot.</summary>
    public int Created { get; init; }

    /// <summary>Environments deleted since the previous snapshot.</summary>
    public int Deleted { get; init; }

    public double? LaboCeilingGb { get; init; }
    public double InfraRamUsedGb { get; init; }
    public double InfraRamTotalGb { get; init; }
}

/// <summary>Calculation assumptions (Parameters page, "Management" group): shown with every figure that depends on them.</summary>
public sealed record PilotageHypothesesDto
{
    public double RamCostPerGbMonth { get; init; }
    public double StorageCostPerTbMonth { get; init; }
    public double NodeRamGb { get; init; }
    public int MinutesSavedPerEnvironment { get; init; }
    public double HourlyCost { get; init; }
    public int ExtraPeople { get; init; }
    public int ProjectionDays { get; init; }
}

/// <summary>Lab RAM: reserved by the environments, cap, remainder.</summary>
public sealed record PilotageLaboRamDto
{
    /// <summary>False as long as the lab has no datacenter (lab settings).</summary>
    public bool Configured { get; init; }

    public string? DatacenterName { get; init; }
    public int Environments { get; init; }
    public int People { get; init; }

    /// <summary>RAM reserved by the environments (that of their templates), whether they are powered on or not.</summary>
    public double ReservedGb { get; init; }

    public double? CeilingGb { get; init; }
    public CeilingSource CeilingSource { get; init; } = CeilingSource.Unknown;

    /// <summary>Cap computed from the cluster: its RAM, and that of the other running VMs subtracted from it.</summary>
    public double? ClusterRamGb { get; init; }

    public double? OtherVmsRamGb { get; init; }

    public double? RemainingGb => CeilingGb is { } ceiling ? Math.Max(0, ceiling - ReservedGb) : null;
    public double? UsedFraction => CeilingGb is > 0 ? ReservedGb / CeilingGb.Value : null;
}

/// <summary>Purchase decision: date the cap is reached at the recent pace, and hardware needed to accommodate more people.</summary>
public sealed record PurchaseDto
{
    /// <summary>Growth of the reserved RAM (GB per week) over the period, null without enough history.</summary>
    public double? GrowthGbPerWeek { get; init; }

    /// <summary>Weeks before the cap is reached; null if the RAM is not growing or without a known cap; 0 if already reached.</summary>
    public double? WeeksToCeiling { get; init; }

    public DateOnly? CeilingDate { get; init; }

    /// <summary>Days of history actually used for the pace.</summary>
    public int HistoryDays { get; init; }

    public double RamPerPersonGb { get; init; }
    public int ExtraPeople { get; init; }
    public double ExtraRamGb { get; init; }

    /// <summary>Part of <see cref="ExtraRamGb" /> that still fits under the cap.</summary>
    public double FreeGb { get; init; }

    public int NodesNeeded { get; init; }
    public double NodeRamGb { get; init; }
}

/// <summary>Return on investment of one month.</summary>
public sealed record RoiMonthDto
{
    /// <summary>Month "2026-09".</summary>
    public required string Month { get; init; }

    public int Created { get; init; }
    public double HoursSaved { get; init; }
    public double ValueSaved { get; init; }
}

/// <summary>Return on investment: environments created × minutes saved × hourly cost, against the cost of the lab.</summary>
public sealed record RoiDto
{
    public int CreatedLast30Days { get; init; }
    public double HoursSavedLast30Days { get; init; }
    public double ValueSavedLast30Days { get; init; }
    public double LaboMonthlyCost { get; init; }

    /// <summary>Value of the time saved over 30 days / monthly cost of the lab; null if the lab costs nothing (no reserved RAM).</summary>
    public double? Ratio { get; init; }

    public IReadOnlyList<RoiMonthDto> Months { get; init; } = [];
}

/// <summary>Management dashboard (executives): lab usage per team, capacity, costs, purchase projection, return on investment.</summary>
public sealed record PilotageDto
{
    public DateTimeOffset GeneratedAt { get; init; }
    public PilotageHypothesesDto Hypotheses { get; init; } = new();
    public PilotageLaboRamDto Labo { get; init; } = new();
    public IReadOnlyList<TeamUsageDto> Teams { get; init; } = [];

    /// <summary>Same usage, arranged by profile (role) rather than by team.</summary>
    public IReadOnlyList<TeamUsageDto> Profiles { get; init; } = [];

    public IReadOnlyList<UserUsageDto> TopUsers { get; init; } = [];
    public IReadOnlyList<InfraUsageDto> Infrastructure { get; init; } = [];
    public double InfraMonthlyCost { get; init; }
    public double LaboMonthlyCost { get; init; }

    /// <summary>Daily history, oldest to most recent (90 days at most).</summary>
    public IReadOnlyList<UsageDayDto> History { get; init; } = [];

    public PurchaseDto Purchase { get; init; } = new();
    public RoiDto Roi { get; init; } = new();
}
