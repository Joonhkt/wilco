using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Ceph with mixed versions: the most recent one, the lagging hosts, those that have it.</summary>
[TestFixture]
public sealed class CephMixedVersionsTests
{
    private static CephOsdHostDto Host(string name, string? version, params string[] osds) =>
        new() { Name = name, Version = version, Osds = [.. osds.Select((v, i) => new CephOsdDto { Id = i, Name = $"osd.{i}", Version = v })] };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Mixed_WhenOneHostIsBehind_ShouldNameItAndTheNewestVersion", Mixed_WhenOneHostIsBehind_ShouldNameItAndTheNewestVersion),
            ("Mixed_WhenAllHostsAgreeOrAreUnread_ShouldSayNothing", Mixed_WhenAllHostsAgreeOrAreUnread_ShouldSayNothing));

        void Mixed_WhenOneHostIsBehind_ShouldNameItAndTheNewestVersion()
        {
            var mixed = CephPageRules.Mixed([Host("pve-node-02", "19.2.3"), Host("pve-node-01", "19.2.2"), Host("pve-node-03", null, "19.2.3")]);

            Assert.Multiple(() =>
            {
                Assert.That(mixed!.Newest, Is.EqualTo("19.2.3"));
                Assert.That(mixed.Behind, Is.EqualTo(new[] { new CephHostVersion("pve-node-01", "19.2.2") }));
                Assert.That(mixed.UpToDate, Is.EqualTo(new[] { "pve-node-02", "pve-node-03" }));
            });
        }

        void Mixed_WhenAllHostsAgreeOrAreUnread_ShouldSayNothing() =>
            Assert.Multiple(() =>
            {
                Assert.That(CephPageRules.Mixed([Host("a", "19.2.3"), Host("b", "19.2.3")]), Is.Null);
                Assert.That(CephPageRules.Mixed([Host("a", "19.2.3"), Host("b", null)]), Is.Null);
                Assert.That(CephPageRules.Mixed([Host("a", "19.2.10"), Host("b", "19.2.9")])!.Newest, Is.EqualTo("19.2.10"));
            });
    }
}
