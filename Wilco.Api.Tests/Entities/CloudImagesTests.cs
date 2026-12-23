using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class CloudImagesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("NewVmRules_ShouldGiveTheStaticAddressAndRefuseALocalTemplateOnAnotherNode", NewVmRules_ShouldGiveTheStaticAddressAndRefuseALocalTemplateOnAnotherNode),
            ("ImportFileName_AndCreateValues_ShouldImportTheDiskAndAddTheCloudInitDrive", ImportFileName_AndCreateValues_ShouldImportTheDiskAndAddTheCloudInitDrive),
            ("FixValues_ShouldAddOnlyWhatIsMissing", FixValues_ShouldAddOnlyWhatIsMissing),
            ("All_ShouldBeHttpsWithUniqueIds", All_ShouldBeHttpsWithUniqueIds),
            ("PasswordUser_WhenWindows_ShouldNotGuessTheAccountName", PasswordUser_WhenWindows_ShouldNotGuessTheAccountName),
            ("""TemplateUser_WhenTemplateIsGiven_ShouldProposeItsOwnAccount ("tpl-alma9-cloud", null, false, "almalinux")""", () => TemplateUser_WhenTemplateIsGiven_ShouldProposeItsOwnAccount("tpl-alma9-cloud", null, false, "almalinux")),
            ("""TemplateUser_WhenTemplateIsGiven_ShouldProposeItsOwnAccount ("tpl-alma9-cloud", "jdoe", false, "jdoe")""", () => TemplateUser_WhenTemplateIsGiven_ShouldProposeItsOwnAccount("tpl-alma9-cloud", "jdoe", false, "jdoe")),
            ("""TemplateUser_WhenTemplateIsGiven_ShouldProposeItsOwnAccount ("TPL-Ubuntu-2404", null, false, "ubuntu")""", () => TemplateUser_WhenTemplateIsGiven_ShouldProposeItsOwnAccount("TPL-Ubuntu-2404", null, false, "ubuntu")),
            ("""TemplateUser_WhenTemplateIsGiven_ShouldProposeItsOwnAccount ("tpl-maison", null, false, "debian-par-defaut")""", () => TemplateUser_WhenTemplateIsGiven_ShouldProposeItsOwnAccount("tpl-maison", null, false, "debian-par-defaut")),
            ("""TemplateUser_WhenTemplateIsGiven_ShouldProposeItsOwnAccount ("tpl-win2022", "debian", true, "Administrator")""", () => TemplateUser_WhenTemplateIsGiven_ShouldProposeItsOwnAccount("tpl-win2022", "debian", true, "Administrator")),
            ("""AgentEnabled_ShouldReadBothForms ("1", true)""", () => AgentEnabled_ShouldReadBothForms("1", true)),
            ("""AgentEnabled_ShouldReadBothForms ("enabled=1,fstrim_cloned_disks=1", true)""", () => AgentEnabled_ShouldReadBothForms("enabled=1,fstrim_cloned_disks=1", true)),
            ("""AgentEnabled_ShouldReadBothForms ("0", false)""", () => AgentEnabled_ShouldReadBothForms("0", false)),
            ("""AgentEnabled_ShouldReadBothForms ("enabled=0", false)""", () => AgentEnabled_ShouldReadBothForms("enabled=0", false)),
            ("AgentEnabled_ShouldReadBothForms (null, false)", () => AgentEnabled_ShouldReadBothForms(null, false)));

        void NewVmRules_ShouldGiveTheStaticAddressAndRefuseALocalTemplateOnAnotherNode()
        {
            var vnet = new NewVmVnetDto { Name = "vnet20", Prefix = "172.23.20", Gateway = 254, PrefixLength = 24 };
            var local = new CloudTemplateDto { Node = "n1", Shared = false, CloudInitDrive = true, Agent = true, SerialConsole = true, DiskBytes = (3L << 30) + 1 };

            Assert.Multiple(() =>
            {
                Assert.That(NewVmRules.StaticAddress(vnet, 30), Is.EqualTo(("172.23.20.30/24", "172.23.20.254")));
                Assert.That(NewVmRules.PrefixLength("172.21.0.0/16"), Is.EqualTo(16));
                Assert.That(NewVmRules.PrefixLength("illisible"), Is.EqualTo(24));
                Assert.That(NewVmRules.TemplateDiskGb(local), Is.EqualTo(4), "arrondi au-dessus");
                Assert.That(NewVmRules.TemplateRefusal(local, "n1"), Is.Null);
                Assert.That(NewVmRules.TemplateRefusal(local, "n2"), Is.EqualTo("Disque local à n1."));
                Assert.That(NewVmRules.TemplateRefusal(local with { Agent = false }, "n1"), Is.EqualTo("Incomplet, sans l'agent QEMU (ISO et images)."));
                Assert.That(NewVmRules.TemplateMissing(local with { CloudInitDrive = false, SerialConsole = false }), Is.EqualTo("le lecteur cloud-init, la console série"));
            });
        }

        void ImportFileName_AndCreateValues_ShouldImportTheDiskAndAddTheCloudInitDrive()
        {
            var image = CloudImages.Find("ubuntu-2404")!;
            var file = CloudImages.ImportFileName(image, new DateOnly(2026, 10, 13));
            var values = CloudImages.CreateValues(9050, "tpl", "ceph-vm", CloudImages.ImportVolume("cephfs", file), image.OsType, 2, 2048, image.User, DiskOptions.Default(true));

            Assert.Multiple(() =>
            {
                Assert.That(file, Is.EqualTo("ubuntu-2404-20261013.qcow2"), "qcow2 même pour un .img d'Ubuntu");
                Assert.That(values["ciuser"], Is.EqualTo("ubuntu"), "compte de l'image, repris par les clones");
                Assert.That(values["scsi0"], Is.EqualTo("ceph-vm:0,import-from=cephfs:import/ubuntu-2404-20261013.qcow2,cache=writeback,discard=on,iothread=1,ssd=1"));
                Assert.That(values["ide2"], Is.EqualTo("ceph-vm:cloudinit"));
                Assert.That((values["agent"], values["serial0"], values["boot"]), Is.EqualTo(("enabled=1", "socket", "order=scsi0")));
                Assert.That(values.ContainsKey("net0"), Is.False, "carte posée au clonage, sur le VNet choisi");
            });
        }

        void FixValues_ShouldAddOnlyWhatIsMissing()
        {
            var linux = new CloudTemplateDto { Storage = "ceph-vm", CloudInitDrive = false, Agent = false, SerialConsole = false };
            var windows = new CloudTemplateDto { Storage = "ceph-vm", CloudInitDrive = true, Agent = true, Windows = true };

            Assert.Multiple(() =>
            {
                Assert.That(CloudImages.FixValues(linux, "ide2"),
                    Is.EquivalentTo(new Dictionary<string, string?> { ["ide2"] = "ceph-vm:cloudinit", ["agent"] = "enabled=1", ["serial0"] = "socket" }));
                Assert.That(CloudImages.FixValues(windows, "ide2"), Is.Empty, "Windows : ni console série, ni rien d'autre à ajouter");
                Assert.That(CloudImages.FreeIde(new Dictionary<string, string> { ["ide2"] = "none,media=cdrom" }), Is.EqualTo("ide0"));
            });
        }

        void All_ShouldBeHttpsWithUniqueIds()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CloudImages.All.Select(i => i.Id), Is.Unique);
                Assert.That(CloudImages.All.All(i => i.Url.StartsWith("https://", StringComparison.Ordinal)), Is.True);
                Assert.That(CloudImages.Find("debian-13")?.Host, Is.EqualTo("cloud.debian.org"));
            });
        }

        void PasswordUser_WhenWindows_ShouldNotGuessTheAccountName()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CloudImages.PasswordUser("win11"), Is.Empty, "le nom du compte suit la langue de la VM");
                Assert.That(CloudImages.PasswordUser("l26"), Is.EqualTo("root"));
            });
        }

        void TemplateUser_WhenTemplateIsGiven_ShouldProposeItsOwnAccount(string name, string? ciuser, bool windows, string expected) =>
            Assert.That(CloudImages.TemplateUser(new CloudTemplateDto { Name = name, CloudInitUser = ciuser, Windows = windows }, "debian-par-defaut"),
                Is.EqualTo(expected));

        void AgentEnabled_ShouldReadBothForms(string? agent, bool expected) =>
            Assert.That(CloudImages.AgentEnabled(agent), Is.EqualTo(expected));
    }
}
