using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Entities;

/// <summary>Host vulnerabilities: node number, packages read through apt/versions or "host-packages", same matching as VMs.</summary>
[TestFixture]
public sealed class HostSoftwareRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Queries_WhenANodeIsReadByItsSshKey_ShouldAskOsvLikeForAVm", Queries_WhenANodeIsReadByItsSshKey_ShouldAskOsvLikeForAVm),
            ("FromAptVersions_WhenTheFakeAnswersInTheRealFormat_ShouldKeepInstalledVersionsAndDebianOfProxmox", FromAptVersions_WhenTheFakeAnswersInTheRealFormat_ShouldKeepInstalledVersionsAndDebianOfProxmox),
            ("NodeKey_WhenTwoNodesAreNamed_ShouldBeNegativeStableAndDistinct", NodeKey_WhenTwoNodesAreNamed_ShouldBeNegativeStableAndDistinct),
            ("FromAptVersions_WhenNothingIsReadable_ShouldBeNull", FromAptVersions_WhenNothingIsReadable_ShouldBeNull));

        void Queries_WhenANodeIsReadByItsSshKey_ShouldAskOsvLikeForAVm()
        {
            var state = new FakePveState(new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.Zero });
            var answer = JsonSerializer.SerializeToElement(state.FakeSsh("pve-node-01", "host-packages"));
            var read = SoftwareProbeParser.Parse(string.Join('\n', answer.GetProperty("output").EnumerateArray().Select(l => l.GetString())))!;
            var node = new GuestRefDto { DatacenterId = "dc1", VmId = HostSoftwareRules.NodeKey("pve-node-01"), Name = "pve-node-01", Node = "pve-node-01" };

            var queries = VulnerabilityRules.Queries(new GuestSoftwareInput(node, null, read, [], new HashSet<int>(), DateTimeOffset.UnixEpoch), []);

            Assert.Multiple(() =>
            {
                Assert.That(answer.GetProperty("exit").GetInt32(), Is.Zero);
                Assert.That(FakePveState.ReadOnlySsh("host-packages"), Is.True, "lecture seule : permise sans armement");
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.HostPackages), Is.False);
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.HostPackages), Is.EqualTo(36));
                Assert.That(read.Os?.Id, Is.EqualTo("debian"));
                Assert.That(queries, Has.Some.Matches<OsvQuery>(q => q is { Ecosystem: "Debian:12", Name: "openssl" }), "même confrontation que pour une VM");
            });
        }

        void FromAptVersions_WhenTheFakeAnswersInTheRealFormat_ShouldKeepInstalledVersionsAndDebianOfProxmox()
        {
            var response = JsonSerializer.SerializeToElement(new { data = FakePveState.AptVersions() });

            var read = HostSoftwareRules.FromAptVersions(response);

            Assert.Multiple(() =>
            {
                Assert.That(read?.Packages.Single(p => p.Name == "pve-manager").Version, Is.EqualTo("9.0.10"), "OldVersion : la version en place, pas la candidate");
                Assert.That(read?.Packages.Select(p => p.Name), Does.Not.Contain("ceph"), "paquet pas installé : ignoré");
                Assert.That((read?.Os?.Id, read?.Os?.Version), Is.EqualTo(("debian", "13")), "Proxmox VE 9 : Debian 13");
                Assert.That(read?.Manager, Is.EqualTo("dpkg"));
            });
        }

        void NodeKey_WhenTwoNodesAreNamed_ShouldBeNegativeStableAndDistinct()
        {
            Assert.Multiple(() =>
            {
                Assert.That(HostSoftwareRules.NodeKey("pve-node-01"), Is.Negative);
                Assert.That(HostSoftwareRules.NodeKey("pve-node-01"), Is.EqualTo(-1 - (int)(Fnv("pve-node-01") & 0x3FFFFFFF)), "FNV-1a : même n° à chaque démarrage");
                Assert.That(HostSoftwareRules.NodeKey("pve-node-01"), Is.Not.EqualTo(HostSoftwareRules.NodeKey("pve-node-02")));
                Assert.That(HostSoftwareRules.IsNode(HostSoftwareRules.NodeKey("pve1")), Is.True);
                Assert.That(HostSoftwareRules.IsNode(101), Is.False);
            });
        }

        void FromAptVersions_WhenNothingIsReadable_ShouldBeNull()
        {
            Assert.Multiple(() =>
            {
                Assert.That(HostSoftwareRules.FromAptVersions(JsonSerializer.SerializeToElement(new { data = Array.Empty<object>() })), Is.Null);
                Assert.That(HostSoftwareRules.FromAptVersions(JsonSerializer.SerializeToElement(new { data = "x" })), Is.Null);
                Assert.That(HostSoftwareRules.DebianOf("6.4"), Is.Null);
            });
        }
    }

    private static uint Fnv(string text)
    {
        var hash = 2166136261u;
        foreach (var c in text)
            hash = (hash ^ c) * 16777619u;
        return hash;
    }
}
