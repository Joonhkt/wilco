using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>New LXC: mount points, root access, creation parameters.</summary>
[TestFixture]
[SetCulture("fr-FR")]
public sealed class NewLxcRulesTests
{
    private const string Key = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl alice";

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("MountsRefusal_WhenPathIsChecked_ShouldAcceptOnlySimpleNonSystemPaths", MountsRefusal_WhenPathIsChecked_ShouldAcceptOnlySimpleNonSystemPaths),
            ("CreateValues_ShouldDescribeAnUnprivilegedContainerOnTheVnet", CreateValues_ShouldDescribeAnUnprivilegedContainerOnTheVnet),
            ("CreateValues_WhenPoolAndTags_ShouldPostThemAndOtherwiseOmitThem", CreateValues_WhenPoolAndTags_ShouldPostThemAndOtherwiseOmitThem),
            ("AccessRefusal_ShouldWantAPasswordOrAKey", AccessRefusal_ShouldWantAPasswordOrAKey),
            ("BridgeGateway_WhenOutsideTheNetworkOrEqualToTheAddress_ShouldBeRefused", BridgeGateway_WhenOutsideTheNetworkOrEqualToTheAddress_ShouldBeRefused),
            ("ApplianceFile_WhenTemplateFromTheRepository_ShouldGiveTheFileToDownload", ApplianceFile_WhenTemplateFromTheRepository_ShouldGiveTheFileToDownload),
            ("""ForThisArchitecture_WhenTheRepositoryListsArm64_ShouldHideIt ("debian-13-standard_13.6-1_amd64.tar.zst", null, true)""", () => ForThisArchitecture_WhenTheRepositoryListsArm64_ShouldHideIt("debian-13-standard_13.6-1_amd64.tar.zst", null, true)),
            ("""ForThisArchitecture_WhenTheRepositoryListsArm64_ShouldHideIt ("debian-13-standard_13.6-1_arm64.tar.zst", null, false)""", () => ForThisArchitecture_WhenTheRepositoryListsArm64_ShouldHideIt("debian-13-standard_13.6-1_arm64.tar.zst", null, false)),
            ("""ForThisArchitecture_WhenTheRepositoryListsArm64_ShouldHideIt ("debian-13-standard_13.6-1_arm64.tar.zst", "arm64", false)""", () => ForThisArchitecture_WhenTheRepositoryListsArm64_ShouldHideIt("debian-13-standard_13.6-1_arm64.tar.zst", "arm64", false)),
            ("""ForThisArchitecture_WhenTheRepositoryListsArm64_ShouldHideIt ("alpine-3.22-default_20250617_amd64.tar.xz", "amd64", true)""", () => ForThisArchitecture_WhenTheRepositoryListsArm64_ShouldHideIt("alpine-3.22-default_20250617_amd64.tar.xz", "amd64", true)),
            ("MountsRefusal_WhenTheSamePathTwice_ShouldRefuse", MountsRefusal_WhenTheSamePathTwice_ShouldRefuse),
            ("""ApplianceFile_WhenTemplateOnTheNodeOrNone_ShouldBeNull ("local:vztmpl/debian-12.tar.zst")""", () => ApplianceFile_WhenTemplateOnTheNodeOrNone_ShouldBeNull("local:vztmpl/debian-12.tar.zst")),
            ("ApplianceFile_WhenTemplateOnTheNodeOrNone_ShouldBeNull (null)", () => ApplianceFile_WhenTemplateOnTheNodeOrNone_ShouldBeNull(null)));

        void MountsRefusal_WhenPathIsChecked_ShouldAcceptOnlySimpleNonSystemPaths()
        {
            (string path, bool attendu)[] table =
            [
                ("/data", true),
                ("/srv/www", true),
                ("data", false),
                ("/etc", false),
                ("/", false),
                ("/a b", false),
                ("/..", false),
                ("/data/../etc", false),
                ("/data/./x", false),
                ("/data/.cache", true),
            ];
            var fautes = new List<string>();
            foreach (var (path, attendu) in table)
                try { Assert.That(MountsRefusal_WhenPathIsChecked_ShouldAcceptOnlySimpleNonSystemPathsCas(path), Is.EqualTo(attendu)); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({path}, {attendu}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void CreateValues_ShouldDescribeAnUnprivilegedContainerOnTheVnet()
        {
            var vnet = new NewVmVnetDto { Name = "v204", Prefix = "172.23.204", Gateway = 1, PrefixLength = 24 };
            var request = new NewLxcRequest
            {
                Storage = "ceph-vm", DiskGb = 8, Cores = 2, MemoryMb = 1536, Octet = 4, Mounts = [new NewLxcMountRequest("nas", 20, "/data/")], SshKeys = [Key]
            };

            var values = NewLxcRules.CreateValues(23204004, "netbox", "local:vztmpl/debian.tar.zst", request, vnet);

            Assert.Multiple(() =>
            {
                Assert.That(values["rootfs"], Is.EqualTo("ceph-vm:8"));
                Assert.That(values["mp0"], Is.EqualTo("nas:20,mp=/data,backup=1"), "sauvegardé avec le conteneur");
                Assert.That(values["net0"], Is.EqualTo("name=eth0,bridge=v204,ip=172.23.204.4/24,gw=172.23.204.1"));
                Assert.That((values["unprivileged"], values["features"], values["memory"]), Is.EqualTo(("1", "nesting=1", "1536")));
                Assert.That(values.ContainsKey("password"), Is.False);
                Assert.That(values["ssh-public-keys"], Is.EqualTo(Key));
            });
        }

        void CreateValues_WhenPoolAndTags_ShouldPostThemAndOtherwiseOmitThem()
        {
            var vnet = new NewVmVnetDto { Name = "v204", Prefix = "172.23.204", Gateway = 1, PrefixLength = 24 };
            var plain = new NewLxcRequest { Storage = "ceph-vm", DiskGb = 8, Cores = 1, MemoryMb = 512, Octet = 4, SshKeys = [Key] };

            var without = NewLxcRules.CreateValues(23204004, "a", "local:vztmpl/d.tar.zst", plain, vnet);
            var with = NewLxcRules.CreateValues(23204004, "a", "local:vztmpl/d.tar.zst", plain with { Pool = "client-acme", Tags = ["prod", "web"] }, vnet);

            Assert.Multiple(() =>
            {
                Assert.That(without.ContainsKey("pool") || without.ContainsKey("tags"), Is.False);
                Assert.That((with["pool"], with["tags"]), Is.EqualTo(("client-acme", "prod;web")));
            });
        }

        void AccessRefusal_ShouldWantAPasswordOrAKey()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NewLxcRules.AccessRefusal(null, []), Is.Not.Null, "ni l'un ni l'autre");
                Assert.That(NewLxcRules.AccessRefusal("abc", []), Is.Not.Null, "trop court");
                Assert.That(NewLxcRules.AccessRefusal("secret", []), Is.Null);
                Assert.That(NewLxcRules.AccessRefusal(null, [Key]), Is.Null);
                Assert.That(NewLxcRules.AccessRefusal(null, ["pas une clé"]), Is.Not.Null);
            });
        }

        void BridgeGateway_WhenOutsideTheNetworkOrEqualToTheAddress_ShouldBeRefused()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ProxmoxValidator.NewLxcBridge("vmbr0", null, "10.9.9.5/24", "192.168.5.1"), Is.EqualTo(Messages.NewLxc_Refusal_GatewayOutside), "hors du réseau");
                Assert.That(ProxmoxValidator.NewLxcBridge("vmbr0", null, "10.9.9.5/24", "10.9.10.1"), Is.EqualTo(Messages.NewLxc_Refusal_GatewayOutside), "autre /24");
                Assert.That(ProxmoxValidator.NewLxcBridge("vmbr0", null, "10.9.9.5/24", "10.9.9.5"), Is.EqualTo(Messages.NewLxc_Refusal_GatewayIsAddress), "= l'adresse");
                Assert.That(ProxmoxValidator.NewLxcBridge("vmbr0", null, "10.9.9.5/16", "10.9.200.1"), Is.Null, "dans un /16");
                Assert.That(ProxmoxValidator.NewLxcBridge("vmbr0", null, "10.9.9.5/24", "10.9.9.1"), Is.Null);
                Assert.That(ProxmoxValidator.NewLxcBridge("vmbr0", null, "10.9.9.5/24", null), Is.Null, "sans passerelle");
            });
        }

        void ApplianceFile_WhenTemplateFromTheRepository_ShouldGiveTheFileToDownload() =>
            Assert.That(NewLxcRules.ApplianceFile(NewLxcRules.ApplianceMark + "debian-12-standard_12.7-1_amd64.tar.zst"),
                Is.EqualTo("debian-12-standard_12.7-1_amd64.tar.zst"));

        void ForThisArchitecture_WhenTheRepositoryListsArm64_ShouldHideIt(string template, string? architecture, bool expected) =>
            Assert.That(NewLxcRules.ForThisArchitecture(template, architecture), Is.EqualTo(expected));

        void MountsRefusal_WhenTheSamePathTwice_ShouldRefuse() =>
            Assert.That(NewLxcRules.MountsRefusal([new NewLxcMountRequest("a", 10, "/data"), new NewLxcMountRequest("b", 10, "/data/")]), Does.StartWith("Point de montage refusé : « /data/ » (chemin absolu, hors dos"));

        void ApplianceFile_WhenTemplateOnTheNodeOrNone_ShouldBeNull(string? template) =>
            Assert.That(NewLxcRules.ApplianceFile(template), Is.Null);
    }

    private static bool MountsRefusal_WhenPathIsChecked_ShouldAcceptOnlySimpleNonSystemPathsCas(string path) =>
        NewLxcRules.MountsRefusal([new NewLxcMountRequest("ceph-vm", 10, path)]) is null;
}
