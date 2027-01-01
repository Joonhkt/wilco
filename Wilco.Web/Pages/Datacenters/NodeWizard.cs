using Entities.Models;
using Entities.Services;

namespace Wilco.Pages.Datacenters;

/// <summary>An action done at the Cluster step, undone by "Cancel" in reverse order: what is needed to undo it.</summary>
public sealed record NodeWizardDone(string Code)
{
    public IReadOnlyList<int> Osds { get; init; } = [];
    public NodePbsResultDto? Pbs { get; init; }
    public NodeFirewallResultDto? Firewall { get; init; }
    public NodeTotpResultDto? Totp { get; init; }
    public NodeHostExtrasDto? Extras { get; init; }
}

/// <summary>
///     State of the "Add a node" wizard, shared by its five steps (Access, Checks, Network, Cluster, Hardware): the new host,
///     the step shown and the furthest reached, what was done at the Cluster step (for "Cancel"). Nothing is kept once the window is
///     closed.
/// </summary>
public sealed class NodeWizard(DatacenterRef datacenter)
{
    public const int Access = 1;
    public const int Checks = 2;
    public const int Network = 3;
    public const int Cluster = 4;
    public const int Hardware = 5;

    /// <summary>What the passkey signs: the number of each job. Without a target, the question of the core names none.</summary>
    public static PasskeyPlan JoinPlan => PasskeyPlan.ForTool(ToolIds.NodeAdd);
    public static PasskeyPlan UpgradePlan => PasskeyPlan.ForAudit(AuditActions.NodeUpgrade, AuditEntityTypes.Node);
    public static PasskeyPlan HaTestPlan => PasskeyPlan.ForTool(ToolIds.NodeHaTest);

    public DatacenterRef Datacenter { get; } = datacenter;

    /// <summary>Production armed by passkey: each job is signed when it starts, an earlier signature does not cover it.</summary>
    public bool Passkey { get; set; }
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public string Link1 { get; set; } = "";

    /// <summary>Grey examples of the Access step: next name and address of the cluster (NodeJoinRules.Suggest).</summary>
    public (string? Name, string? Address) Suggested { get; set; }

    /// <summary>Corosync links of the cluster (two: the address of the second link is asked).</summary>
    public int Links { get; set; } = 1;

    /// <summary>SSH fingerprint kept for the new host at the last "Check".</summary>
    public string? HostKey { get; set; }

    /// <summary>The person compared it: wilco may write on the new host.</summary>
    public bool Compared { get; set; }

    /// <summary>IPMI (iDRAC, iLO, Redfish) checked at the Access step: the Hardware step asks for it.</summary>
    public bool Bmc { get; set; }

    public int Step { get; set; } = Access;

    /// <summary>Steps left without applying anything (Checks with points to fix, Network not applied): "skipped" pill.</summary>
    public HashSet<int> Skipped { get; } = [];

    /// <summary>New host joined the cluster (pvecm add done).</summary>
    public bool Joined { get; set; }

    /// <summary>Actions done at the Cluster step, from first to last.</summary>
    public List<NodeWizardDone> Done { get; } = [];

    public NodeJoinRequest Request => new() { Name = Name.Trim(), Address = Address.Trim(), Link1 = Link1.Trim() is { Length: > 0 } link ? link : null, HostKey = HostKey };

    public NodeStepRequest StepRequest => new() { Name = Name.Trim(), Address = Address.Trim() };

    /// <summary>The last action done (the only one that can be cancelled: reverse order).</summary>
    public string? LastDone => Done.Count == 0 ? null : Done[^1].Code;

    public NodeWizardDone? Find(string code) => Done.LastOrDefault(d => d.Code == code);
}
