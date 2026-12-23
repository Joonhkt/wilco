using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>
///     Fake Proxmox and Relocate: target-endpoint in the remote_migrate format, configuration sent on arrival (storages and bridges
///     changed), Proxmox refusals (running VM without online, lock), arrival (Sys.Incoming, number taken, VM locked until the end).
/// </summary>
[TestFixture]
public sealed class FakePveRelocationTests
{
    private static FakePveState State(params string[] denied) =>
        new(new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.FromMinutes(5), DeniedPrivileges = denied });

    private static FakeGuest RunningVm(FakePveState state)
    {
        var vm = state.Resources().First(r => r["type"] is "qemu" && r["status"] is "running" && r["template"] is 0 && r["vmid"] is not 114);
        return state.Guest((string)vm["node"]!, "qemu", (int)vm["vmid"]!);
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ReceiveRemote_WhenAllowed_ShouldCreateALockedVmReleasedByTheTunnelTask", ReceiveRemote_WhenAllowed_ShouldCreateALockedVmReleasedByTheTunnelTask),
            ("PrepareRemoteMigration_WhenMapped_ShouldMoveDisksAndBridges", PrepareRemoteMigration_WhenMapped_ShouldMoveDisksAndBridges),
            ("ParseEndpoint_WhenRealFormat_ShouldReadHostPortAndToken", ParseEndpoint_WhenRealFormat_ShouldReadHostPortAndToken),
            ("ReceiveRemote_WhenTokenLacksIncoming_ShouldRefuseLikeProxmox", ReceiveRemote_WhenTokenLacksIncoming_ShouldRefuseLikeProxmox));

        void ReceiveRemote_WhenAllowed_ShouldCreateALockedVmReleasedByTheTunnelTask()
        {
            var state = State();
            var config = new Dictionary<string, string> { ["name"] = "db-01", ["scsi0"] = "ceph-vm:vm-4321-disk-0,size=8G", ["net0"] = "virtio=BC:24:11:AA:00:01,bridge=vnet20" };

            var answer = state.ReceiveRemote("pve-node-01", "qemu", 4321, config, running: true);
            var arrived = state.Guest("pve-node-01", "qemu", 4321);

            Assert.Multiple(() =>
            {
                Assert.That(answer["upid"], Is.TypeOf<string>().And.Contains(":qmtunnel:4321:"));
                Assert.That(arrived.Lock, Is.EqualTo("migrate"), "verrouillée pendant la copie");
                Assert.That(arrived.Config["net0"], Does.Contain("BC:24:11:AA:00:01"), "MAC gardée");
                Assert.That(Assert.Throws<FakePveException>(() => state.ReceiveRemote("pve-node-01", "qemu", 4321, config, running: false))!.Message,
                    Does.Contain("already exists"));
                Assert.That(Assert.Throws<FakePveException>(() => state.ReceiveRemote("pve-node-01", "qemu", 4322,
                    new Dictionary<string, string> { ["scsi0"] = "absent:vm-4322-disk-0" }, running: false))!.Message, Does.Contain("absent"));
            });
        }

        void PrepareRemoteMigration_WhenMapped_ShouldMoveDisksAndBridges()
        {
            var state = State();
            var guest = RunningVm(state);

            var (config, running) = state.PrepareRemoteMigration(guest, online: true, restart: false, "ceph-lyon", "vmbr0:vnet20-lyon");

            Assert.Multiple(() =>
            {
                Assert.That(running, Is.True);
                Assert.That(config["scsi0"], Does.StartWith("ceph-lyon:vm-"));
                Assert.That(config["net0"], Does.Contain("bridge=vnet20-lyon"));
                Assert.That(Assert.Throws<FakePveException>(() => state.PrepareRemoteMigration(guest, online: false, restart: false, "ceph-lyon", "1"))!.Message,
                    Does.Contain("--online"));
            });
        }

        void ParseEndpoint_WhenRealFormat_ShouldReadHostPortAndToken()
        {
            var (host, port, token) = FakeRemoteMigration.ParseEndpoint("apitoken=PVEAPIToken=wilco@pve!c=0000-1111,host=172.22.0.12,fingerprint=AA:BB,port=8443");

            Assert.Multiple(() =>
            {
                Assert.That((host, port), Is.EqualTo(("172.22.0.12", 8443)));
                Assert.That(token, Is.EqualTo("PVEAPIToken=wilco@pve!c=0000-1111"));
                Assert.That(Assert.Throws<FakePveException>(() => FakeRemoteMigration.ParseEndpoint("host=172.22.0.12"))!.Status, Is.EqualTo(400));
                Assert.That(Assert.Throws<FakePveException>(() => FakeRemoteMigration.ParseEndpoint(null))!.Status, Is.EqualTo(400));
            });
        }

        void ReceiveRemote_WhenTokenLacksIncoming_ShouldRefuseLikeProxmox() =>
            Assert.That(Assert.Throws<FakePveException>(() => State("Sys.Incoming").ReceiveRemote("pve-node-01", "qemu", 4321, new Dictionary<string, string>(), false))!.Status,
                Is.EqualTo(403));
    }
}
