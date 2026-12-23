using Entities.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>
///     System and software seen by the fake QEMU agent: Windows Update follows the system of the inventory; a new VM (ISO, image or
///     cloud-init template) has the system of its source, nothing installed, and its agent stays silent while it boots from its install ISO; demo
///     data (Debian 13 template of Lyon, LXC template downloaded on a single node).
/// </summary>
[TestFixture]
public sealed class FakePveGuestSystemTests
{
    private const string Node = "pve-node-01";

    private static FakePveState State(int seed = 1) =>
        new(new FakePveOptions { ClusterName = "pve-test", Seed = seed, NodeCount = 3, TaskDuration = TimeSpan.Zero });

    private static string Text(FakeShellAnswer? answer) => string.Join("\n", answer?.Output ?? []);

    [TestCase(1)]
    [TestCase(2)]
    public void WindowsUpdate_WhenTheAgentSaysWindowsServer_ShouldOfferItsKbsAndNeverWindows11(int seed)
    {
        // Additional client VMs: one in four on Windows.
        var state = new FakePveState(new FakePveOptions { ClusterName = "pve-test", Seed = seed, NodeCount = 3, TaskDuration = TimeSpan.Zero, ExtraVms = 40 });
        var windows = state.Resources().Where(r => r.GetValueOrDefault("type") is "qemu" && r.GetValueOrDefault("status") is "running")
            .Select(r => state.Guest((string)r["node"]!, "qemu", (int)r["vmid"]!))
            .Where(g => !g.Template && (g.Config.GetValueOrDefault("ostype") ?? "").StartsWith("win", StringComparison.Ordinal)).ToList();
        Assume.That(windows, Is.Not.Empty);

        Assert.Multiple(() =>
        {
            foreach (var g in windows)
            {
                var pending = Text(state.PackagesSsh(g.Node, $"pkg-pending {g.VmId}"));
                var system = FakeSoftware.WindowsOs(g.VmId).Pretty;
                Assert.That(pending, Does.Not.Contain("Windows 11"), $"{g.Name} vue « {system} »");
                if (pending.Contains("cumulative pour Windows Server", StringComparison.Ordinal))
                    Assert.That(pending, Does.Contain(system.Contains("2012 R2", StringComparison.Ordinal) ? "Windows Server 2012 R2" : "Windows Server 2022"), g.Name);
            }
        });
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("NewVm_WhenInstalledFromAnIso_ShouldMuteTheAgentUntilTheIsoIsEjectedThenShowItsSystemAndNothingInstalled", NewVm_WhenInstalledFromAnIso_ShouldMuteTheAgentUntilTheIsoIsEjectedThenShowItsSystemAndNothingInstalled),
            ("Clone_WhenFromACloudTemplate_ShouldKeepTheTemplateSystemAndNothingInstalled", Clone_WhenFromACloudTemplate_ShouldKeepTheTemplateSystemAndNothingInstalled),
            ("DownloadAppliance_WhenOnTheLocalStorageOfANode_ShouldBeOnThatNodeOnly", DownloadAppliance_WhenOnTheLocalStorageOfANode_ShouldBeOnThatNodeOnly),
            ("LinuxOsFrom_WhenIsoImageOrModel_ShouldNameTheSystem", LinuxOsFrom_WhenIsoImageOrModel_ShouldNameTheSystem),
            ("CloudModels_WhenLyonDemo_ShouldHaveADebian13ModelMarkedLikeTheModelsPage", CloudModels_WhenLyonDemo_ShouldHaveADebian13ModelMarkedLikeTheModelsPage));

        void NewVm_WhenInstalledFromAnIso_ShouldMuteTheAgentUntilTheIsoIsEjectedThenShowItsSystemAndNothingInstalled()
        {
            var state = State();
            // Number 120001: derived from the number, it would be an AlmaLinux with Redis, guest-exec blocked.
            var created = state.CreateVm(Node, 120001, new Dictionary<string, string>
            {
                ["vmid"] = "120001", ["name"] = "t1-iso", ["ostype"] = "l26", ["cores"] = "2", ["memory"] = "4096", ["scsi0"] = "ceph-vm:50",
                ["ide2"] = "local:iso/debian-13.0.0-amd64-netinst.iso,media=cdrom", ["net0"] = "virtio,bridge=vmbr0", ["agent"] = "1", ["boot"] = "order=scsi0;ide2"
            });
            state.TaskStatus(Node, created);
            var guest = state.Guest(Node, "qemu", 120001);
            state.TaskStatus(Node, state.Power(guest, "start", 0));

            var booting = Assert.Throws<FakePveException>(() => state.AgentOsInfo(guest));
            state.SetConfig(guest, new Dictionary<string, string> { ["ide2"] = "none,media=cdrom" });
            var os = (Dictionary<string, object?>)state.AgentOsInfo(guest)["result"]!;
            var volumes = (List<Dictionary<string, object?>>)state.AgentFsInfo(guest)["result"]!;
            var listen = Text(state.Listen(Node, "120001"));

            Assert.Multiple(() =>
            {
                Assert.That(booting!.Message, Does.Contain("guest agent is not running"), "sur son ISO, l'agent n'est pas encore installé");
                Assert.That(os["pretty-name"], Is.EqualTo("Debian GNU/Linux 13 (trixie)"), "système de l'ISO, pas du n°");
                Assert.That(volumes.Where(v => v["disk"] is object[] { Length: > 0 }).Select(v => ((string)v["mountpoint"]!, (long)v["total-bytes"]!)),
                    Is.EqualTo(new[] { ("/", 50L << 30) }), "son seul disque, pas de /srv de 100 Go");
                Assert.That(listen, Does.Contain("os=debian|13|").And.Contain("pkgs=dpkg"));
                Assert.That(listen, Does.Not.Contain("redis").And.Not.Contain("nginx").And.Not.Contain("postgres"), "rien d'installé sur une VM neuve");
            });
        }

        void Clone_WhenFromACloudTemplate_ShouldKeepTheTemplateSystemAndNothingInstalled()
        {
            var state = State();
            var template = state.Resources().Where(r => r.GetValueOrDefault("vmid") is 9010)
                .Select(r => state.Guest((string)r["node"]!, "qemu", 9010)).Single();
            state.TaskStatus(template.Node, state.Clone(template, 120001, "web-01", full: true));
            var clone = state.Guest(template.Node, "qemu", 120001);
            state.TaskStatus(template.Node, state.Power(clone, "start", 0));

            var os = (Dictionary<string, object?>)state.AgentOsInfo(clone)["result"]!;
            var listen = Text(state.Listen(template.Node, "120001"));

            Assert.Multiple(() =>
            {
                Assert.That(template.Name, Is.EqualTo("tpl-debian13-cloud"));
                Assert.That(os["pretty-name"], Is.EqualTo("Debian GNU/Linux 13 (trixie)"), "système du modèle, pas AlmaLinux tiré du n°");
                Assert.That(listen, Does.Not.Contain("redis").And.Not.Contain("dnf").And.Not.Contain("pkgs=rpm"));
            });
        }

        void DownloadAppliance_WhenOnTheLocalStorageOfANode_ShouldBeOnThatNodeOnly()
        {
            var state = State();
            const string Ubuntu = "ubuntu-24.04-standard_24.04-2_amd64.tar.zst";
            state.TaskStatus(Node, state.DownloadAppliance(Node, "local", Ubuntu));

            IEnumerable<string> On(string node) => state.StorageContent(node, "local", "vztmpl", null).Select(i => (string)i["volid"]!);

            Assert.Multiple(() =>
            {
                Assert.That(On(Node), Does.Contain("local:vztmpl/" + Ubuntu));
                Assert.That(On("pve-node-02"), Does.Not.Contain("local:vztmpl/" + Ubuntu), "« local » est propre à chaque nœud");
                Assert.That(On("pve-node-02"), Does.Contain("local:vztmpl/debian-12-standard_12.7-1_amd64.tar.zst"), "le modèle de départ, sur chacun");
                Assert.That(() => state.DownloadAppliance("pve-node-02", "local", Ubuntu), Throws.Nothing, "à télécharger sur un autre nœud");
            });
        }

        void LinuxOsFrom_WhenIsoImageOrModel_ShouldNameTheSystem()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FakeSoftware.LinuxOsFrom("local:iso/ubuntu-24.04.1-live-server-amd64.iso")?.Pretty, Is.EqualTo("Ubuntu 24.04.3 LTS"));
                Assert.That(FakeSoftware.LinuxOsFrom("local:import/noble-server-cloudimg-amd64.img")?.Version, Is.EqualTo("24.04"));
                Assert.That(FakeSoftware.LinuxOsFrom("wilco-modele=rocky-9;image=2026-10-12 tpl-rocky-9")?.Id, Is.EqualTo("rocky"));
                Assert.That(FakeSoftware.LinuxOsFrom("local:iso/pfSense-CE-2.8.0-RELEASE-amd64.iso"), Is.Null, "rien à en tirer : système tiré du n°");
            });
        }

        void CloudModels_WhenLyonDemo_ShouldHaveADebian13ModelMarkedLikeTheModelsPage()
        {
            var state = new FakePveState(new FakePveOptions { ClusterName = "pve-lyon", Seed = 2, NodeCount = 3, TaskDuration = TimeSpan.Zero, Showcase = true });
            var model = state.Resources().Where(r => r.GetValueOrDefault("vmid") is 9204).Select(r => state.Guest((string)r["node"]!, "qemu", 9204)).Single();

            Assert.Multiple(() =>
            {
                Assert.That(CloudModelRules.ReadMark(model.Config["description"])?.Image, Is.EqualTo("debian-13"), "proposé par « Image prête »");
                Assert.That(model.Template, Is.True);
            });
        }
    }

    [Test]
    public void AgentOsInfo_ShouldGiveTheKernelFieldsOfTheRealAgent()
    {
        var state = new FakePveState(new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.Zero, ExtraVms = 40 });
        var running = state.Resources().Where(r => r.GetValueOrDefault("type") is "qemu" && r.GetValueOrDefault("status") is "running")
            .Select(r => state.Guest((string)r["node"]!, "qemu", (int)r["vmid"]!)).Where(g => !g.Template).ToList();
        var results = new List<(FakeGuest Guest, Dictionary<string, object?> Os)>();
        foreach (var g in running)
        {
            try
            {
                results.Add((g, (Dictionary<string, object?>)state.AgentOsInfo(g)["result"]!));
            }
            catch (FakePveException)
            {
                // agent absent or mute: no answer, like Proxmox.
            }
        }

        Assume.That(results, Is.Not.Empty);
        Assert.Multiple(() =>
        {
            foreach (var (g, os) in results)
            {
                Assert.That(os["kernel-release"], Is.Not.Null.And.Not.Empty, g.Name);
                Assert.That(os["kernel-version"], Is.Not.Null.And.Not.Empty, g.Name);
                Assert.That(os["machine"], Is.EqualTo("x86_64"), g.Name);
                if ((string)os["id"]! == "mswindows")
                    Assert.That(GuestServiceRules.Kernel((string)os["kernel-release"]!, (string)os["kernel-version"]!, "x86_64", true), Is.EqualTo("10.0.20348"), g.Name);
            }
        });
    }
}
