namespace Entities.Models;

/// <summary>How the RAM of a VM is reclaimed: cache dropped then balloon (Linux), or balloon only (Windows, exclusion tag, missing SSH key).</summary>
public enum RamReclaimMethod
{
    CacheThenBalloon,
    BalloonOnly
}

/// <summary>Reason a VM is ignored by the tool (collapsed "Ignored VMs" group).</summary>
public enum RamReclaimSkip
{
    BalloonDisabled,
    NoAgent,
    NoBalloonDriver,
    Stopped,
    TemplateOrLocked
}

/// <summary>Step of a VM during the reclaim: drop the cache, inflate the balloon, give it back.</summary>
public enum RamReclaimPhase
{
    Waiting,
    Cache,
    Inflate,
    Restore,
    Finished
}

/// <summary>Outcome of a VM: done, partial (less than the configured share of what was expected), failed (balloon given back anyway).</summary>
public enum RamReclaimOutcome
{
    Pending,
    Done,
    Partial,
    Failed
}

/// <summary>A VM of the analysis: RAM counted by Proxmox, used inside the VM, reclaimable, method, or reason it is left out.</summary>
/// <remarks>
///     ProxmoxUsedBytes: RAM the host gives to the VM (memhost, otherwise balloon RAM, otherwise assigned RAM).
///     GuestUsedBytes: RAM used inside the VM according to the balloon driver (cache included for Linux).
///     TargetMb: temporary balloon target: used + margin, bounded between the floor and the assigned RAM.
///     CacheExcluded: <c>wilco-sans-vidage</c> tag: balloon only.
/// </remarks>
public sealed record RamReclaimVmDto(int VmId, string Name, string Node, bool Windows, string Status, long MemoryMb, long ProxmoxUsedBytes, long GuestUsedBytes,
    long RecoverableBytes, long TargetMb, RamReclaimMethod Method, RamReclaimSkip? Skip, bool CacheExcluded);

/// <summary>A node of the analysis: RAM of the node, used according to Proxmox (node), counted for the VMs, used inside the VMs, reclaimable.</summary>
public sealed record RamReclaimNodeDto(string Node, long TotalBytes, long UsedBytes, long GuestsProxmoxBytes, long GuestsUsedBytes, long RecoverableBytes,
    int BalloonDisabled, int Eligible);

/// <summary>
///     Read-only analysis (no arming): nodes sorted from most to least reclaimable, VMs, settings useful to the window.
///     <paramref name="Refreshing" />: last analysis kept, older than the configured delay, being read again in the background
///     (the window asks again for the fresh one).
/// </summary>
public sealed record RamReclaimAnalysisDto(IReadOnlyList<RamReclaimNodeDto> Nodes, IReadOnlyList<RamReclaimVmDto> Guests, int ParallelPerNode, int MarginPercent,
    int ThresholdGb, bool CacheDropAvailable, bool Refreshing = false);

/// <summary>Summary of a node for its RAM tile: reclaimable amount and "Free" button above the configured threshold.</summary>
public sealed record RamReclaimNodeSummaryDto(string Node, long RecoverableBytes, bool ShowButton);

/// <summary>Start: checked VMs (numbers), nodes of the analysis for the title.</summary>
public sealed record RamReclaimRequest
{
    public IReadOnlyList<int> VmIds { get; init; } = [];

    /// <summary>Datacenter whose analysis gave these VMs; different from the one in the address: refused (numbers from another datacenter). Null: no check.</summary>
    public string? DatacenterId { get; init; }
}

/// <summary>Tracking of a VM during and after the job: step, expected, reclaimed, outcome and reason.</summary>
public sealed record RamReclaimVmProgressDto(int VmId, string Name, string Node, bool Windows, RamReclaimMethod Method, RamReclaimPhase Phase,
    long PlannedBytes, long RecoveredBytes, RamReclaimOutcome Outcome, string? Reason);

/// <summary>A node in the result: RAM used before and after (0 to 1), reclaimed; Measuring: "after" not stable yet (read again up to the configured delay).</summary>
public sealed record RamReclaimNodeResultDto(string Node, double Before, double? After, long RecoveredBytes, bool Measuring = false);

/// <summary>Tracking of a run: VM by VM, then nodes before and after once the job is finished.</summary>
public sealed record RamReclaimProgressDto(string JobId, IReadOnlyList<RamReclaimVmProgressDto> Guests, IReadOnlyList<RamReclaimNodeResultDto> Nodes);
