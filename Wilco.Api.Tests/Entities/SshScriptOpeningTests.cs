using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     "SSH key script" window: opened from a datacenter, only its nodes are listed and checked (otherwise, from
///     Metz, the window would list Datacenter A, Datacenter B and the PBS, no Metz node, and would check a Datacenter B host). Only Health lists all datacenters;
///     a PBS opens its single row. The window is replayed here with the same rules as the component (Visible, Work, Preselect), and each
///     opening from the pages is checked at the source: it must pass the identifier of its datacenter (or PBS).
/// </summary>
[TestFixture]
public sealed class SshScriptOpeningTests
{
    private static readonly int _Current = NodeSshRules.ScriptVersion;

    private static readonly int _Late = NodeSshScriptRules.Features.Max(f => f.Since) - 1;

    private static readonly NodeSshScriptHostDto[] _Hosts =
    [
        Pve("metz", "Metz", "metz-host1", _Current), Pve("metz", "Metz", "metz-host2", _Late), Pve("metz", "Metz", "metz-host3", _Late),
        Pve("dc-a", "Datacenter A", "pve-node-11", _Current), Pve("dc-a", "Datacenter A", "pve-node-12", _Late),
        Pve("dc-b", "Datacenter B", "host17", _Current), Pve("dc-b", "Datacenter B", "host19", null),
        new() { EndpointId = "pbs1", EndpointName = "Datacenter A", Kind = EndpointKind.Pbs, Node = "localhost", Label = "Datacenter A", ScriptVersion = _Late, ScriptState = NodeSshRules.ScriptState(_Late) }
    ];

    private static NodeSshScriptHostDto Pve(string dc, string name, string node, int? version) => new()
    {
        EndpointId = dc, EndpointName = name, Kind = EndpointKind.Pve, Node = node, Label = node, ScriptVersion = version, ScriptState = NodeSshRules.ScriptState(version)
    };

    /// <summary>What the window shows: listed hosts and hosts checked by default, like SshScriptDialog (Visible, then Preselect).</summary>
    private static (List<NodeSshScriptHostDto> Listed, List<NodeSshScriptHostDto> Checked) Open(
        IEnumerable<NodeSshScriptHostDto> hosts, SshScriptOpening opening, string? datacenterId, string? node = null)
    {
        var (updateScript, removeNag) = NodeSshScriptRules.Functions(opening);
        var listed = hosts.Where(h => NodeSshScriptRules.Visible(opening, datacenterId, h.EndpointId, h.Kind == EndpointKind.Pbs)).ToList();
        var ticked = listed.Where(h => NodeSshScriptRules.Preselect(opening,
            NodeSshScriptRules.Work(h.Online, h.ScriptVersion, h.NagRemoved, updateScript, removeNag), h.ScriptVersion,
            h.EndpointId == datacenterId, h.Node == node, updateScript)).ToList();
        return (listed, ticked);
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Source_DatacenterPage_ShouldOnlyOpenWithClusterOrDatacenter", Source_DatacenterPage_ShouldOnlyOpenWithClusterOrDatacenter),
            ("Open_FromADatacenterWithoutAnyJoinedNode_ShouldListNothingAndSayTheKeyIsNotInstalled (SshScriptOpening.Cluster)", () => Open_FromADatacenterWithoutAnyJoinedNode_ShouldListNothingAndSayTheKeyIsNotInstalled(SshScriptOpening.Cluster)),
            ("Open_FromADatacenterWithoutAnyJoinedNode_ShouldListNothingAndSayTheKeyIsNotInstalled (SshScriptOpening.Datacenter)", () => Open_FromADatacenterWithoutAnyJoinedNode_ShouldListNothingAndSayTheKeyIsNotInstalled(SshScriptOpening.Datacenter)),
            ("Open_FromADatacenterWithoutAnyJoinedNode_ShouldListNothingAndSayTheKeyIsNotInstalled (SshScriptOpening.Node)", () => Open_FromADatacenterWithoutAnyJoinedNode_ShouldListNothingAndSayTheKeyIsNotInstalled(SshScriptOpening.Node)),
            ("Open_FromADatacenter_ShouldListAndCheckOnlyItsNodes (SshScriptOpening.Cluster)", () => Open_FromADatacenter_ShouldListAndCheckOnlyItsNodes(SshScriptOpening.Cluster)),
            ("Open_FromADatacenter_ShouldListAndCheckOnlyItsNodes (SshScriptOpening.Datacenter)", () => Open_FromADatacenter_ShouldListAndCheckOnlyItsNodes(SshScriptOpening.Datacenter)),
            ("Open_FromADatacenter_ShouldListAndCheckOnlyItsNodes (SshScriptOpening.Node)", () => Open_FromADatacenter_ShouldListAndCheckOnlyItsNodes(SshScriptOpening.Node)),
            ("Open_FromAPbsSheet_ShouldListAndCheckThatPbsAlone", Open_FromAPbsSheet_ShouldListAndCheckThatPbsAlone),
            ("Open_FromHealth_ShouldBeTheOnlyOneListingEveryDatacenterAndPbs", Open_FromHealth_ShouldBeTheOnlyOneListingEveryDatacenterAndPbs),
            ("Open_FromTheClusterButtonOfMetz_ShouldCheckTheWholeClusterOfMetz", Open_FromTheClusterButtonOfMetz_ShouldCheckTheWholeClusterOfMetz),
            ("Open_FromTheDatacenterPoint_ShouldCheckOnlyItsLateNodes", Open_FromTheDatacenterPoint_ShouldCheckOnlyItsLateNodes),
            ("Open_FromANodeSheet_ShouldCheckThatNodeAlone", Open_FromANodeSheet_ShouldCheckThatNodeAlone),
            ("Source_DatacenterPage_ShouldOpenWithItsOwnId", () => Source_EveryOpening_ShouldPassTheEndpointItBelongsTo("Wilco.Web/Pages/Datacenters/DatacenterDetail.razor", @"ShowAsync\(opening, Id, _Overview\?\.Datacenter\.Name\)")),
            ("Source_NodeSheet_ShouldOpenWithItsDatacenterAndNode", () => Source_EveryOpening_ShouldPassTheEndpointItBelongsTo("Wilco.Web/Pages/Datacenters/NodeDetail.razor", @"ShowAsync\(SshScriptOpening\.Node, Id, d\.Datacenter\.Name, Node\)")),
            ("Source_PbsSheet_ShouldOpenWithItsOwnId", () => Source_EveryOpening_ShouldPassTheEndpointItBelongsTo("Wilco.Web/Pages/Pbs/PbsDetail.razor", @"ShowAsync\(SshScriptOpening\.Pbs, o\.Server\.Id, o\.Server\.Name\)")),
            ("Source_Health_ShouldOpenOnEveryDatacenter", () => Source_EveryOpening_ShouldPassTheEndpointItBelongsTo("Wilco.Web/Pages/Health/HealthPage.razor.cs", @"ShowAsync\(SshScriptOpening\.Health\)")));

        void Source_DatacenterPage_ShouldOnlyOpenWithClusterOrDatacenter()
        {
            // The Administration menu entry and the SSH key card (Cluster): never Health or Pbs from a datacenter (the item to see in the Summary is gone).
            var text = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web/Pages/Datacenters/DatacenterDetail.razor"));
            var header = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web/Pages/Datacenters/DatacenterHeader.razor"));
            Assert.Multiple(() =>
            {
                Assert.That(text, Does.Not.Contain("SshScriptOpening.Health").And.Not.Contain("SshScriptOpening.Pbs"));
                Assert.That(text, Does.Contain("ShowSshScriptAsync(SshScriptOpening.Cluster)"));
                Assert.That(header, Does.Contain("OnSshScript.InvokeAsync(SshScriptOpening.Cluster)"));
            });
        }

        void Open_FromADatacenterWithoutAnyJoinedNode_ShouldListNothingAndSayTheKeyIsNotInstalled(SshScriptOpening opening)
        {
            // Metz has no host reached by the key: the other datacenters never take its place in the list.
            var (listed, ticked) = Open(_Hosts.Where(h => h.EndpointId != "metz"), opening, "metz", "metz-host1");

            Assert.Multiple(() =>
            {
                Assert.That(listed, Is.Empty);
                Assert.That(ticked, Is.Empty);
                Assert.That(NodeSshScriptRules.NotInstalled(opening, listed.Count), Is.True);
            });
        }

        void Open_FromADatacenter_ShouldListAndCheckOnlyItsNodes(SshScriptOpening opening)
        {
            var (listed, ticked) = Open(_Hosts, opening, "metz", "metz-host2");

            Assert.Multiple(() =>
            {
                Assert.That(listed.Select(h => h.Node), Is.EquivalentTo(new[] { "metz-host1", "metz-host2", "metz-host3" }), "les nœuds de Metz, aucun autre datacenter, aucun PBS");
                Assert.That(ticked.Select(h => h.EndpointId).Distinct(), Is.EqualTo(new[] { "metz" }), "rien de coché hors de Metz (ni host19 de Datacenter B)");
                Assert.That(ticked, Is.Not.Empty);
            });
        }

        void Open_FromAPbsSheet_ShouldListAndCheckThatPbsAlone()
        {
            var (listed, ticked) = Open(_Hosts, SshScriptOpening.Pbs, "pbs1");

            Assert.Multiple(() =>
            {
                Assert.That(listed.Select(h => h.EndpointId), Is.EqualTo(new[] { "pbs1" }));
                Assert.That(ticked.Select(h => h.EndpointId), Is.EqualTo(new[] { "pbs1" }));
            });
        }

        void Open_FromHealth_ShouldBeTheOnlyOneListingEveryDatacenterAndPbs()
        {
            var (listed, ticked) = Open(_Hosts, SshScriptOpening.Health, null);

            Assert.Multiple(() =>
            {
                Assert.That(listed.Select(h => h.EndpointId).Distinct(), Is.EquivalentTo(new[] { "metz", "dc-a", "dc-b", "pbs1" }));
                Assert.That(ticked.Select(h => h.Node), Is.EquivalentTo(new[] { "metz-host2", "metz-host3", "pve-node-12", "localhost" }), "chaque hôte en retard");
            });
        }

        void Open_FromTheClusterButtonOfMetz_ShouldCheckTheWholeClusterOfMetz() =>
            Assert.That(Open(_Hosts, SshScriptOpening.Cluster, "metz").Checked.Select(h => h.Node), Is.EquivalentTo(new[] { "metz-host1", "metz-host2", "metz-host3" }));

        void Open_FromTheDatacenterPoint_ShouldCheckOnlyItsLateNodes() =>
            Assert.That(Open(_Hosts, SshScriptOpening.Datacenter, "metz").Checked.Select(h => h.Node), Is.EquivalentTo(new[] { "metz-host2", "metz-host3" }));

        void Open_FromANodeSheet_ShouldCheckThatNodeAlone() =>
            Assert.That(Open(_Hosts, SshScriptOpening.Node, "metz", "metz-host3").Checked.Select(h => h.Node), Is.EqualTo(new[] { "metz-host3" }));

        void Source_EveryOpening_ShouldPassTheEndpointItBelongsTo(string file, string call) =>
            Assert.That(ReadSource(Path.Combine(RepositoryRoot(), file)), Does.Match(call));
    }
}
