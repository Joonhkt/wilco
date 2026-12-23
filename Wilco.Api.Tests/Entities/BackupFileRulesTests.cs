using System.Text;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Files of a PBS backup: Proxmox paths, displayed names, original folder in the VM, reasons to
///     grey out "Restore into the VM", content sent to the guest agent, download name, search.
/// </summary>
[TestFixture]
public sealed class BackupFileRulesTests
{
    /// <summary>Disk without a partition table ("raw"): the folders start after it.</summary>
    [Test]
    public void InFileSystem_WhenTheDiskHasNoPartitionTable_ShouldSkipTheRawBucket() =>
        Assert.That(BackupFileRules.InFileSystem("/drive-scsi1.img.fidx/raw/etc/nginx"), Is.EqualTo(new[] { "etc", "nginx" }));

    private static BackupFileEntry File(string path, long size) => new() { Path = path, Name = BackupFileRules.Name(path), Kind = BackupFileKind.File, Size = size };

    private static BackupFileEntry Folder(string path) => new() { Path = path, Name = BackupFileRules.Name(path), Kind = BackupFileKind.Directory };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("TargetDirectory_WhenTheFolderIsInAPartition_ShouldGiveItsPlaceInTheVm", TargetDirectory_WhenTheFolderIsInAPartition_ShouldGiveItsPlaceInTheVm),
            ("RestoreRefusal_WhenSomethingIsMissing_ShouldSayWhyInTheOrderToFixIt", RestoreRefusal_WhenSomethingIsMissing_ShouldSayWhyInTheOrderToFixIt),
            ("Label_WhenTheSegmentIsADiskOrAPartition_ShouldNameItForPeople", Label_WhenTheSegmentIsADiskOrAPartition_ShouldNameItForPeople),
            ("AgentPayload_WhenTheFileIsTextOrBinary_ShouldSendTextAsIsAndBinaryInBase64WithinTheLimit", AgentPayload_WhenTheFileIsTextOrBinary_ShouldSendTextAsIsAndBinaryInBase64WithinTheLimit),
            ("AgentPayload_WhenAccentedTextOverLimitInBytes_ShouldBeNull", () => Assert.Multiple(() =>
            {
                var accented = Encoding.UTF8.GetBytes(new string('é', BackupFileRules.AgentWriteLimit / 2 + 1));
                Assert.That(accented.Length, Is.GreaterThan(BackupFileRules.AgentWriteLimit));
                Assert.That(BackupFileRules.AgentPayload(accented), Is.Null, "plus de 60 Ko d'octets, même si le texte compte moins de caractères");
                Assert.That(BackupFileRules.AgentPayload(Encoding.UTF8.GetBytes(new string('é', BackupFileRules.AgentWriteLimit / 2))), Is.Not.Null);
            })),
            ("Normalize_WhenThePathIsGiven_ShouldCleanItOrRefuseIt", Normalize_WhenThePathIsGiven_ShouldCleanItOrRefuseIt),
            ("Kind_WhenProxmoxGivesAType_ShouldTellDiskPartitionFolderOrFile", Kind_WhenProxmoxGivesAType_ShouldTellDiskPartitionFolderOrFile),
            ("TargetDirectoryError_WhenTheFolderIsTyped_ShouldOnlyAcceptAFullCleanPath", TargetDirectoryError_WhenTheFolderIsTyped_ShouldOnlyAcceptAFullCleanPath),
            ("Matches_WhenSearching_ShouldIgnoreCaseAndAccents", Matches_WhenSearching_ShouldIgnoreCaseAndAccents),
            ("DownloadName_WhenTheSelectionChanges_ShouldNameTheFileOrTheZip", DownloadName_WhenTheSelectionChanges_ShouldNameTheFileOrTheZip),
            ("ParseVolume_WhenTheVolumeIsAPbsBackup_ShouldGiveItsStorageTypeAndVm", ParseVolume_WhenTheVolumeIsAPbsBackup_ShouldGiveItsStorageTypeAndVm),
            ("ProxmoxErrors_WhenAPartitionIsEncryptedOrAFileIsMissing_ShouldBeRecognized", ProxmoxErrors_WhenAPartitionIsEncryptedOrAFileIsMissing_ShouldBeRecognized),
            ("SameContent_WhenTheAgentReadsTheFileBack_ShouldCompareTextAndBinary", SameContent_WhenTheAgentReadsTheFileBack_ShouldCompareTextAndBinary),
            ("TargetFile_WhenTheFolderIsWindowsOrLinux_ShouldUseItsSeparator", TargetFile_WhenTheFolderIsWindowsOrLinux_ShouldUseItsSeparator),
            ("EncodeAndDecode_WhenAPathHasAccents_ShouldRoundTripThroughBase64", EncodeAndDecode_WhenAPathHasAccents_ShouldRoundTripThroughBase64),
            ("""IsBrowsable_WhenTheBackupHasThisFormat_ShouldOnlyAcceptPbs ("pbs-vm", true)""", () => IsBrowsable_WhenTheBackupHasThisFormat_ShouldOnlyAcceptPbs("pbs-vm", true)),
            ("""IsBrowsable_WhenTheBackupHasThisFormat_ShouldOnlyAcceptPbs ("pbs-ct", true)""", () => IsBrowsable_WhenTheBackupHasThisFormat_ShouldOnlyAcceptPbs("pbs-ct", true)),
            ("""IsBrowsable_WhenTheBackupHasThisFormat_ShouldOnlyAcceptPbs ("vma.zst", false)""", () => IsBrowsable_WhenTheBackupHasThisFormat_ShouldOnlyAcceptPbs("vma.zst", false)),
            ("""IsBrowsable_WhenTheBackupHasThisFormat_ShouldOnlyAcceptPbs ("tar.zst", false)""", () => IsBrowsable_WhenTheBackupHasThisFormat_ShouldOnlyAcceptPbs("tar.zst", false)));

        void TargetDirectory_WhenTheFolderIsInAPartition_ShouldGiveItsPlaceInTheVm()
        {
            Assert.Multiple(() =>
            {
                Assert.That(BackupFileRules.TargetDirectory(true, "/drive-scsi0.img.fidx/part/2/inetpub/wwwroot"), Is.EqualTo(@"C:\inetpub\wwwroot\"));
                Assert.That(BackupFileRules.TargetDirectory(false, "/drive-scsi0.img.fidx/part/1/etc/nginx"), Is.EqualTo("/etc/nginx"));
                Assert.That(BackupFileRules.TargetDirectory(false, "/drive-scsi0.img.fidx/lvm/vg0/root/etc"), Is.EqualTo("/etc"));
                Assert.That(BackupFileRules.TargetDirectory(false, "/root.pxar.didx/etc"), Is.EqualTo("/etc"));
                Assert.That(BackupFileRules.TargetDirectory(false, "/drive-scsi0.img.fidx/part/2"), Is.EqualTo("/"));
                Assert.That(BackupFileRules.InFileSystem("/drive-scsi0.img.fidx"), Is.Empty);
                Assert.That(BackupFileRules.FileSystemRoot("/drive-scsi0.img.fidx/part/2/inetpub/wwwroot"), Is.EqualTo("/drive-scsi0.img.fidx/part/2"));
                Assert.That(BackupFileRules.FileSystemRoot("/root.pxar.didx/etc"), Is.EqualTo("/root.pxar.didx"));
                Assert.That(BackupFileRules.IsWindows("win11"), Is.True);
                Assert.That(BackupFileRules.IsWindows("l26"), Is.False);
                Assert.That(BackupFileRules.LooksLikeWindows(["inetpub", "Program Files", "Users", "Windows"]), Is.True);
                Assert.That(BackupFileRules.LooksLikeWindows(["etc", "home", "var"]), Is.False);
            });
        }

        void RestoreRefusal_WhenSomethingIsMissing_ShouldSayWhyInTheOrderToFixIt()
        {
            var small = File("/d/part/2/web.config", 4_300);
            var big = File("/d/part/2/index.html", 131_400);
            Assert.Multiple(() =>
            {
                Assert.That(BackupFileRules.RestoreRefusal([small], false, true, true), Is.Null);
                Assert.That(BackupFileRules.RestoreRefusal([small], true, true, true), Does.Contain("Conteneur"));
                Assert.That(BackupFileRules.RestoreRefusal([small, small], false, true, true), Does.Contain("Un seul fichier"));
                Assert.That(BackupFileRules.RestoreRefusal([Folder("/d/part/2/images")], false, true, true), Does.Contain(".zip"));
                Assert.That(BackupFileRules.RestoreRefusal([big], false, true, true), Does.Contain("Plus de 60 Ko"));
                Assert.That(BackupFileRules.RestoreRefusal([small], false, false, true), Does.Contain("arrêtée"));
                Assert.That(BackupFileRules.RestoreRefusal([small], false, true, false), Does.Contain("Agent invité absent"));
                Assert.That(BackupFileRules.RestoreRefusal([File("/a", BackupFileRules.AgentWriteLimit)], false, true, true), Is.Null, "60 Kio pile");
            });
        }

        void Label_WhenTheSegmentIsADiskOrAPartition_ShouldNameItForPeople()
        {
            Assert.Multiple(() =>
            {
                Assert.That(BackupFileRules.Label("/drive-scsi0.img.fidx"), Is.EqualTo("Disque scsi0"));
                Assert.That(BackupFileRules.ShortLabel("/drive-scsi0.img.fidx"), Is.EqualTo("scsi0"));
                Assert.That(BackupFileRules.Label("/root.pxar.didx"), Is.EqualTo("root"));
                Assert.That(BackupFileRules.Label("/drive-scsi0.img.fidx/part"), Is.EqualTo("Partitions"));
                Assert.That(BackupFileRules.Label("/drive-scsi0.img.fidx/part/2"), Is.EqualTo("Partition 2"));
                Assert.That(BackupFileRules.Label("/drive-scsi0.img.fidx/part/2/inetpub"), Is.EqualTo("inetpub"));
                Assert.That(BackupFileRules.IsInternal("/index.json.blob"), Is.True);
                Assert.That(BackupFileRules.IsInternal("/drive-scsi0.img.fidx/part/2/a.blob"), Is.False, "seulement à la racine");
            });
        }

        void AgentPayload_WhenTheFileIsTextOrBinary_ShouldSendTextAsIsAndBinaryInBase64WithinTheLimit()
        {
            var text = Encoding.UTF8.GetBytes("<configuration>é</configuration>");
            var binary = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0, 1, 2 };
            var bigBinary = new byte[46_100];
            var bigText = Encoding.UTF8.GetBytes(new string('a', BackupFileRules.AgentWriteLimit + 1));
            Assert.Multiple(() =>
            {
                Assert.That(BackupFileRules.AgentPayload(text), Is.EqualTo(("<configuration>é</configuration>", true)));
                Assert.That(BackupFileRules.AgentPayload(binary), Is.EqualTo((Convert.ToBase64String(binary), false)));
                Assert.That(BackupFileRules.AgentPayload(bigBinary), Is.Null, "binaire : 45 Kio au plus une fois en base64");
                Assert.That(BackupFileRules.AgentPayload(bigText), Is.Null);
            });
        }

        void Normalize_WhenThePathIsGiven_ShouldCleanItOrRefuseIt()
        {
            var fautes = new List<string>();
            foreach (var (path, expected) in Normalize_WhenThePathIsGiven_ShouldCleanItOrRefuseItCases)
            {
                try { Check(path, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({path}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string path, string? expected)
            {
                Assert.That(BackupFileRules.Normalize(path), Is.EqualTo(expected));
            }
        }

        void Kind_WhenProxmoxGivesAType_ShouldTellDiskPartitionFolderOrFile()
        {
            var fautes = new List<string>();
            foreach (var (type, path, expected) in Kind_WhenProxmoxGivesAType_ShouldTellDiskPartitionFolderOrFileCases)
            {
                try { Check(type, path, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({type}, {path}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string type, string path, BackupFileKind expected)
            {
                Assert.That(BackupFileRules.Kind(type, path), Is.EqualTo(expected));
            }
        }

        void TargetDirectoryError_WhenTheFolderIsTyped_ShouldOnlyAcceptAFullCleanPath()
        {
            var fautes = new List<string>();
            foreach (var (directory, valid) in TargetDirectoryError_WhenTheFolderIsTyped_ShouldOnlyAcceptAFullCleanPathCases)
            {
                try { Check(directory, valid); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({directory}, {valid}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string directory, bool valid)
            {
                Assert.That(BackupFileRules.TargetDirectoryError(directory), valid ? Is.Null : Is.Not.Null);
            }
        }

        void Matches_WhenSearching_ShouldIgnoreCaseAndAccents()
        {
            Assert.Multiple(() =>
            {
                Assert.That(BackupFileRules.Matches("Web.Config", "web.config"), Is.True);
                Assert.That(BackupFileRules.Matches("réunion.txt", "reunion"), Is.True);
                Assert.That(BackupFileRules.Matches("index.html", "config"), Is.False);
                Assert.That(BackupFileRules.Matches("index.html", " "), Is.False);
                Assert.That(BackupFileRules.RelativeFolder("/d/part/2/inetpub/wwwroot", "/d/part/2/inetpub/wwwroot/api/web.config", true), Is.EqualTo(@"api\"));
                Assert.That(BackupFileRules.RelativeFolder("/d/part/2/etc", "/d/part/2/etc/nginx/sites/default", false), Is.EqualTo("nginx/sites/"));
                Assert.That(BackupFileRules.RelativeFolder("/d/part/2/etc", "/d/part/2/etc/hosts", false), Is.Empty);
            });
        }

        void DownloadName_WhenTheSelectionChanges_ShouldNameTheFileOrTheZip()
        {
            Assert.Multiple(() =>
            {
                Assert.That(BackupFileRules.DownloadName([File("/d/part/2/inetpub/wwwroot/web.config", 1)], "/d/part/2/inetpub/wwwroot"), Is.EqualTo("web.config"));
                Assert.That(BackupFileRules.DownloadName([Folder("/d/part/2/inetpub/wwwroot/images")], "/d/part/2/inetpub/wwwroot"), Is.EqualTo("images.zip"));
                Assert.That(BackupFileRules.DownloadName([File("/d/part/2/inetpub/wwwroot/a", 1), File("/d/part/2/inetpub/wwwroot/b", 1)],
                    "/d/part/2/inetpub/wwwroot"), Is.EqualTo("wwwroot.zip"));
                Assert.That(BackupFileRules.DownloadName([Folder("/drive-scsi0.img.fidx"), Folder("/drive-scsi1.img.fidx")], "/"), Is.EqualTo("sauvegarde.zip"));
                Assert.That(BackupFileRules.SafeFileName("a\"b\\c\r"), Is.EqualTo("a_b_c_"));
            });
        }

        void ParseVolume_WhenTheVolumeIsAPbsBackup_ShouldGiveItsStorageTypeAndVm()
        {
            Assert.Multiple(() =>
            {
                Assert.That(BackupFileRules.ParseVolume("pbs:backup/vm/101/2026-10-23T04:22:13Z"), Is.EqualTo(("pbs", false, 101)));
                Assert.That(BackupFileRules.ParseVolume("pbs-2:backup/ct/200/2026-10-23T04:22:13Z"), Is.EqualTo(("pbs-2", true, 200)));
                Assert.That(BackupFileRules.ParseVolume("nfs:backup/vzdump-qemu-101-2026_10_23-04_22_13.vma.zst"), Is.Null, "vzdump hors PBS");
                Assert.That(BackupFileRules.ParseVolume("pbs:backup/vm/101/../102/2026-10-23T04:22:13Z"), Is.Null);
                Assert.That(BackupFileRules.ParseVolume(null), Is.Null);
            });
        }

        void ProxmoxErrors_WhenAPartitionIsEncryptedOrAFileIsMissing_ShouldBeRecognized()
        {
            Assert.Multiple(() =>
            {
                Assert.That(BackupFileRules.IsUnmountable("mounting 'drive-scsi1.img.fidx/part/1' failed: all mounts failed or no supported file system"), Is.True);
                Assert.That(BackupFileRules.IsUnmountable("Permission check failed (/vms/101, VM.Backup)"), Is.False);
                Assert.That(BackupFileRules.IsMissingFile("Agent error: Failed to open file '/etc/x': No such file or directory"), Is.True);
                Assert.That(BackupFileRules.IsMissingFile("Agent error: The system cannot find the file specified."), Is.True);
                Assert.That(BackupFileRules.IsMissingFile("QEMU guest agent is not running"), Is.False);
            });
        }

        void SameContent_WhenTheAgentReadsTheFileBack_ShouldCompareTextAndBinary()
        {
            var binary = new byte[] { 0xFF, 0, 0x41 };
            Assert.Multiple(() =>
            {
                Assert.That(BackupFileRules.SameContent(Encoding.UTF8.GetBytes("été"), "été"), Is.True);
                Assert.That(BackupFileRules.SameContent(Encoding.UTF8.GetBytes("été"), "ete"), Is.False);
                Assert.That(BackupFileRules.SameContent(binary, Encoding.Latin1.GetString(binary)), Is.True);
                Assert.That(BackupFileRules.SameContent(binary, null), Is.False);
            });
        }

        void TargetFile_WhenTheFolderIsWindowsOrLinux_ShouldUseItsSeparator()
        {
            Assert.Multiple(() =>
            {
                Assert.That(BackupFileRules.TargetFile(@"C:\inetpub\wwwroot\", "web.config"), Is.EqualTo(@"C:\inetpub\wwwroot\web.config"));
                Assert.That(BackupFileRules.TargetFile(@"D:\data", "a.txt"), Is.EqualTo(@"D:\data\a.txt"));
                Assert.That(BackupFileRules.TargetFile("/etc/nginx/", "nginx.conf"), Is.EqualTo("/etc/nginx/nginx.conf"));
                Assert.That(BackupFileRules.TargetFile("/", "hosts"), Is.EqualTo("/hosts"));
            });
        }

        void EncodeAndDecode_WhenAPathHasAccents_ShouldRoundTripThroughBase64()
        {
            var path = "/drive-scsi0.img.fidx/part/2/Users/Administrateur/Documents/réunion.txt";
            Assert.Multiple(() =>
            {
                Assert.That(BackupFileRules.Decode(BackupFileRules.Encode(path)), Is.EqualTo(path));
                Assert.That(BackupFileRules.Encode("/"), Is.EqualTo("Lw=="));
                Assert.That(BackupFileRules.Decode("pas du base64 !"), Is.Null);
            });
        }

        void IsBrowsable_WhenTheBackupHasThisFormat_ShouldOnlyAcceptPbs(string format, bool expected) =>
            Assert.That(BackupFileRules.IsBrowsable(new BackupDto { VolId = "x", Storage = "pbs", Format = format }), Is.EqualTo(expected));
    }

    private static readonly (string path, string? expected)[] Normalize_WhenThePathIsGiven_ShouldCleanItOrRefuseItCases =
    [
        ("/", "/"),
        ("", "/"),
        ("/drive-scsi0.img.fidx//part/2/", "/drive-scsi0.img.fidx/part/2"),
        ("drive-scsi0.img.fidx/part", "/drive-scsi0.img.fidx/part"),
        ("/a/../b", null),
        ("/a/./b", null),
        ("/a\\b", null),
        ("/a\nb", null),
    ];

    private static readonly (string type, string path, BackupFileKind expected)[] Kind_WhenProxmoxGivesAType_ShouldTellDiskPartitionFolderOrFileCases =
    [
        ("v", "/drive-scsi0.img.fidx", BackupFileKind.Disk),
        ("v", "/drive-scsi0.img.fidx/part", BackupFileKind.Directory),
        ("v", "/drive-scsi0.img.fidx/part/2", BackupFileKind.Partition),
        ("v", "/drive-scsi0.img.fidx/lvm/vg0", BackupFileKind.Directory),
        ("v", "/drive-scsi0.img.fidx/lvm/vg0/root", BackupFileKind.Partition),
        ("d", "/drive-scsi0.img.fidx/part/2", BackupFileKind.Partition),
        ("d", "/drive-scsi0.img.fidx/lvm/vg0/root", BackupFileKind.Partition),
        ("d", "/root.pxar.didx/part/2", BackupFileKind.Directory),
        ("d", "/drive-scsi0.img.fidx/part/2/inetpub", BackupFileKind.Directory),
        ("f", "/drive-scsi0.img.fidx/part/2/web.config", BackupFileKind.File),
        ("h", "/root.pxar.didx/etc/hosts", BackupFileKind.File),
        ("l", "/root.pxar.didx/etc/localtime", BackupFileKind.Link),
        ("c", "/root.pxar.didx/dev/null", BackupFileKind.Other),
    ];

    private static readonly (string directory, bool valid)[] TargetDirectoryError_WhenTheFolderIsTyped_ShouldOnlyAcceptAFullCleanPathCases =
    [
        (@"C:\inetpub\wwwroot\", true),
        ("/etc/nginx", true),
        ("/", true),
        ("", false),
        ("etc/nginx", false),
        (@"C:\inetpub\..\Windows", false),
        ("/etc/../root", false),
        (@"C:\a*b", false),
        (@"/etc\nginx", false),
    ];
}
