namespace Entities.Services;

/// <summary>Majority rule of the Proxmox quorum (corosync), common to the core and the API (pure core, tested).</summary>
public static class QuorumMajority
{
    /// <summary>Quorum holds: more than half of the expected votes are present (strict majority: 2 of 3, 3 of 4, 3 of 5).</summary>
    public static bool Holds(int presentVotes, int expectedVotes) => expectedVotes > 0 && presentVotes * 2 > expectedVotes;
}
