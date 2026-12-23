using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>Shutdown with <c>timeout</c> and <c>forceStop</c>, fake Proxmox side: a mute OS is forcibly cut, otherwise the task fails.</summary>
[TestFixture]
public sealed class FakePveShutdownOptionsTests
{
    private const string Node = "pve-node-01";

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Power_WhenShutdownFailsWithoutForceStop_ShouldFailTheTaskAndKeepTheVmOn", Power_WhenShutdownFailsWithoutForceStop_ShouldFailTheTaskAndKeepTheVmOn),
            ("Power_WhenShutdownFailsWithForceStop_ShouldStopTheVmAndSucceed", Power_WhenShutdownFailsWithForceStop_ShouldStopTheVmAndSucceed),
            ("Power_WhenTimeoutAndForceStopAreGiven_ShouldNameThemInTheTaskLog", Power_WhenTimeoutAndForceStopAreGiven_ShouldNameThemInTheTaskLog));

        static FakePveState State() => new(new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.Zero });

        static FakeGuest Running(FakePveState state)
        {
            var guest = state.Guest(Node, "qemu", 100);
            guest.Status = "running";
            return guest;
        }

        void Power_WhenShutdownFailsWithoutForceStop_ShouldFailTheTaskAndKeepTheVmOn()
        {
            var state = State();
            var guest = Running(state);
            state.FailPower(guest.VmId, 1);
            var status = state.TaskStatus(Node, state.Power(guest, "shutdown", 60));
            Assert.Multiple(() =>
            {
                Assert.That((string?)status["exitstatus"], Does.Contain("timeout"));
                Assert.That(guest.Status, Is.EqualTo("running"));
            });
        }

        void Power_WhenShutdownFailsWithForceStop_ShouldStopTheVmAndSucceed()
        {
            var state = State();
            var guest = Running(state);
            state.FailPower(guest.VmId, 1);
            var status = state.TaskStatus(Node, state.Power(guest, "shutdown", 60, forceStop: true));
            Assert.Multiple(() =>
            {
                Assert.That((string?)status["exitstatus"], Is.EqualTo("OK"));
                Assert.That(guest.Status, Is.EqualTo("stopped"));
            });
        }

        void Power_WhenTimeoutAndForceStopAreGiven_ShouldNameThemInTheTaskLog()
        {
            var state = State();
            var guest = Running(state);
            var upid = state.Power(guest, "shutdown", 45, forceStop: true);
            var log = string.Join("\n", state.TaskLog(Node, upid, 0, 50).Select(l => l["t"]));
            Assert.That(log, Does.Contain("timeout 45s").And.Contain("forceStop"));
        }
    }
}
