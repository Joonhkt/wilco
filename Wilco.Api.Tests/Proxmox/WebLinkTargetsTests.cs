using Entities.Models;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Targets of web links, computed once when a datacenter or a PBS server is added, then kept in the database (JSON).</summary>
[TestFixture]
public sealed class WebLinkTargetsTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Nodes_WhenClusterStatus_ShouldKeepNodesByNameWithTheirIp", Nodes_WhenClusterStatus_ShouldKeepNodesByNameWithTheirIp),
            ("Datastores_WhenListHasDuplicatesAndBlanks_ShouldKeepEachStoreOnceByName", Datastores_WhenListHasDuplicatesAndBlanks_ShouldKeepEachStoreOnceByName),
            ("Deserialize_WhenSerialized_ShouldGiveTheSameTargets", Deserialize_WhenSerialized_ShouldGiveTheSameTargets),
            ("Deserialize_WhenStoredValueIsUnreadable_ShouldGiveNoTarget (null)", () => Deserialize_WhenStoredValueIsUnreadable_ShouldGiveNoTarget(null)),
            ("""Deserialize_WhenStoredValueIsUnreadable_ShouldGiveNoTarget ("")""", () => Deserialize_WhenStoredValueIsUnreadable_ShouldGiveNoTarget("")),
            ("""Deserialize_WhenStoredValueIsUnreadable_ShouldGiveNoTarget ("pas du json")""", () => Deserialize_WhenStoredValueIsUnreadable_ShouldGiveNoTarget("pas du json")),
            ("""Deserialize_WhenStoredValueIsUnreadable_ShouldGiveNoTarget ("{\"name\":\"pve1\"}")""", () => Deserialize_WhenStoredValueIsUnreadable_ShouldGiveNoTarget("{\"name\":\"pve1\"}")),
            ("""Deserialize_WhenStoredValueIsUnreadable_ShouldGiveNoTarget ("[{\"name\":\"\"}]")""", () => Deserialize_WhenStoredValueIsUnreadable_ShouldGiveNoTarget("[{\"name\":\"\"}]")));

        void Nodes_WhenClusterStatus_ShouldKeepNodesByNameWithTheirIp()
        {
            var targets = WebLinkTargets.Nodes(
            [
                new PveClusterStatusItem { Type = "cluster", Name = "pve-paris", Nodes = 3 },
                new PveClusterStatusItem { Type = "node", Name = "pve2", Ip = "10.0.0.12" },
                new PveClusterStatusItem { Type = "node", Name = "pve1", Ip = " 10.0.0.11 " },
                new PveClusterStatusItem { Type = "node", Name = "pve3", Ip = "" },
                new PveClusterStatusItem { Type = "node", Name = "pve1", Ip = "10.0.0.99" },
                new PveClusterStatusItem { Type = "node", Name = " " }
            ]);

            Assert.That(targets, Is.EqualTo(new[]
            {
                new WebLinkTargetDto("pve1", "10.0.0.11"), new WebLinkTargetDto("pve2", "10.0.0.12"), new WebLinkTargetDto("pve3")
            }));
        }

        void Datastores_WhenListHasDuplicatesAndBlanks_ShouldKeepEachStoreOnceByName()
        {
            var targets = WebLinkTargets.Datastores(["backups", "archive", " backups ", "", "archive"]);

            Assert.That(targets, Is.EqualTo(new[] { new WebLinkTargetDto("archive"), new WebLinkTargetDto("backups") }));
        }

        void Deserialize_WhenSerialized_ShouldGiveTheSameTargets()
        {
            IReadOnlyList<WebLinkTargetDto> targets = [new("pve1", "10.0.0.11"), new("pve2")];

            Assert.That(WebLinkTargets.Deserialize(WebLinkTargets.Serialize(targets)), Is.EqualTo(targets));
        }

        void Deserialize_WhenStoredValueIsUnreadable_ShouldGiveNoTarget(string? json) =>
            Assert.That(WebLinkTargets.Deserialize(json), Is.Empty);
    }
}
