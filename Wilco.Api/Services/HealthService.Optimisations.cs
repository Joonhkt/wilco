using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>Checks of the "Optimisations" family: node settings read by the maintenance SSH key.</summary>
internal sealed partial class HealthService
{
    /// <summary>
    ///     CPU governor: one information item per datacenter for the nodes whose current governor is not the wanted one (chosen for
    ///     them in Tools › CPU governor, otherwise that of the setting, performance by default). Read by the SSH key on the online and
    ///     already reached nodes; without a key, nothing. An unreadable node goes into the checks not done.
    /// </summary>
    private async Task CheckGovernorAsync(DatacenterRecord dc, IReadOnlyList<NodeSummary> nodes, AddFinding add, List<LocalText> skipped, CancellationToken ct)
    {
        var (deviations, unread) = await tuning.GovernorDeviationsAsync(dc, nodes, ct);
        skipped.AddRange(unread);
        AddAll(add, () => GovernorFinding(dc, deviations) is { } finding ? [finding] : []);
    }

    /// <summary>"CPU governor" item of a datacenter (pure core), null if no node deviates.</summary>
    internal static HealthFindingDto? GovernorFinding(DatacenterRecord dc, IReadOnlyList<GovernorDeviation> deviations)
    {
        if (deviations.Count == 0)
            return null;
        var link = GovernorToolLink(dc.Id);
        return new HealthFindingDto
        {
            Severity = HealthSeverity.Info,
            Check = HealthCheckIds.Governor,
            Category = Messages.Sante_Category_Optimizations,
            Title = string.Format(CultureInfo.CurrentCulture, Messages.Sante_Governor, deviations.Count),
            Detail = Messages.Sante_GovernorDetail,
            DatacenterName = dc.Name,
            Link = link,
            Items = deviations.Select(d => new HealthItemDto
            {
                Label = d.Node, Link = link,
                Note = string.Format(CultureInfo.CurrentCulture, d.Chosen ? Messages.Sante_GovernorNoteChosen : Messages.Sante_GovernorNote, d.Current, d.Wanted)
                    + GovernorCauseText(d)
            }).ToList()
        };
    }

    /// <summary>"· the node restarted…": the cause of the deviation in one line; nothing when it is not read.</summary>
    private static string GovernorCauseText(GovernorDeviation deviation) => deviation.Cause switch
    {
        GovernorCause.OldScript => " · " + Messages.Sante_GovernorCause_OldScript,
        GovernorCause.NoService => " · " + Messages.Sante_GovernorCause_NoService,
        GovernorCause.OtherProfile => " · " + Messages.Sante_GovernorCause_OtherProfile,
        GovernorCause.NotApplied => " · " + Messages.Sante_GovernorCause_NotApplied,
        _ => ""
    };

    /// <summary>"CPU governor" tool opened on the datacenter.</summary>
    internal static string GovernorToolLink(string datacenterId) => $"/tools?dc={AppLinks.Dc(datacenterId)}&tool={ToolIds.CpuGovernor}";

    /// <summary>
    ///     SSH key script: one warning per datacenter (Hosts family, to show among the items to look at) for the reached nodes
    ///     whose script is older than the application's, with the readings it blocks. Version read at the last contact through the
    ///     key, nothing is read again; without a key, nothing. A node removed from the cluster is not counted.
    /// </summary>
    private async Task CheckSshScriptAsync(DatacenterRecord dc, IReadOnlyList<NodeSummary> nodes, AddFinding add, CancellationToken ct)
    {
        var versions = await tuning.ScriptVersionsAsync(dc.Id, ct);
        var late = nodes.Where(n => versions.TryGetValue(n.Name, out var v) && NodeSshScriptRules.Late(NodeSshRules.ScriptState(v)))
            .OrderBy(n => n.Name, StringComparer.Ordinal).Select(n => (n.Name, versions[n.Name])).ToList();
        AddAll(add, () => SshScriptFinding(dc, late) is { } finding ? [finding] : []);
    }

    /// <summary>"Old SSH key script" item of a datacenter (pure core), null if no node is behind.</summary>
    internal static HealthFindingDto? SshScriptFinding(DatacenterRecord dc, IReadOnlyList<(string Node, int? Version)> late)
    {
        if (late.Count == 0)
            return null;
        var versions = late.Select(l => l.Version).ToList();
        return new HealthFindingDto
        {
            Severity = HealthSeverity.Warning,
            Check = HealthCheckIds.SshScript,
            Category = Messages.Sante_Category_Hosts,
            Title = NodeSshScriptRules.HealthTitle(versions),
            Detail = NodeSshScriptRules.HealthDetail(versions),
            DatacenterName = dc.Name,
            Link = AppLinks.Datacenter(dc.Id, "nodes"),
            Items = late.Select(l => new HealthItemDto { Label = l.Node, Link = NodeLink(dc.Id, l.Node), Note = NodeSshScriptRules.HealthNote(l.Version) }).ToList()
        };
    }

    /// <summary>
    ///     "Old SSH key script" item of a PBS server: same label and same dialog as that of the nodes, placed in the server's
    ///     section (a PBS is attached to no datacenter); null if its script is up to date or if the key has not reached it.
    /// </summary>
    internal static HealthFindingDto? PbsSshScriptFinding(DatacenterRecord server, int? version)
    {
        var link = AppLinks.Pbs(server.Id);
        return SshScriptFinding(server, [(server.Name, version)]) is { } finding && NodeSshScriptRules.Late(NodeSshRules.ScriptState(version))
            ? finding with { Link = link, Items = finding.Items.Select(i => i with { Link = link }).ToList() }
            : null;
    }
}
