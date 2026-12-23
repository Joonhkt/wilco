using Entities.Models;

namespace Entities.Services;

/// <summary>Target of a profile application as seen by <see cref="FirewallProfileMemberRules" />: a VM (number and pool) or something else (node, datacenter).</summary>
/// <param name="DatacenterId">Datacenter of the target.</param>
/// <param name="VmId">VM number; null: a node or a datacenter.</param>
/// <param name="Pool">Pool of the VM (read again by the caller).</param>
public sealed record FirewallMemberTarget(string DatacenterId, int? VmId, string? Pool);

/// <summary>
///     Firewall profile member of an object group (pure core): it allows applying it (preview, apply, removal) to VMs that the person
///     configures, never to a node or a datacenter, and never creating, changing, copying or deleting it (that affects all its targets:
///     "all", as before). A person without any member profile is treated as before.
/// </summary>
public static class FirewallProfileMemberRules
{
    /// <summary>
    ///     Is applying these profiles to these targets allowed? <paramref name="whole" />: "Node maintenance" (which was enough before);
    ///     <paramref name="configure" />: "Configure VMs". Through the group: every profile is a member, every target is a covered VM.
    /// </summary>
    public static bool MayApply(AccessScope whole, AccessScope configure, IReadOnlyCollection<string> profileKeys, IReadOnlyCollection<FirewallMemberTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(whole);
        ArgumentNullException.ThrowIfNull(configure);
        if (whole.IsEverything)
            return true;
        return profileKeys.Count > 0 && targets.Count > 0
            && profileKeys.All(configure.CoversFirewallProfile)
            && targets.All(t => t.VmId is { } vmId && configure.CoversGuest(t.DatacenterId, vmId, t.Pool));
    }

    /// <summary>
    ///     Does the profile appear in the person's list? As before (all of them), except for someone who reads the infrastructure only through
    ///     member profiles: they only see their own.
    /// </summary>
    public static bool Visible(AccessScope read, string profileKey)
    {
        ArgumentNullException.ThrowIfNull(read);
        return !read.OnlyOn(ScopeType.FirewallProfile) || read.CoversFirewallProfile(profileKey);
    }
}
