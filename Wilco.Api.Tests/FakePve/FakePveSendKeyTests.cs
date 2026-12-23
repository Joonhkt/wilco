using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>PUT …/qemu/{n°}/sendkey of the fake Proxmox: like Proxmox, a key to a running VM, refusal if it is stopped or without a key.</summary>
[TestFixture]
public sealed class FakePveSendKeyTests
{
    private static FakePveState State() => new(new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.Zero });

    [Test]
    public void SendKey_WhenTheVmRunsOrNot_ShouldAcceptOrRefuseLikeProxmox()
    {
        var state = State();
        var running = state.Resources().First(r => r.GetValueOrDefault("type") is "qemu" && r.GetValueOrDefault("status") is "running" && r.GetValueOrDefault("template") is not 1);
        var stopped = state.Resources().First(r => r.GetValueOrDefault("type") is "qemu" && r.GetValueOrDefault("status") is "stopped" && r.GetValueOrDefault("template") is not 1);
        var on = state.Guest((string)running["node"]!, "qemu", (int)running["vmid"]!);
        var off = state.Guest((string)stopped["node"]!, "qemu", (int)stopped["vmid"]!);

        Assert.Multiple(() =>
        {
            Assert.That(() => state.SendKey(on, "ret"), Throws.Nothing);
            Assert.That(() => state.SendKey(off, "ret"), Throws.TypeOf<FakePveException>().With.Message.Contains("not running"));
            Assert.That(() => state.SendKey(on, null), Throws.TypeOf<FakePveException>().With.Property("Errors").Matches<IReadOnlyDictionary<string, string>?>(e => e != null && e.ContainsKey("key")));
        });
    }
}
