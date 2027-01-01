using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Feature of the SSH key that waits for a script version: its label and the first version that knows it.</summary>
public sealed record NodeSshFeature(string Label, int Since);

/// <summary>Where the "SSH script" window is opened from: what it checks by default.</summary>
public enum SshScriptOpening
{
    /// <summary>Page of a node: that node only.</summary>
    Node,

    /// <summary>Health: all late hosts, everywhere.</summary>
    Health,

    /// <summary>Items to look at of a datacenter: its late hosts.</summary>
    Datacenter,

    /// <summary>Cluster menu: the whole cluster, script and banner (like the old "SSH script and banner" entry).</summary>
    Cluster,

    /// <summary>Page of a PBS: that one only (the opening "datacenter" is the PBS identifier).</summary>
    Pbs
}

/// <summary>What the window would do on a host with the checked features.</summary>
public enum SshScriptWork
{
    /// <summary>At least one feature to apply: the host can be checked.</summary>
    Run,

    /// <summary>Nothing to do for the checked features: greyed out.</summary>
    UpToDate,

    /// <summary>Offline: greyed out.</summary>
    Offline,

    /// <summary>Script too old for the key (to paste again in Integrations): greyed out.</summary>
    Reinstall
}

/// <summary>
///     SSH key script, seen outside Integrations (node page, Health, items to look at, Nodes tab, Cluster menu; pure core, tested):
///     what a version still blocks, the texts of each place, and the common window (hosts checked by default, greyed out, button).
///     Only reads wait for a version: a command that writes updates the script itself before being sent (NodeSshService). The
///     target version is always the application's (<see cref="NodeSshRules.ScriptVersion" />), never a number written here.
/// </summary>
public static class NodeSshScriptRules
{
    /// <summary>Health check "Old SSH key script" (one item per datacenter).</summary>
    public const string HealthCheck = "ssh-script";

    /// <summary>
    ///     Reads that wait for a script version, from the newest to the oldest: each version comes from the command that requires it
    ///     (<see cref="NodeSshRules.MinVersion" />, <see cref="NodeSshRules.SoftwareSince" />, <see cref="NodeSshRules.PackagesSince" />, <see cref="NodeSshRules.PackagesAsciiSince" />).
    /// </summary>
    public static IReadOnlyList<NodeSshFeature> Features =>
    [
        .. new NodeSshFeature[]
        {
            new(Messages.NodeSshScript_Feature_ZfsArc, NodeSshRules.ZfsArcSince),
            new(Messages.NodeSshScript_Feature_PackagesAscii, NodeSshRules.PackagesAsciiSince),
            new(Messages.NodeSshScript_Feature_Packages, NodeSshRules.PackagesSince),
            new(Messages.NodeSshScript_Feature_WindowsKb, MsrcRules.Since),
            new(Messages.NodeSshScript_Feature_SoftwareReasons, NodeSshRules.SoftwareReasonsSince),
            new(Messages.NodeSshScript_Feature_Software, NodeSshRules.SoftwareSince),
            new(Messages.NodeSshScript_Feature_NodeAdd,
                Math.Max(NodeSshRules.MinVersion(NodeSshCommand.HostFacts), NodeSshRules.MinVersion(NodeSshCommand.JoinFacts))),
            new(Messages.NodeSshScript_Feature_Fleecing, NodeSshRules.MinVersion(NodeSshCommand.Dirs)),
            new(Messages.NodeSshScript_Feature_WilcoIp, NodeSshRules.MinVersion(NodeSshCommand.ClientIp)),
            new(Messages.NodeSshScript_Feature_NodeRemoval, NodeSshRules.MinVersion(NodeSshCommand.GuestConfs)),
            new(Messages.NodeSshScript_Feature_Services, NodeSshRules.MinVersion(NodeSshCommand.Listen)),
            new(Messages.NodeSshScript_Feature_Route, NodeSshRules.MinVersion(NodeSshCommand.Route))
        }.OrderByDescending(f => f.Since)
    ];

    /// <summary>Script behind: to update through the key, or to paste again.</summary>
    public static bool Late(NodeSshScriptState state) => state is NodeSshScriptState.SelfUpdate or NodeSshScriptState.Reinstall;

    /// <summary>Reads still blocked by this version (none: version unknown, up to date or newer).</summary>
    public static IReadOnlyList<NodeSshFeature> Blocked(int? version, int? target = null) =>
        version is { } seen && seen < (target ?? NodeSshRules.ScriptVersion)
            ? [.. Features.Where(f => f.Since > seen && f.Since <= (target ?? NodeSshRules.ScriptVersion))]
            : [];

    /// <summary>
    ///     What is blocked, in words: "software and vulnerabilities of VMs, Add a node" (<paramref name="withVersions" />); version to
    ///     paste again: everything except the update and HA maintenance; empty if nothing.
    /// </summary>
    public static string BlockedText(int? version, bool withVersions)
    {
        if (NodeSshRules.ScriptState(version) == NodeSshScriptState.Reinstall)
            return Messages.NodeSshScript_AllButUpgrade;
        return string.Join(", ", Blocked(version).Select(f => withVersions ? F(Messages.NodeSshScript_Since, f.Label, NodeScriptVersion.Text(f.Since)) : f.Label));
    }

    /// <summary>What is blocked on several hosts (Health item): the union, without the versions.</summary>
    public static string BlockedText(IEnumerable<int?> versions)
    {
        ArgumentNullException.ThrowIfNull(versions);
        var list = versions.ToList();
        if (list.Any(v => NodeSshRules.ScriptState(v) == NodeSshScriptState.Reinstall))
            return Messages.NodeSshScript_AllButUpgrade;
        var oldest = list.Where(v => v is not null).DefaultIfEmpty(null).Min();
        return BlockedText(oldest, withVersions: false);
    }

    /// <summary>Badge of a node header: "SSH script v2 to update", "SSH script v1 to paste again"; null otherwise.</summary>
    public static string? Chip(int? version) => NodeSshRules.ScriptState(version) switch
    {
        NodeSshScriptState.SelfUpdate => F(Messages.NodeSshScript_ChipUpdate, NodeScriptVersion.Text(version), NodeSshRules.ScriptVersionText),
        NodeSshScriptState.Reinstall => F(Messages.NodeSshScript_ChipReinstall, NodeScriptVersion.Text(version)),
        _ => null
    };

    /// <summary>Under the state of the "SSH key" line: what is blocked in the meantime; null if nothing.</summary>
    public static string? Waiting(int? version) => NodeSshRules.ScriptState(version) switch
    {
        NodeSshScriptState.SelfUpdate when BlockedText(version, withVersions: true) is { Length: > 0 } blocked => F(Messages.NodeSshScript_Waiting, blocked),
        NodeSshScriptState.Reinstall => F(Messages.NodeSshScript_WaitingReinstall, Messages.NodeSshScript_AllButUpgrade),
        _ => null
    };

    /// <summary>No key: what remains manual (the update, HA maintenance and the two most recent reads).</summary>
    public static string NoKey() => F(Messages.NodeSshScript_NoKey, string.Join(", ", Features.Take(2).Select(f => f.Label)));

    /// <summary>"v1.0.0 → v1.1.0" (Script column, host cards, window, Health detail).</summary>
    public static string Transition(int? version, int? target = null) =>
        F(Messages.NodeSshScript_Transition, NodeScriptVersion.Text(version), NodeScriptVersion.Text(target ?? NodeSshRules.ScriptVersion));

    /// <summary>
    ///     What the window would do on a host: offline, to paste again (whatever the feature: the banner also requires a script that
    ///     updates itself), nothing to do (script up to date or newer, banner already removed), otherwise to apply. Unknown version:
    ///     read again first.
    /// </summary>
    public static SshScriptWork Work(bool online, int? version, bool nagRemoved, bool updateScript, bool removeNag)
    {
        if (!online)
            return SshScriptWork.Offline;
        var state = NodeSshRules.ScriptState(version);
        if (state == NodeSshScriptState.Reinstall)
            return SshScriptWork.Reinstall;
        var script = updateScript && state is NodeSshScriptState.SelfUpdate or NodeSshScriptState.Unknown;
        var nag = removeNag && !nagRemoved;
        return script || nag ? SshScriptWork.Run : SshScriptWork.UpToDate;
    }

    /// <summary>
    ///     Version at the right of a line of the window: "v1.0.0 → v1.1.0" to update, "v1: to paste again (Integrations)", "offline",
    ///     otherwise the state of the script ("v1.1.0, up to date").
    /// </summary>
    public static string RowVersion(SshScriptWork work, int? version, bool updateScript) => work switch
    {
        SshScriptWork.Offline => Messages.NodeSshScript_Row_Offline,
        SshScriptWork.Reinstall => F(Messages.NodeSshScript_Row_Reinstall, NodeScriptVersion.Text(version)),
        _ when NodeSshRules.ScriptState(version) == NodeSshScriptState.SelfUpdate => updateScript ? Transition(version) : F(Messages.NodeSshScript_Version, NodeScriptVersion.Text(version)),
        _ => NodeTuningRules.ScriptLabel(NodeSshRules.ScriptState(version), version)
    };

    /// <summary>
    ///     Detail of a line: what the update unblocks, the banner already removed (removing it is said once, in the features), or why to
    ///     paste again; null if nothing.
    /// </summary>
    public static string? RowNote(SshScriptWork work, int? version, bool nagRemoved, bool updateScript, bool removeNag)
    {
        if (work == SshScriptWork.Reinstall)
            return Messages.NodeSshScript_Row_ReinstallNote;
        if (work == SshScriptWork.Offline)
            return null;
        var parts = new List<string>(2);
        if (updateScript && BlockedText(version, withVersions: false) is { Length: > 0 } blocked)
            parts.Add(F(Messages.NodeSshScript_Unlocks, blocked));
        if (removeNag && nagRemoved)
            parts.Add(Messages.NodeSshScript_Row_NagDone);
        return parts.Count == 0 ? null : string.Join(Words.Semicolon, parts);
    }

    /// <summary>
    ///     Checked by default at opening (and when the features change and nothing is checked any more): from a node, that node only;
    ///     from Health, each late host; from the items to look at of a datacenter, its late hosts; from the Cluster menu, everything
    ///     that can be checked in that datacenter. Without the script update, "late": what still has something to do. Never a greyed-out
    ///     host.
    /// </summary>
    public static bool Preselect(SshScriptOpening opening, SshScriptWork work, int? version, bool sameDatacenter, bool sameNode, bool updateScript = true)
    {
        if (work != SshScriptWork.Run)
            return false;
        var late = !updateScript || NodeSshRules.ScriptState(version) == NodeSshScriptState.SelfUpdate;
        return opening switch
        {
            SshScriptOpening.Node => sameDatacenter && sameNode,
            SshScriptOpening.Health => late,
            SshScriptOpening.Datacenter => sameDatacenter && late,
            _ => sameDatacenter
        };
    }

    /// <summary>
    ///     Opened from a datacenter (node page, items to look at, Cluster menu): only the nodes of that datacenter are listed, neither
    ///     the other datacenters nor the PBS servers; from a PBS page, that PBS only. Only Health lists everything.
    /// </summary>
    public static bool Visible(SshScriptOpening opening, string? openingDatacenterId, string endpointId, bool pbs) =>
        opening == SshScriptOpening.Health || (pbs == (opening == SshScriptOpening.Pbs) && string.Equals(endpointId, openingDatacenterId, StringComparison.Ordinal));

    /// <summary>
    ///     The key is not installed yet where the window is opened: from a datacenter, none of its nodes is reached with the key (the
    ///     window says why and gives the installation command, instead of an empty list or other datacenters). Never from Health.
    /// </summary>
    public static bool NotInstalled(SshScriptOpening opening, int hostsInDatacenter) => opening != SshScriptOpening.Health && hostsInDatacenter == 0;

    /// <summary>
    ///     The (long) installation command is only returned if there is a script to paste again, or if the requested datacenter has no
    ///     host reached with the key (<paramref name="datacenterScoped" />).
    /// </summary>
    public static bool ShowInstallCommand(bool anyReinstall, bool datacenterScoped, int hosts) => anyReinstall || (datacenterScoped && hosts == 0);

    /// <summary>Features checked by default: the script everywhere; the banner too from the Cluster menu (what "SSH script and banner" did).</summary>
    public static (bool UpdateScript, bool RemoveNag) Functions(SshScriptOpening opening) => (true, opening == SshScriptOpening.Cluster);

    /// <summary>At the right of a group: "1 of 3 checked", "nothing checked", "up to date" (nothing to check), then ", 1 to paste again".</summary>
    public static string GroupCount(int checkedCount, int selectable, int reinstall)
    {
        var text = selectable == 0
            ? Messages.NodeSshScript_Count_UpToDate
            : checkedCount == 0
                ? Messages.NodeSshScript_Count_None
                : F(Words.Of(checkedCount, Messages.NodeSshScript_Count_One, Messages.NodeSshScript_Count_Many), checkedCount, selectable);
        return reinstall > 0 ? F(Messages.NodeSshScript_Count_Reinstall, text, reinstall) : text;
    }

    /// <summary>Footer button: "Update 1 host", "Update 5 hosts"; nothing checked: "Update".</summary>
    public static string Button(int hosts) => hosts switch
    {
        0 => Messages.NodeSshScript_Button_None,
        1 => Messages.NodeSshScript_Button_One,
        _ => F(Messages.NodeSshScript_Button_Many, hosts)
    };

    /// <summary>Footer button when PBS servers are checked: a PBS is not a node ("Update 2 nodes and 1 PBS").</summary>
    public static string Button(int nodes, int pbs) => pbs <= 0
        ? Button(nodes)
        : nodes <= 0
            ? Words.Format(pbs, Messages.NodeSshScript_Button_PbsOne, Messages.NodeSshScript_Button_PbsMany)
            : F(Messages.NodeSshScript_Button_Mixed, Words.Format(nodes, Messages.NodeSshScript_Nodes_One, Messages.NodeSshScript_Nodes_Many), pbs);

    /// <summary>
    ///     Button of the window according to what will really be sent: "Everything is up to date" when no host has anything to do any
    ///     more, "Remove the banner on 4 hosts" when their scripts are already up to date (only the banner changes), otherwise "Update 4
    ///     hosts", followed by "and remove the banner" when both will run.
    /// </summary>
    /// <param name="hosts">Checked hosts that have something to do.</param>
    /// <param name="scriptHosts">Among them, those whose script will be updated.</param>
    /// <param name="anyWork">At least one host of the window still has something to do.</param>
    /// <param name="pbs">Among the checked hosts, the PBS servers (counted apart from the nodes).</param>
    /// <param name="nagHosts">Among the checked hosts, those whose banner will be removed.</param>
    public static string Button(int hosts, int scriptHosts, bool anyWork, int pbs = 0, int nagHosts = 0) =>
        !anyWork ? Messages.NodeSshScript_Button_AllCurrent
        : hosts > 0 && scriptHosts == 0 ? Words.Format(hosts, Messages.NodeSshScript_Button_NagOne, Messages.NodeSshScript_Button_NagMany)
        : hosts > 0 && nagHosts > 0 ? F(Messages.NodeSshScript_Button_WithNag, Button(hosts - pbs, pbs))
        : Button(hosts - pbs, pbs);

    /// <summary>Title of the Health item: "Old SSH key script on 3 nodes (blocked features: …)".</summary>
    public static string HealthTitle(IReadOnlyCollection<int?> versions)
    {
        ArgumentNullException.ThrowIfNull(versions);
        var title = Words.Format(versions.Count, Messages.Sante_SshScript_One, Messages.Sante_SshScript_Many);
        return BlockedText(versions) is { Length: > 0 } blocked ? F(Messages.Sante_SshScript_Blocked, title, blocked) : title;
    }

    /// <summary>Detail of the Health item (repeated under the datacenter's item to look at): "Blocked: …"; null if nothing is blocked.</summary>
    public static string? HealthDetail(IReadOnlyCollection<int?> versions) =>
        BlockedText(versions) is { Length: > 0 } blocked ? F(Messages.Sante_SshScriptDetail, blocked) : null;

    /// <summary>Detail of a node in the Health detail: "v1.0.0 → v1.1.0", or "v1: to paste again (Integrations)".</summary>
    public static string HealthNote(int? version) =>
        NodeSshRules.ScriptState(version) == NodeSshScriptState.Reinstall ? F(Messages.NodeSshScript_Row_Reinstall, NodeScriptVersion.Text(version)) : Transition(version);

    /// <summary>Item to look at of a datacenter: "Old SSH script on 3 nodes".</summary>
    public static string PointTitle(int nodes) => Words.Format(nodes, Messages.DcSheet_SshScript_One, Messages.DcSheet_SshScript_Many);
}
