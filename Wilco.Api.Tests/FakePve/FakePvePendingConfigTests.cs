using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Proxmox;
using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>
///     Pending config changes of the fake Proxmox, in the real format (GET …/pending): a few demo VMs have some, "revert"
///     cancels them, a reboot (reboot) applies them, a reset does not.
/// </summary>
[TestFixture]
public sealed class FakePvePendingConfigTests
{
    private static (FakePveState State, FakeGuest Guest) Running()
    {
        var state = new FakePveState(new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.Zero });
        var guest = state.Guest("pve-node-01", "qemu", 100);
        guest.Pending["memory"] = "65536";
        guest.Pending["net0"] = null;
        return (state, guest);
    }

    private static IReadOnlyList<PendingConfigItem> Changes(FakePveState state, FakeGuest guest) =>
        PendingConfigRules.Changes(PendingConfigParser.Parse(JsonSerializer.SerializeToElement(state.PendingConfig(guest))), running: true);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("SetConfig_WhenTheVmRunsWithoutHotplug_ShouldPutCpuAndRamInPending", SetConfig_WhenTheVmRunsWithoutHotplug_ShouldPutCpuAndRamInPending),
            ("SetConfig_WhenTheAgentChangesOnARunningVm_ShouldWaitForTheRestart", SetConfig_WhenTheAgentChangesOnARunningVm_ShouldWaitForTheRestart),
            ("PendingConfig_ShouldUseTheRealFormat", PendingConfig_ShouldUseTheRealFormat),
            ("SetConfig_WhenTheAgentChangesOnAStoppedVm_ShouldApplyItAtOnce", SetConfig_WhenTheAgentChangesOnAStoppedVm_ShouldApplyItAtOnce),
            ("Power_WhenReboot_ShouldApplyThePendingChanges", Power_WhenReboot_ShouldApplyThePendingChanges),
            ("SetConfig_WhenRevert_ShouldDropThePendingChangeAndKeepTheValue", SetConfig_WhenRevert_ShouldDropThePendingChangeAndKeepTheValue),
            ("Showcase_WhenMetzDemo_ShouldHaveVmsWithPendingChanges", Showcase_WhenMetzDemo_ShouldHaveVmsWithPendingChanges),
            ("Power_WhenReset_ShouldKeepThePendingChanges", Power_WhenReset_ShouldKeepThePendingChanges));

        void SetConfig_WhenTheVmRunsWithoutHotplug_ShouldPutCpuAndRamInPending()
        {
            var (state, guest) = Running();
            guest.Pending.Clear();
            guest.Status = "running";
            var cores = guest.Config["cores"];
            var memory = (long.Parse(guest.Config["memory"], System.Globalization.CultureInfo.InvariantCulture) * 2).ToString(System.Globalization.CultureInfo.InvariantCulture);

            state.SetConfig(guest, new Dictionary<string, string> { ["cores"] = "12", ["memory"] = memory, ["description"] = "note" });

            Assert.Multiple(() =>
            {
                Assert.That(guest.Config["cores"], Is.EqualTo(cores), "appliqué au prochain redémarrage");
                Assert.That(Changes(state, guest).Select(c => c.Key), Is.EqualTo(new[] { "cores", "memory" }));
                Assert.That(guest.Config["description"], Is.EqualTo("note"), "à chaud");
                Assert.That(state.Config(guest)["memory"], Is.EqualTo(memory), "GET config : en attente appliqué, comme Proxmox");
                Assert.That(state.Config(guest, current: true)["cores"], Is.EqualTo(cores));
            });
        }

        void SetConfig_WhenTheAgentChangesOnARunningVm_ShouldWaitForTheRestart()
        {
            var (state, guest) = Running();
            guest.Pending.Clear();
            guest.Status = "running";
            guest.Config["agent"] = "1";

            state.SetConfig(guest, new Dictionary<string, string> { ["agent"] = "0" });
            var change = Changes(state, guest).Single();
            state.Power(guest, "reboot", 180);
            var after = Changes(state, guest);

            Assert.Multiple(() =>
            {
                Assert.That((change.Key, change.Value, change.Pending), Is.EqualTo(("agent", "1", "0")));
                Assert.That(after, Is.Empty);
                Assert.That(guest.Config["agent"], Is.EqualTo("0"), "appliqué au redémarrage");
            });
        }

        void PendingConfig_ShouldUseTheRealFormat()
        {
            var (state, guest) = Running();
            var rows = state.PendingConfig(guest);

            Assert.Multiple(() =>
            {
                Assert.That(rows.Single(r => (string)r["key"]! == "memory"), Does.ContainKey("value").And.ContainKey("pending"));
                Assert.That(rows.Single(r => (string)r["key"]! == "net0")["delete"], Is.EqualTo(1));
                Assert.That(rows.Single(r => (string)r["key"]! == "name"), Does.Not.ContainKey("pending").And.Not.ContainKey("delete"));
                Assert.That(Changes(state, guest).Select(c => c.Key), Is.EqualTo(new[] { "memory", "net0" }));
            });
        }

        void SetConfig_WhenTheAgentChangesOnAStoppedVm_ShouldApplyItAtOnce()
        {
            var (state, guest) = Running();
            guest.Pending.Clear();
            guest.Status = "stopped";

            state.SetConfig(guest, new Dictionary<string, string> { ["agent"] = "1" });

            Assert.Multiple(() =>
            {
                Assert.That(guest.Config["agent"], Is.EqualTo("1"));
                Assert.That(guest.Pending, Is.Empty);
            });
        }

        void Power_WhenReboot_ShouldApplyThePendingChanges()
        {
            var (state, guest) = Running();

            state.Power(guest, "reboot", 180);

            Assert.Multiple(() =>
            {
                Assert.That(Changes(state, guest), Is.Empty);
                Assert.That(guest.Config["memory"], Is.EqualTo("65536"));
                Assert.That(guest.Config, Does.Not.ContainKey("net0"));
            });
        }

        void SetConfig_WhenRevert_ShouldDropThePendingChangeAndKeepTheValue()
        {
            var (state, guest) = Running();
            var memory = guest.Config["memory"];

            state.SetConfig(guest, new Dictionary<string, string> { ["revert"] = "memory" });

            Assert.Multiple(() =>
            {
                Assert.That(Changes(state, guest).Select(c => c.Key), Is.EqualTo(new[] { "net0" }));
                Assert.That(guest.Config["memory"], Is.EqualTo(memory));
            });
        }

        void Showcase_WhenMetzDemo_ShouldHaveVmsWithPendingChanges()
        {
            var state = new FakePveState(new FakePveOptions { ClusterName = "pve-metz", Seed = 3, NodeCount = 3, Showcase = true });
            var json = JsonSerializer.SerializeToElement(state.Resources());
            var running = json.EnumerateArray()
                .Where(r => r.GetProperty("type").GetString() == "qemu" && r.GetProperty("status").GetString() == "running")
                .Select(r => state.Guest(r.GetProperty("node").GetString()!, "qemu", r.GetProperty("vmid").GetInt32()))
                .ToList();

            Assert.That(running.Count(g => Changes(state, g).Count > 0), Is.GreaterThanOrEqualTo(2));
        }

        void Power_WhenReset_ShouldKeepThePendingChanges()
        {
            var (state, guest) = Running();

            state.Power(guest, "reset", 180);

            Assert.That(Changes(state, guest), Has.Count.EqualTo(2));
        }
    }
}
