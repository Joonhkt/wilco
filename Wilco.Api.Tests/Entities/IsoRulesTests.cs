using System.Diagnostics;
using Entities.Models;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>ISO images: CD drive of a VM, upload storage, name taken from an address or a local file, validation.</summary>
[TestFixture]
public sealed class IsoRulesTests
{
    /// <summary>The parameters of a signed address ("?token=…") do not go into the audit.</summary>
    [Test]
    public void ForAudit_WhenTheAddressHasAQuery_ShouldMaskIt()
    {
        Assert.Multiple(() =>
        {
            Assert.That(IsoRules.ForAudit("https://depot.example/iso/debian.iso?token=S3cret#x"), Does.Not.Contain("S3cret").And.Contain("debian.iso"));
            Assert.That(IsoRules.ForAudit("https://depot.example/iso/debian.iso"), Is.EqualTo("https://depot.example/iso/debian.iso"));
        });
    }

    private static GuestDisk Cd(string key, string? storage, string volume) => new() { Key = key, Storage = storage, Volume = volume, IsCdrom = true };

    private static GuestDisk Disk(string key) => new() { Key = key, Storage = "ceph-vm", Volume = $"vm-100-{key}" };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("IsoUrl_WhenPublicAddress_ShouldAcceptOnlyHttps", IsoUrl_WhenPublicAddress_ShouldAcceptOnlyHttps),
            ("ChooseStorage_ShouldPreferTheSettingThenTheStorageHoldingTheMostIsos", ChooseStorage_ShouldPreferTheSettingThenTheStorageHoldingTheMostIsos),
            ("DriversDownload_WhenTheNodeHasIsoStorages_ShouldTakeTheConfiguredOneOrTheBestFilled", DriversDownload_WhenTheNodeHasIsoStorages_ShouldTakeTheConfiguredOneOrTheBestFilled),
            ("WithUsage_WhenTheStorageIsLocal_ShouldOnlyMarkTheCopyOfTheVmNode", WithUsage_WhenTheStorageIsLocal_ShouldOnlyMarkTheCopyOfTheVmNode),
            ("IsLastCopy_WhenAnotherNodeKeepsTheSameVolume_ShouldKeepItsOrigin", IsLastCopy_WhenAnotherNodeKeepsTheSameVolume_ShouldKeepItsOrigin),
            ("WithSources_WhenAnIsoWasDownloadedByUrl_ShouldCarryItsAddressAndChecksumOnly", WithSources_WhenAnIsoWasDownloadedByUrl_ShouldCarryItsAddressAndChecksumOnly),
            ("IsSourceStoreFailure_WhenDatabaseDoesNotAnswer_ShouldBeTolerated", IsSourceStoreFailure_WhenDatabaseDoesNotAnswer_ShouldBeTolerated),
            ("InsertTarget_WhenNoDriveOrOnlyLoadedOnes_ShouldAddTheFirstFreeScsiDrive", InsertTarget_WhenNoDriveOrOnlyLoadedOnes_ShouldAddTheFirstFreeScsiDrive),
            ("Choices_WhenWindows_ShouldPutTheVirtioDriversFirstThenTheNewest", Choices_WhenWindows_ShouldPutTheVirtioDriversFirstThenTheNewest),
            ("LoadedIn_WhenTheIsoIsAlreadyInADrive_ShouldGiveThatDrive", LoadedIn_WhenTheIsoIsAlreadyInADrive_ShouldGiveThatDrive),
            ("InsertCandidates_WhenAVmAlreadyHasTheIso_ShouldLeaveItOut", InsertCandidates_WhenAVmAlreadyHasTheIso_ShouldLeaveItOut),
            ("CdValueAndEject_ShouldBeProxmoxCdromValues", CdValueAndEject_ShouldBeProxmoxCdromValues),
            ("""SafeFileName_ShouldGiveANameProxmoxAccepts ("Win Server 2022 (FR).iso", "Win_Server_2022_FR_.iso")""", () => SafeFileName_ShouldGiveANameProxmoxAccepts("Win Server 2022 (FR).iso", "Win_Server_2022_FR_.iso")),
            ("""SafeFileName_ShouldGiveANameProxmoxAccepts ("débian 13.iso", "debian_13.iso")""", () => SafeFileName_ShouldGiveANameProxmoxAccepts("débian 13.iso", "debian_13.iso")),
            ("""SafeFileName_ShouldGiveANameProxmoxAccepts ("virtio-win-0.1.262.iso", "virtio-win-0.1.262.iso")""", () => SafeFileName_ShouldGiveANameProxmoxAccepts("virtio-win-0.1.262.iso", "virtio-win-0.1.262.iso")),
            ("ReplaceTarget_WhenACdIsLoaded_ShouldGiveItsDrive", ReplaceTarget_WhenACdIsLoaded_ShouldGiveItsDrive),
            ("WithUsage_WhenTheStorageIsShared_ShouldMarkItForVmsOfEveryNode", WithUsage_WhenTheStorageIsShared_ShouldMarkItForVmsOfEveryNode),
            ("ForAudit_WhenAddressCarriesCredentials_ShouldMaskThem", ForAudit_WhenAddressCarriesCredentials_ShouldMaskThem),
            ("InsertTarget_WhenAnEmptyDriveExists_ShouldUseIt", InsertTarget_WhenAnEmptyDriveExists_ShouldUseIt),
            ("InsertTarget_WhenEveryScsiNumberIsTaken_ShouldGiveNothing", InsertTarget_WhenEveryScsiNumberIsTaken_ShouldGiveNothing),
            ("Loaded_ShouldKeepOnlyDrivesHoldingAnIso", Loaded_ShouldKeepOnlyDrivesHoldingAnIso),
            ("Loaded_WhenACloudInitDriveIsPresent_ShouldNeverTakeItForAnIso", Loaded_WhenACloudInitDriveIsPresent_ShouldNeverTakeItForAnIso),
            ("RenameIso_WhenNamesAreSafe_ShouldRenameWithoutOverwritingAndRefuseTheRest", RenameIso_WhenNamesAreSafe_ShouldRenameWithoutOverwritingAndRefuseTheRest),
            ("DriversDownload_WhenTheFileIsNotNamedVirtioWin_ShouldPrefixItToBeRecognized", DriversDownload_WhenTheFileIsNotNamedVirtioWin_ShouldPrefixItToBeRecognized),
            ("""FileNameFromUrl_ShouldTakeTheLastSegmentWhenItIsAnIso ("https://fedorapeople.org/a/stable-virtio/virtio-win.iso", "virtio-win.iso")""", () => FileNameFromUrl_ShouldTakeTheLastSegmentWhenItIsAnIso("https://fedorapeople.org/a/stable-virtio/virtio-win.iso", "virtio-win.iso")),
            ("""FileNameFromUrl_ShouldTakeTheLastSegmentWhenItIsAnIso ("https://example.com/debian-13.0.0-amd64-netinst.iso?x=1", "debian-13.0.0-amd64-netinst.iso")""", () => FileNameFromUrl_ShouldTakeTheLastSegmentWhenItIsAnIso("https://example.com/debian-13.0.0-amd64-netinst.iso?x=1", "debian-13.0.0-amd64-netinst.iso")),
            ("""FileNameFromUrl_ShouldTakeTheLastSegmentWhenItIsAnIso ("https://example.com/download", "")""", () => FileNameFromUrl_ShouldTakeTheLastSegmentWhenItIsAnIso("https://example.com/download", "")),
            ("""FileNameFromUrl_ShouldTakeTheLastSegmentWhenItIsAnIso ("pas une adresse", "")""", () => FileNameFromUrl_ShouldTakeTheLastSegmentWhenItIsAnIso("pas une adresse", "")),
            ("Modèles › Windows : l'ISO de réponses de Wilco jamais proposée, le média Windows d'abord", () => Assert.That(
                IsoNames.WindowsInstallIsos(["cephfs:iso/vm-win1-unattend.iso", "cephfs:iso/virtio-win-0.1.262.iso", "cephfs:iso/autounattend.iso",
                    "cephfs:iso/winget-tools.iso", "cephfs:iso/26100.1742.240906-0331.ge_release_svc_refresh_SERVER_EVAL_x64FRE_fr-fr.iso",
                    "cephfs:iso/WS2025.iso", "cephfs:iso/debian-13.iso"]),
                Is.EqualTo(new[] { "cephfs:iso/26100.1742.240906-0331.ge_release_svc_refresh_SERVER_EVAL_x64FRE_fr-fr.iso", "cephfs:iso/WS2025.iso",
                    "cephfs:iso/winget-tools.iso" }))),
            ("""IsoFileName_ShouldAcceptOnlySafeIsoNames ("debian.iso", true)""", () => IsoFileName_ShouldAcceptOnlySafeIsoNames("debian.iso", true)),
            ("""IsoFileName_ShouldAcceptOnlySafeIsoNames ("boot.IMG", true)""", () => IsoFileName_ShouldAcceptOnlySafeIsoNames("boot.IMG", true)),
            ("""IsoFileName_ShouldAcceptOnlySafeIsoNames ("../etc/passwd.iso", false)""", () => IsoFileName_ShouldAcceptOnlySafeIsoNames("../etc/passwd.iso", false)),
            ("""IsoFileName_ShouldAcceptOnlySafeIsoNames ("debian.txt", false)""", () => IsoFileName_ShouldAcceptOnlySafeIsoNames("debian.txt", false)),
            ("""IsoFileName_ShouldAcceptOnlySafeIsoNames ("", false)""", () => IsoFileName_ShouldAcceptOnlySafeIsoNames("", false)),
            ("""IsoVolume_ShouldAcceptOnlyAnIsoVolumeWithoutOptions ("local:iso/virtio-win-0.1.262.iso", true)""", () => IsoVolume_ShouldAcceptOnlyAnIsoVolumeWithoutOptions("local:iso/virtio-win-0.1.262.iso", true)),
            ("""IsoVolume_ShouldAcceptOnlyAnIsoVolumeWithoutOptions ("nfs-lab:iso/Win Server.iso", true)""", () => IsoVolume_ShouldAcceptOnlyAnIsoVolumeWithoutOptions("nfs-lab:iso/Win Server.iso", true)),
            ("""IsoVolume_ShouldAcceptOnlyAnIsoVolumeWithoutOptions ("local:iso/a.iso,media=disk", false)""", () => IsoVolume_ShouldAcceptOnlyAnIsoVolumeWithoutOptions("local:iso/a.iso,media=disk", false)),
            ("""IsoVolume_ShouldAcceptOnlyAnIsoVolumeWithoutOptions ("local:vm-100-disk-0", false)""", () => IsoVolume_ShouldAcceptOnlyAnIsoVolumeWithoutOptions("local:vm-100-disk-0", false)),
            ("""IsoVolume_ShouldAcceptOnlyAnIsoVolumeWithoutOptions ("local:iso/../x.iso", false)""", () => IsoVolume_ShouldAcceptOnlyAnIsoVolumeWithoutOptions("local:iso/../x.iso", false)),
            ("IsoChecksum_WhenOptionalSha256_ShouldAcceptEmptyOrSixtyFourHexCharacters (null, true)", () => IsoChecksum_WhenOptionalSha256_ShouldAcceptEmptyOrSixtyFourHexCharacters(null, true)),
            ("""IsoChecksum_WhenOptionalSha256_ShouldAcceptEmptyOrSixtyFourHexCharacters ("", true)""", () => IsoChecksum_WhenOptionalSha256_ShouldAcceptEmptyOrSixtyFourHexCharacters("", true)),
            ("""IsoChecksum_WhenOptionalSha256_ShouldAcceptEmptyOrSixtyFourHexCharacters ("9F86D081884C7D659A2FEAA0C55AD015A3BF4F1B2B0B822CD15D6C15B0F00A08", true)""", () => IsoChecksum_WhenOptionalSha256_ShouldAcceptEmptyOrSixtyFourHexCharacters("9F86D081884C7D659A2FEAA0C55AD015A3BF4F1B2B0B822CD15D6C15B0F00A08", true)),
            ("""IsoChecksum_WhenOptionalSha256_ShouldAcceptEmptyOrSixtyFourHexCharacters ("9f86d081", false)""", () => IsoChecksum_WhenOptionalSha256_ShouldAcceptEmptyOrSixtyFourHexCharacters("9f86d081", false)),
            ("""IsoChecksum_WhenOptionalSha256_ShouldAcceptEmptyOrSixtyFourHexCharacters ("zz86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08", false)""", () => IsoChecksum_WhenOptionalSha256_ShouldAcceptEmptyOrSixtyFourHexCharacters("zz86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08", false)),
            ("UploadFits_ShouldKeepTheMarginFreeOnTheSystemDisk (4L << 30, 31L << 30, 10L << 30, 10, true)", () => UploadFits_ShouldKeepTheMarginFreeOnTheSystemDisk(4L << 30, 31L << 30, 10L << 30, 10, true)),
            ("UploadFits_ShouldKeepTheMarginFreeOnTheSystemDisk (7L << 30, 31L << 30, 10L << 30, 10, false)", () => UploadFits_ShouldKeepTheMarginFreeOnTheSystemDisk(7L << 30, 31L << 30, 10L << 30, 10, false)),
            ("UploadFits_ShouldKeepTheMarginFreeOnTheSystemDisk (1L << 30, 31L << 30, 5L << 30, 10, true)", () => UploadFits_ShouldKeepTheMarginFreeOnTheSystemDisk(1L << 30, 31L << 30, 5L << 30, 10, true)),
            ("UploadFits_ShouldKeepTheMarginFreeOnTheSystemDisk (1L << 30, 0L, 4L << 30, 10, false)", () => UploadFits_ShouldKeepTheMarginFreeOnTheSystemDisk(1L << 30, 0L, 4L << 30, 10, false)),
            ("""DriversDownload_WhenTheAddressGivesNoIso_ShouldGiveNothing ("")""", () => DriversDownload_WhenTheAddressGivesNoIso_ShouldGiveNothing("")),
            ("""DriversDownload_WhenTheAddressGivesNoIso_ShouldGiveNothing ("https://example.com/download")""", () => DriversDownload_WhenTheAddressGivesNoIso_ShouldGiveNothing("https://example.com/download")),
            ("""DriversDownload_WhenTheAddressGivesNoIso_ShouldGiveNothing ("ftp://example.com/virtio-win.iso")""", () => DriversDownload_WhenTheAddressGivesNoIso_ShouldGiveNothing("ftp://example.com/virtio-win.iso")),
            ("DriversDownload_WhenTheNodeHasNoIsoStorage_ShouldGiveNothing", DriversDownload_WhenTheNodeHasNoIsoStorage_ShouldGiveNothing),
            ("""KeepableUrl_WhenAddressCarriesCredentials_ShouldNotBeKept ("https://admin:s3cret@mirror.example.com/debian.iso", null)""", () => KeepableUrl_WhenAddressCarriesCredentials_ShouldNotBeKept("https://admin:s3cret@mirror.example.com/debian.iso", null)),
            ("""KeepableUrl_WhenAddressCarriesCredentials_ShouldNotBeKept ("https://token@mirror.example.com/debian.iso", null)""", () => KeepableUrl_WhenAddressCarriesCredentials_ShouldNotBeKept("https://token@mirror.example.com/debian.iso", null)),
            ("""KeepableUrl_WhenAddressCarriesCredentials_ShouldNotBeKept (" https://mirror.example.com/debian.iso ", "https://mirror.example.com/debian.iso")""", () => KeepableUrl_WhenAddressCarriesCredentials_ShouldNotBeKept(" https://mirror.example.com/debian.iso ", "https://mirror.example.com/debian.iso")),
            ("""KeepableUrl_WhenAddressCarriesCredentials_ShouldNotBeKept ("https://mirror.example.com/debian.iso?token=abc", null)""", () => KeepableUrl_WhenAddressCarriesCredentials_ShouldNotBeKept("https://mirror.example.com/debian.iso?token=abc", null)),
            ("""KeepableUrl_WhenAddressCarriesCredentials_ShouldNotBeKept ("not a url", null)""", () => KeepableUrl_WhenAddressCarriesCredentials_ShouldNotBeKept("not a url", null)));

        void IsoUrl_WhenPublicAddress_ShouldAcceptOnlyHttps()
        {
            var fautes = new List<string>();
            foreach (var (url, valid) in IsoUrl_WhenPublicAddress_ShouldAcceptOnlyHttpsCases)
            {
                try { Check(url, valid); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({url}, {valid}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string url, bool valid)
            {
                Assert.That(ProxmoxValidator.IsoUrl(url) is null, Is.EqualTo(valid));
            }
        }

        void ChooseStorage_ShouldPreferTheSettingThenTheStorageHoldingTheMostIsos()
        {
            (string, bool)[] candidates = [("local", false), ("nfs-iso", true), ("nfs-backup", true)];
            IsoFileDto In(string storage) => new() { Storage = storage, VolId = $"{storage}:iso/x.iso" };

            Assert.Multiple(() =>
            {
                Assert.That(IsoRules.ChooseStorage(candidates, [In("local"), In("local"), In("nfs-iso")], ""), Is.EqualTo(("local", IsoStorageSource.Auto)));
                Assert.That(IsoRules.ChooseStorage(candidates, [], null), Is.EqualTo(("nfs-backup", IsoStorageSource.Auto)), "vide : un partagé d'abord");
                Assert.That(IsoRules.ChooseStorage(candidates, [In("local")], " cephfs "), Is.EqualTo(("cephfs", IsoStorageSource.Configured)));
                Assert.That(IsoRules.ChooseStorage([], [], null), Is.EqualTo(((string?)null, IsoStorageSource.Auto)));
            });
        }

        void DriversDownload_WhenTheNodeHasIsoStorages_ShouldTakeTheConfiguredOneOrTheBestFilled()
        {
            (string, bool)[] storages = [("local", false), ("cephfs", true)];
            string[] isos = ["cephfs:iso/debian-13.iso", "cephfs:iso/win.iso", "local:iso/alpine.iso"];

            Assert.Multiple(() =>
            {
                Assert.That(IsoRules.DriversDownload(_Drivers, storages, isos, ""), Is.EqualTo(new DriversDownload("cephfs", "virtio-win.iso", _Drivers)));
                Assert.That(IsoRules.DriversDownload(_Drivers, storages, isos, "local")?.Volume, Is.EqualTo("local:iso/virtio-win.iso"), "paramètre");
                Assert.That(IsoRules.DriversDownload(_Drivers, storages, isos, "nfs-iso")?.Storage, Is.EqualTo("cephfs"), "paramètre absent du nœud : choix d'office");
            });
        }

        void WithUsage_WhenTheStorageIsLocal_ShouldOnlyMarkTheCopyOfTheVmNode()
        {
            IsoFileDto Copy(string node) => new() { Storage = "local", Node = node, VolId = "local:iso/debian.iso", Name = "debian.iso" };
            var vm = new IsoUseDto(101, "web");

            var files = IsoRules.WithUsage([Copy("pve1"), Copy("pve2"), Copy("pve3")], [("local:iso/debian.iso", "pve2", vm)]);

            Assert.Multiple(() =>
            {
                Assert.That(files.Single(f => f.Node == "pve2").UsedBy, Is.EqualTo(new[] { vm }), "copie du nœud de la VM");
                Assert.That(files.Where(f => f.Node != "pve2").All(f => f.UsedBy.Count == 0), Is.True, "copies des autres nœuds libres");
            });
        }

        void IsLastCopy_WhenAnotherNodeKeepsTheSameVolume_ShouldKeepItsOrigin()
        {
            var files = new[]
            {
                new IsoFileDto { VolId = "local:iso/debian.iso", Name = "debian.iso", Node = "pve1" },
                new IsoFileDto { VolId = "local:iso/debian.iso", Name = "debian.iso", Node = "pve2" },
                new IsoFileDto { VolId = "local:iso/win.iso", Name = "win.iso", Node = "pve1" }
            };
            Assert.Multiple(() =>
            {
                Assert.That(IsoRules.IsLastCopy(files, "local:iso/debian.iso"), Is.False, "pve2 garde sa copie : « retélécharger » reste possible");
                Assert.That(IsoRules.IsLastCopy(files, "local:iso/win.iso"), Is.True);
            });
        }

        void WithSources_WhenAnIsoWasDownloadedByUrl_ShouldCarryItsAddressAndChecksumOnly()
        {
            var files = new[] { new IsoFileDto { VolId = IsoRules.VolId("local", "debian-13.iso"), Name = "debian-13.iso" }, new IsoFileDto { VolId = "local:iso/win.iso", Name = "win.iso" } };
            var sources = new Dictionary<string, (string Url, string? Checksum)> { ["local:iso/debian-13.iso"] = ("https://cdimage.debian.org/debian-13.iso", "ab12") };

            var result = IsoRules.WithSources(files, sources);

            Assert.Multiple(() =>
            {
                Assert.That((result[0].SourceUrl, result[0].SourceChecksum), Is.EqualTo(("https://cdimage.debian.org/debian-13.iso", "ab12")));
                Assert.That(result[1].SourceUrl, Is.Null, "envoyée depuis le poste : pas d'adresse");
            });
        }

        void IsSourceStoreFailure_WhenDatabaseDoesNotAnswer_ShouldBeTolerated()
        {
            Assert.Multiple(() =>
            {
                Assert.That(IsoService.IsSourceStoreFailure(new StoreDown()), Is.True, "NpgsqlException est une DbException");
                Assert.That(IsoService.IsSourceStoreFailure(new InvalidOperationException()), Is.True);
                Assert.That(IsoService.IsSourceStoreFailure(new Microsoft.EntityFrameworkCore.DbUpdateException()), Is.True);
                Assert.That(IsoService.IsSourceStoreFailure(new ArgumentException()), Is.False);
            });
        }

        void InsertTarget_WhenNoDriveOrOnlyLoadedOnes_ShouldAddTheFirstFreeScsiDrive()
        {
            var loaded = new[] { Disk("scsi0"), Disk("scsi1"), Cd("ide2", "local", "iso/win.iso"), Cd("ide0", null, "cdrom") };

            Assert.Multiple(() =>
            {
                Assert.That(IsoRules.InsertTarget([Disk("scsi0")], ["scsi0", "unused0"]), Is.EqualTo(("scsi1", true)), "aucun lecteur : SCSI ajouté");
                Assert.That(IsoRules.InsertTarget(loaded, ["scsi0", "scsi1", "ide2", "ide0"]), Is.EqualTo(("scsi2", true)),
                    "jamais par-dessus une ISO, ni dans le lecteur physique");
            });
        }

        void Choices_WhenWindows_ShouldPutTheVirtioDriversFirstThenTheNewest()
        {
            IsoFileDto Iso(string name, long ctime) => new() { Storage = "local", Node = "n1", VolId = $"local:iso/{name}", Name = name, CTime = ctime };
            var isos = new[] { Iso("debian.iso", 30), Iso("virtio-win-0.1.262.iso", 10), Iso("win2022.iso", 20), Iso("debian.iso", 30) };

            Assert.Multiple(() =>
            {
                Assert.That(IsoRules.Choices(isos, true).Select(i => i.Name), Is.EqualTo(new[] { "virtio-win-0.1.262.iso", "debian.iso", "win2022.iso" }));
                Assert.That(IsoRules.Choices(isos, false).Select(i => i.Name), Is.EqualTo(new[] { "debian.iso", "win2022.iso", "virtio-win-0.1.262.iso" }));
            });
        }

        void LoadedIn_WhenTheIsoIsAlreadyInADrive_ShouldGiveThatDrive()
        {
            var disks = new[] { Disk("scsi0"), Cd("ide2", "local", "iso/win.iso"), Cd("sata0", "local", "iso/virtio.iso") };

            Assert.Multiple(() =>
            {
                Assert.That(IsoRules.LoadedIn(disks, "local:iso/virtio.iso"), Is.EqualTo("sata0"));
                Assert.That(IsoRules.LoadedIn(disks, "local:iso/debian.iso"), Is.Null, "autre ISO : un lecteur vide ou ajouté");
            });
        }

        void InsertCandidates_WhenAVmAlreadyHasTheIso_ShouldLeaveItOut()
        {
            GuestSummary Vm(int id, string name, GuestType type = GuestType.Qemu, bool template = false) =>
                new() { DatacenterId = "dc1", DatacenterName = "Paris", VmId = id, Name = name, Type = type, IsTemplate = template };
            var file = new IsoFileDto { VolId = "local:iso/virtio-win.iso", Name = "virtio-win.iso", UsedBy = [new IsoUseDto(101, "web")] };

            var candidates = IsoRules.InsertCandidates([Vm(102, "zeta"), Vm(101, "web"), Vm(103, "alpha"), Vm(200, "dns", GuestType.Lxc), Vm(9001, "tpl", template: true)], file);

            Assert.That(candidates.Select(g => g.VmId), Is.EqualTo(new[] { 103, 102 }), "ni la VM qui l'a déjà, ni un conteneur, ni un modèle ; par nom");
        }

        void CdValueAndEject_ShouldBeProxmoxCdromValues() =>
            Assert.Multiple(() =>
            {
                Assert.That(IsoRules.CdValue("local:iso/virtio-win.iso"), Is.EqualTo("local:iso/virtio-win.iso,media=cdrom"));
                Assert.That(IsoRules.EjectValue, Is.EqualTo("none,media=cdrom"));
            });

        void SafeFileName_ShouldGiveANameProxmoxAccepts(string name, string expected) =>
            Assert.Multiple(() =>
            {
                Assert.That(IsoRules.SafeFileName(name), Is.EqualTo(expected));
                Assert.That(ProxmoxValidator.IsoFileName(IsoRules.SafeFileName(name)), Is.Null);
            });

        void ReplaceTarget_WhenACdIsLoaded_ShouldGiveItsDrive() =>
            Assert.Multiple(() =>
            {
                Assert.That(IsoRules.ReplaceTarget([Disk("scsi0"), Cd("ide0", null, "none"), Cd("ide2", "local", "iso/debian-12.iso")]), Is.EqualTo("ide2"));
                Assert.That(IsoRules.ReplaceTarget([Disk("scsi0"), Cd("ide2", null, "none")]), Is.Null, "lecteur vide : rien à remplacer");
            });

        void WithUsage_WhenTheStorageIsShared_ShouldMarkItForVmsOfEveryNode()
        {
            var file = new IsoFileDto { Storage = "cephfs", Node = "pve1", Shared = true, VolId = "cephfs:iso/win.iso", Name = "win.iso" };

            var used = IsoRules.WithUsage([file], [("cephfs:iso/win.iso", "pve3", new IsoUseDto(200, "zeta")), ("cephfs:iso/win.iso", "pve1",
                new IsoUseDto(100, "alpha")), ("cephfs:iso/win.iso", "pve1", new IsoUseDto(100, "alpha")), ("local:iso/win.iso", "pve1", new IsoUseDto(300, "autre"))]).Single();

            Assert.That(used.UsedBy.Select(v => v.Name), Is.EqualTo(new[] { "alpha", "zeta" }));
        }

        void ForAudit_WhenAddressCarriesCredentials_ShouldMaskThem()
        {
            var shown = IsoRules.ForAudit("https://admin:s3cret@mirror.example.com/debian.iso");

            Assert.That(shown, Does.Not.Contain("s3cret").And.Not.Contain("admin"));
            Assert.That(shown, Does.Contain("mirror.example.com/debian.iso"));
        }

        void InsertTarget_WhenAnEmptyDriveExists_ShouldUseIt()
        {
            var disks = new[] { Disk("scsi0"), Cd("ide2", null, "none") };

            Assert.That(IsoRules.InsertTarget(disks, ["scsi0", "ide2"]), Is.EqualTo(("ide2", false)));
        }

        void InsertTarget_WhenEveryScsiNumberIsTaken_ShouldGiveNothing()
        {
            var keys = Enumerable.Range(0, IsoRules.MaxScsi + 1).Select(i => $"scsi{i}").ToList();

            Assert.That(IsoRules.InsertTarget(keys.Select(Disk), keys), Is.Null);
        }

        void Loaded_ShouldKeepOnlyDrivesHoldingAnIso() =>
            Assert.That(IsoRules.Loaded([Cd("ide2", "local", "iso/a.iso"), Cd("ide0", null, "none"), Cd("sata0", null, "cdrom"), Disk("scsi0")])
                .Select(d => d.Key), Is.EqualTo(new[] { "ide2" }));

        void Loaded_WhenACloudInitDriveIsPresent_ShouldNeverTakeItForAnIso() =>
            Assert.That(IsoRules.Loaded([Cd("ide2", "ceph-vm", "vm-100-cloudinit") with { IsCloudInit = true }, Cd("ide0", "local", "iso/a.iso")])
                .Select(d => d.Key), Is.EqualTo(new[] { "ide0" }));

        void DriversDownload_WhenTheFileIsNotNamedVirtioWin_ShouldPrefixItToBeRecognized() =>
            Assert.That(IsoRules.DriversDownload("https://miroir.exemple/pilotes/stable.iso", [("local", false)], [], null)?.FileName,
                Is.EqualTo("virtio-win-stable.iso"));

        void FileNameFromUrl_ShouldTakeTheLastSegmentWhenItIsAnIso(string url, string expected) =>
            Assert.That(IsoRules.FileNameFromUrl(url), Is.EqualTo(expected));

        void IsoFileName_ShouldAcceptOnlySafeIsoNames(string name, bool valid) =>
            Assert.That(ProxmoxValidator.IsoFileName(name) is null, Is.EqualTo(valid));

        void IsoVolume_ShouldAcceptOnlyAnIsoVolumeWithoutOptions(string volume, bool valid) =>
            Assert.That(ProxmoxValidator.IsoVolume(volume) is null, Is.EqualTo(valid));

        void IsoChecksum_WhenOptionalSha256_ShouldAcceptEmptyOrSixtyFourHexCharacters(string? sum, bool valid) =>
            Assert.That(ProxmoxValidator.IsoChecksum(sum) is null, Is.EqualTo(valid));

        void UploadFits_ShouldKeepTheMarginFreeOnTheSystemDisk(long length, long total, long available, long margin, bool expected) =>
            Assert.That(IsoRules.UploadFits(length, total, available, margin), Is.EqualTo(expected));

        void DriversDownload_WhenTheAddressGivesNoIso_ShouldGiveNothing(string url) =>
            Assert.That(IsoRules.DriversDownload(url, [("local", false)], [], null), Is.Null);

        void DriversDownload_WhenTheNodeHasNoIsoStorage_ShouldGiveNothing() =>
            Assert.That(IsoRules.DriversDownload(_Drivers, [], [], null), Is.Null);

        void KeepableUrl_WhenAddressCarriesCredentials_ShouldNotBeKept(string url, string? expected) =>
            Assert.That(IsoRules.KeepableUrl(url), Is.EqualTo(expected));
    }

    private static readonly (string url, bool valid)[] IsoUrl_WhenPublicAddress_ShouldAcceptOnlyHttpsCases =
    [
        ("https://example.com/a.iso", true),
        ("http://10.0.0.1/a.iso", true),
        ("ftp://example.com/a.iso", false),
        ("file:///etc/passwd", false),
        ("http://example.com/a.iso", false),
        ("http://8.8.8.8/a.iso", false),
        ("http://miroir/a.iso", true),
        ("http://miroir.example.lan/a.iso", true),
        ("http://127.0.0.1/a.iso", false),
        ("https://127.0.0.1:8006/a.iso", false),
        ("https://localhost/a.iso", false),
        ("https://[::1]/a.iso", false),
        ("https://169.254.169.254/latest/a.iso", false),
        ("http://metadata.google.internal/a.iso", false),
    ];

    /// <summary>"iso-rename" argument checked, then the verb run in a shell with a fake pvesm (renames, refuses a taken name or a path).</summary>
    private static void RenameIso_WhenNamesAreSafe_ShouldRenameWithoutOverwritingAndRefuseTheRest()
    {
        Assert.Multiple(() =>
        {
            Assert.That(IsoRules.RenameArgument("nas-iso", "a.iso", "b.iso"), Is.EqualTo("nas-iso:a.iso:b.iso"));
            Assert.That(IsoRules.RenameArgument("nas-iso", "a.iso", "a.iso"), Is.Null, "même nom");
            Assert.That(IsoRules.RenameArgument("nas-iso", "a.iso", "b c/d.iso"), Is.Null, "espace et barre");
            Assert.That(IsoRules.RenameArgument("nas iso", "a.iso", "b.iso"), Is.Null, "stockage invalide");
        });
        Assert.That(NodeSshRules.MinVersion(NodeSshCommand.IsoRename), Is.EqualTo(60));
        Assert.That(NodeSshRules.Modifies(NodeSshCommand.IsoRename), Is.True, "veto d'armement et audit");
        if (!File.Exists("/bin/sh") || File.Exists("/etc/pve/storage.cfg"))
            return;
        var root = Directory.CreateTempSubdirectory("isorename-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "bin"));
            Directory.CreateDirectory(Path.Combine(root, "store/nas-iso/iso"));
            File.WriteAllText(Path.Combine(root, "store/nas-iso/iso/a.iso"), "A");
            File.WriteAllText(Path.Combine(root, "store/nas-iso/iso/taken.iso"), "T");
            var pvesm = Path.Combine(root, "bin/pvesm");
            File.WriteAllText(pvesm, "#!/bin/sh\ncase \"$1\" in\n  status) echo 'Name Type Status'; echo 'nas-iso dir active' ;;\n"
                                     + $"  path) st=${{2%%:*}}; echo \"{root}/store/$st/${{2#*:}}\" ;;\nesac\n");
            if (OperatingSystem.IsLinux())
                File.SetUnixFileMode(pvesm, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var script = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal);
            var start = script.IndexOf("iso-rename) ", StringComparison.Ordinal);
            var body = script[start..script.IndexOf("\n  shell) ", start, StringComparison.Ordinal)];
            var harness = "set -eu\nset -f\nnode=test\nset -- ${SSH_ORIGINAL_COMMAND:-}\ncmd=${1:-}\narg=${2:-}\n"
                          + "refuse() { echo \"commande refusée : ${SSH_ORIGINAL_COMMAND:-}\" >&2; exit 2; }\ncase \"$cmd\" in\n  " + body + "\n  *) refuse ;;\nesac\n";

            (int Exit, string Output) Run(string command)
            {
                var info = new ProcessStartInfo("sh") { RedirectStandardOutput = true, RedirectStandardError = true };
                info.ArgumentList.Add("-c");
                info.ArgumentList.Add(harness);
                info.Environment["SSH_ORIGINAL_COMMAND"] = command;
                info.Environment["PATH"] = root + "/bin:" + Environment.GetEnvironmentVariable("PATH");
                using var process = Process.Start(info)!;
                var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
                process.WaitForExit();
                return (process.ExitCode, output);
            }

            var ok = Run("iso-rename nas-iso:a.iso:b.iso");
            var taken = Run("iso-rename nas-iso:b.iso:taken.iso");
            var missing = Run("iso-rename nas-iso:zzz.iso:c.iso");
            var wrongStorage = Run("iso-rename local:b.iso:c.iso");
            var escape = Run("iso-rename nas-iso:b.iso:../c.iso");
            Assert.Multiple(() =>
            {
                Assert.That(ok.Exit, Is.Zero, ok.Output);
                Assert.That(ok.Output, Does.Contain("renamed=nas-iso:iso/b.iso"));
                Assert.That(File.Exists(Path.Combine(root, "store/nas-iso/iso/b.iso")) && !File.Exists(Path.Combine(root, "store/nas-iso/iso/a.iso")), Is.True);
                Assert.That(taken.Exit, Is.EqualTo(3), taken.Output);
                Assert.That(ReadSource(Path.Combine(root, "store/nas-iso/iso/taken.iso")), Is.EqualTo("T"), "jamais écrasé");
                Assert.That(missing.Exit, Is.EqualTo(3), missing.Output);
                Assert.That(wrongStorage.Exit, Is.EqualTo(3), wrongStorage.Output);
                Assert.That(escape.Exit, Is.EqualTo(2), escape.Output);
            });
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private const string _Drivers = "https://fedorapeople.org/groups/virt/virtio-win/direct-downloads/stable-virtio/virtio-win.iso";

    private sealed class StoreDown : System.Data.Common.DbException;
}
