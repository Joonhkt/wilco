using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>SDN of the fake Proxmox: configuration and running configuration, "pending=1" like Proxmox, apply through a task, refusals in the real format.</summary>
[TestFixture]
public sealed class FakePveSdnTests
{
    private const string Node = "pve-node-01";

    private static FakePveState State() => new(new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.Zero });

    private static Dictionary<string, string> Form(params (string Key, string Value)[] values) => values.ToDictionary(v => v.Key, v => v.Value);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("SdnPending_WhenAZoneAndAVnetAreCreated_ShouldShowThemNewUntilApplied", SdnPending_WhenAZoneAndAVnetAreCreated_ShouldShowThemNewUntilApplied),
            ("SdnPending_WhenAVnetIsChangedThenDeleted_ShouldShowChangedThenDeleted", SdnPending_WhenAVnetIsChangedThenDeleted_ShouldShowChangedThenDeleted),
            ("SdnCreateSubnet_WhenCreated_ShouldBeNamedAfterZoneNetworkAndMask", SdnCreateSubnet_WhenCreated_ShouldBeNamedAfterZoneNetworkAndMask),
            ("SdnDeleteZone_WhenAVnetUsesIt_ShouldFailLikeProxmox", SdnDeleteZone_WhenAVnetUsesIt_ShouldFailLikeProxmox),
            ("SdnCreateVnet_WhenTheTagIsTakenInTheZone_ShouldFail", SdnCreateVnet_WhenTheTagIsTakenInTheZone_ShouldFail),
            ("SdnRollback_WhenChangesArePending_ShouldPutTheRunningConfigurationBack", SdnRollback_WhenChangesArePending_ShouldPutTheRunningConfigurationBack));

        void SdnPending_WhenAZoneAndAVnetAreCreated_ShouldShowThemNewUntilApplied()
        {
            var state = State();
            state.SdnCreateZone(Form(("zone", "lab"), ("type", "vlan"), ("bridge", "vmbr1")));
            state.SdnCreateVnet(Form(("vnet", "vlan40"), ("zone", "lab"), ("tag", "40")));

            var zones = state.SdnPending("zones");
            var vnets = state.SdnPending("vnets");
            var before = state.SdnNodeZones(Node);

            state.SdnApply();
            var after = state.SdnPending("vnets");
            var nodeZones = state.SdnNodeZones(Node);

            Assert.Multiple(() =>
            {
                Assert.That(zones.Single(z => Equals(z["zone"], "lab"))["state"], Is.EqualTo("new"));
                var created = vnets.Single(v => Equals(v["vnet"], "vlan40"));
                Assert.That(created["state"], Is.EqualTo("new"));
                Assert.That(((Dictionary<string, object?>)created["pending"]!)["tag"], Is.EqualTo(40));
                Assert.That(vnets.Single(v => Equals(v["vnet"], "vnet20")).ContainsKey("state"), Is.False, "VNet en place inchangé");
                Assert.That(before.Select(z => z["zone"]), Is.EqualTo(new[] { "vlans" }), "zones en place seulement");
                Assert.That(after.Any(v => v.ContainsKey("state")), Is.False, "appliqué");
                Assert.That(nodeZones.Select(z => $"{z["zone"]}:{z["status"]}"), Is.EqualTo(new[] { "vlans:available", "lab:available" }));
            });
        }

        void SdnRollback_WhenChangesArePending_ShouldPutTheRunningConfigurationBack()
        {
            var state = State();
            state.SdnCreateZone(Form(("zone", "lab"), ("type", "vlan"), ("bridge", "vmbr1")));
            state.SdnCreateVnet(Form(("vnet", "vlan40"), ("zone", "lab"), ("tag", "40")));
            var before = state.SdnNodeZones(Node).Select(z => z["zone"]).ToList();

            state.SdnRollback();

            Assert.Multiple(() =>
            {
                Assert.That(state.SdnPending("zones").Any(z => z.ContainsKey("state")), Is.False, "plus rien en attente");
                Assert.That(state.SdnPending("vnets").Any(v => Equals(v["vnet"], "vlan40")), Is.False, "VNet non appliqué retiré");
                Assert.That(state.SdnPending("vnets").Any(v => Equals(v["vnet"], "vnet20")), Is.True, "VNet en place gardé");
                Assert.That(state.SdnNodeZones(Node).Select(z => z["zone"]), Is.EqualTo(before), "nœuds non touchés");
            });
        }

        void SdnPending_WhenAVnetIsChangedThenDeleted_ShouldShowChangedThenDeleted()
        {
            var state = State();
            state.SdnUpdateVnet("vnet20", Form(("zone", "vlans"), ("tag", "20"), ("delete", "alias")));
            var changed = state.SdnPending("vnets").Single(v => Equals(v["vnet"], "vnet20"));
            state.SdnDeleteSubnet("vnet20", "vlans-10.0.120.0-24");
            state.SdnDeleteVnet("vnet20");
            var deleted = state.SdnPending("vnets").Single(v => Equals(v["vnet"], "vnet20"));

            Assert.Multiple(() =>
            {
                Assert.That(changed["state"], Is.EqualTo("changed"));
                Assert.That(((Dictionary<string, object?>)changed["pending"]!)["alias"], Is.EqualTo("deleted"));
                Assert.That(deleted["state"], Is.EqualTo("deleted"));
                Assert.That(state.SdnVnets().Any(v => Equals(v["vnet"], "vnet20")), Is.False);
            });
        }

        void SdnCreateSubnet_WhenCreated_ShouldBeNamedAfterZoneNetworkAndMask()
        {
            var state = State();
            state.SdnCreateSubnet("vnet30", Form(("subnet", "10.0.131.0/24"), ("type", "subnet"), ("gateway", "10.0.131.1"), ("snat", "1")));

            var subnet = state.SdnSubnets("vnet30").Single(s => Equals(s["cidr"], "10.0.131.0/24"));

            Assert.Multiple(() =>
            {
                Assert.That(subnet["subnet"], Is.EqualTo("vlans-10.0.131.0-24"));
                Assert.That(subnet["snat"], Is.EqualTo(1));
                Assert.That(state.SdnPending("subnets", "vnet30").Single(s => Equals(s["subnet"], "vlans-10.0.131.0-24"))["state"], Is.EqualTo("new"));
            });
        }

        void SdnDeleteZone_WhenAVnetUsesIt_ShouldFailLikeProxmox()
        {
            var error = Assert.Throws<FakePveException>(() => State().SdnDeleteZone("vlans"));

            Assert.That(error!.Status, Is.EqualTo(500));
        }

        void SdnCreateVnet_WhenTheTagIsTakenInTheZone_ShouldFail()
        {
            var error = Assert.Throws<FakePveException>(() => State().SdnCreateVnet(Form(("vnet", "dmz2"), ("zone", "vlans"), ("tag", "20"))));

            Assert.That(error!.Message, Does.Contain("tag 20"));
        }
    }
}
