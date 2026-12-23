using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Disk encryption: "disk-sed-scan", TCG discovery read, displayed encryption, choice and Health.</summary>
[TestFixture]
public sealed class DiskSedRulesTests
{
    private static readonly DatacenterRecord _Dc = new() { Id = "dc", Name = "Paris", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" };

    /// <summary>
    ///     Level 0 discovery of a disk: 48-byte header, TPer, Locking (given flags), then the standard (0x0203 Opal 2.0, 0x0100
    ///     Enterprise, 0x0303 Pyrite 2.0…), in hexadecimal like "od -An -v -tx1 | tr -cd '0-9a-f' ".
    /// </summary>
    private static string Level0Hex(int ssc, byte lockingFlags)
    {
        var body = new List<byte>();
        body.AddRange([0x00, 0x01, 0x10, 0x0C, 0x11, .. new byte[11]]);
        body.AddRange([0x00, 0x02, 0x10, 0x0C, lockingFlags, .. new byte[11]]);
        body.AddRange([(byte)(ssc >> 8), (byte)ssc, 0x10, 0x10, 0x10, 0x01, 0x00, 0x01, .. new byte[12]]);
        var data = new byte[48 + body.Count];
        var length = data.Length - 4;
        (data[2], data[3]) = ((byte)(length >> 8), (byte)length);
        body.CopyTo(data, 48);
        // 2048-byte response: the rest is zero (code 0 descriptors ignored beyond the announced length).
        return Convert.ToHexString([.. data, .. new byte[2048 - data.Length]]).ToLowerInvariant();
    }

    private static string Case()
    {
        var lines = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        return string.Join('\n', lines.SkipWhile(l => !l.TrimStart().StartsWith("disk-sed-scan)", StringComparison.Ordinal))
            .TakeWhile((l, i) => i == 0 || !l.TrimStart().StartsWith("shell)", StringComparison.Ordinal) && !l.TrimStart().StartsWith("# corosync-link-edit,", StringComparison.Ordinal))).TrimStart();
    }

    private static DiskSedDto Sed(string dev, DiskSedSupport support, DiskSedLocking locking, string? standard = null) =>
        new() { DevPath = dev, Support = support, Locking = locking, Standard = standard };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Script_ShouldBeAsciiReadOnlyAndNeverSendASecurityCommand", Script_ShouldBeAsciiReadOnlyAndNeverSendASecurityCommand),
            ("Command_ShouldArriveInVersion69WithoutArmingNorAudit", Command_ShouldArriveInVersion69WithoutArmingNorAudit),
            ("Parse_WhenNvmeOpal_ShouldReadOpal2AndTheLocking", Parse_WhenNvmeOpal_ShouldReadOpal2AndTheLocking),
            ("Parse_WhenNvmeWithoutSecurityCommands_ShouldSayNone", Parse_WhenNvmeWithoutSecurityCommands_ShouldSayNone),
            ("Parse_WhenEnterpriseOrPyriteOrOpalWithoutMediaEncryption_ShouldTellThemApart", Parse_WhenEnterpriseOrPyriteOrOpalWithoutMediaEncryption_ShouldTellThemApart),
            ("Parse_WhenSataWithSedutil_ShouldReadTheQuery", Parse_WhenSataWithSedutil_ShouldReadTheQuery),
            ("Parse_WhenSataWithoutSedutil_ShouldSayTcgOrAtaSecurityOnly", Parse_WhenSataWithoutSedutil_ShouldSayTcgOrAtaSecurityOnly),
            ("Parse_WhenSasUsbOrNothingRead_ShouldBeUnknownWithTheReason", Parse_WhenSasUsbOrNothingRead_ShouldBeUnknownWithTheReason),
            ("Parse_WhenTheLockedBitIsSet_ShouldReadItFromTheLevel0AndFromSedutil", Parse_WhenTheLockedBitIsSet_ShouldReadItFromTheLevel0AndFromSedutil),
            ("Level0_WhenTooShortOrNotHex_ShouldBeNull", Level0_WhenTooShortOrNotHex_ShouldBeNull),
            ("Kind_ShouldPutAnEnabledSedFirstThenDmCryptThenPossible", Kind_ShouldPutAnEnabledSedFirstThenDmCryptThenPossible),
            ("Hardware_ShouldNeedEveryDiskEnabledAndNeverWithCeph", Hardware_ShouldNeedEveryDiskEnabledAndNeverWithCeph),
            ("Hardware_WhenGlobalRangeNotConfirmed_ShouldRefuseAndNeverBeChosenByDefault", Hardware_WhenGlobalRangeNotConfirmed_ShouldRefuseAndNeverBeChosenByDefault),
            ("SedCache_WhenOsdCreationAsksFresh_ShouldReadTheNodeAgain", SedCache_WhenOsdCreationAsksFresh_ShouldReadTheNodeAgain),
            ("OsdEncrypted_ShouldReadProxmoxDiskList", OsdEncrypted_ShouldReadProxmoxDiskList),
            ("HealthFinding_ShouldListUnencryptedOsdsWithTheirSedChance", HealthFinding_ShouldListUnencryptedOsdsWithTheirSedChance),
            ("FakePve_ShouldAnswerTheScanAsTheScriptDoes", FakePve_ShouldAnswerTheScanAsTheScriptDoes));

        void Script_ShouldBeAsciiReadOnlyAndNeverSendASecurityCommand()
        {
            var text = Case();
            var script = NodeSshRules.NodeScript();
            Assert.Multiple(() =>
            {
                Assert.That(text, Does.StartWith("disk-sed-scan) no_arg"), "aucun argument");
                Assert.That(text.AsSpan().IndexOfAnyExceptInRange((char)0, (char)127), Is.EqualTo(-1), "ASCII pur");
                Assert.That(text, Does.Contain("nvme security-recv \"$sd_path\" --secp=1 --spsp=1"), "découverte niveau 0 : protocole 1, ComID 1");
                Assert.That(text, Does.Not.Contain("security-send").And.Not.Contain("--revert").And.Not.Contain("--initialSetup")
                    .And.Not.Contain("--setLockingRange").And.Not.Contain("hdparm --security"), "rien qui change l'état d'un disque");
                Assert.That(text, Does.Not.Contain("apt").And.Not.Contain("install"), "rien n'est installé");
                Assert.That(text, Does.Contain("sedutil-cli --query"), "sedutil-cli seulement s'il est là, en lecture");
                Assert.That(script, Does.Not.Contain("@SEDCOMMANDS@"));
                Assert.That(script.IndexOf("disk-sed-scan)", StringComparison.Ordinal), Is.LessThan(script.IndexOf("*) echo \"commande refus", StringComparison.Ordinal)));
            });
        }

        void Command_ShouldArriveInVersion69WithoutArmingNorAudit()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(69));
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.DiskSedScan), Is.EqualTo(NodeSshRules.SedScanSince).And.EqualTo(69));
                Assert.That(NodeSshRules.Wire(NodeSshCommand.DiskSedScan), Is.EqualTo("disk-sed-scan"));
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.DiskSedScan), Is.False, "lecture : ni armement ni audit");
                Assert.That(NodeSshCatalog.Text(NodeSshCommand.DiskSedScan), Is.Not.Null);
            });
        }

        void Parse_WhenTheLockedBitIsSet_ShouldReadItFromTheLevel0AndFromSedutil()
        {
            var disks = DiskSedRules.Parse($"""
                disk=/dev/nvme0n1 tran=nvme
                oacs=0x17
                l0={Level0Hex(0x0203, 0x0F)}
                disk=/dev/nvme1n1 tran=nvme
                oacs=0x17
                l0={Level0Hex(0x0203, 0x0B)}
                disk=/dev/sda tran=sata
                sedutil-begin
                Locking function (0x0002)
                    Locked = Y, LockingEnabled = Y, LockingSupported = Y, MBRDone = N, MBREnabled = N, MediaEncrypt = Y
                Opal SSC V2.00 function (0x0203)
                sedutil-end
                sed-scan-end
                """);
            Assert.Multiple(() =>
            {
                Assert.That(disks[0].Locked, Is.True, "bit 2 du descripteur Locking");
                Assert.That(disks[1].Locked, Is.False);
                Assert.That(disks[2].Locked, Is.True, "« Locked = Y » de sedutil-cli");
            });
        }

        void Parse_WhenNvmeOpal_ShouldReadOpal2AndTheLocking()
        {
            var disks = DiskSedRules.Parse($"""
                disk=/dev/nvme0n1 tran=nvme
                oacs=0x17
                l0={Level0Hex(0x0203, 0x09)}
                smart-begin
                Optional Admin Commands (0x0017):   Security Format Frmw_DL Self_Test
                smart-end
                disk=/dev/nvme1n1 tran=nvme
                oacs=0x5f
                l0={Level0Hex(0x0203, 0x0B)}
                sed-scan-end
                """);
            Assert.Multiple(() =>
            {
                Assert.That(disks.Select(d => d.DevPath), Is.EqualTo(new[] { "/dev/nvme0n1", "/dev/nvme1n1" }));
                Assert.That((disks[0].Support, disks[0].Locking, disks[0].Standard), Is.EqualTo((DiskSedSupport.Opal, DiskSedLocking.Disabled, "Opal 2.0")));
                Assert.That((disks[1].Support, disks[1].Locking), Is.EqualTo((DiskSedSupport.Opal, DiskSedLocking.Enabled)));
                Assert.That(DiskSedRules.Kind(disks[0], null), Is.EqualTo(DiskEncryptionKind.SedPossible));
                Assert.That(DiskSedRules.Kind(disks[1], null), Is.EqualTo(DiskEncryptionKind.SedEnabled));
            });
        }

        void Parse_WhenNvmeWithoutSecurityCommands_ShouldSayNone()
        {
            var disk = DiskSedRules.Parse("disk=/dev/nvme0n1 tran=nvme\noacs=0x16\nl0=\nsmart-begin\nOptional Admin Commands (0x0016):   Format Frmw_DL Self_Test\nsmart-end\n").Single();
            var noNvmeCli = DiskSedRules.Parse("disk=/dev/nvme0n1 tran=nvme\nnvme-absent\nsmart-begin\nOptional Admin Commands (0x0017):   Security Format Frmw_DL\nsmart-end\n").Single();
            Assert.Multiple(() =>
            {
                Assert.That((disk.Support, DiskSedRules.Kind(disk, false)), Is.EqualTo((DiskSedSupport.None, DiskEncryptionKind.None)));
                Assert.That((noNvmeCli.Support, noNvmeCli.Reason), Is.EqualTo((DiskSedSupport.Tcg, DiskSedReason.TypeUnread)), "sans nvme-cli : smartctl dit seulement « Security »");
            });
        }

        void Parse_WhenEnterpriseOrPyriteOrOpalWithoutMediaEncryption_ShouldTellThemApart()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DiskSedRules.Level0(Level0Hex(0x0100, 0x0B))!.Support, Is.EqualTo(DiskSedSupport.Enterprise));
                Assert.That(DiskSedRules.Level0(Level0Hex(0x0303, 0x01))!.Support, Is.EqualTo(DiskSedSupport.Pyrite), "Pyrite : verrou sans chiffrement");
                Assert.That(DiskSedRules.Level0(Level0Hex(0x0203, 0x01))!.Support, Is.EqualTo(DiskSedSupport.Pyrite), "Opal sans MediaEncryption : pas un SED");
                Assert.That(DiskSedRules.Level0(Level0Hex(0x0200, 0x09))!.Standard, Is.EqualTo("Opal 1.0"));
                Assert.That(DiskSedRules.Kind(Sed("/dev/x", DiskSedSupport.Pyrite, DiskSedLocking.Enabled), null), Is.EqualTo(DiskEncryptionKind.None));
            });
        }

        void Parse_WhenSataWithSedutil_ShouldReadTheQuery()
        {
            var disks = DiskSedRules.Parse("""
                disk=/dev/sda tran=sata
                sedutil-begin
                /dev/sda ATA Samsung SSD 860 EVO 500GB                RVT04B6Q S3Z1NB0K123456A
                TPer function (0x0001)
                    ACKNAK = N, ASYNC = N. BufferManagement = N, comIDManagement  = N, Streaming = Y, SYNC = Y
                Locking function (0x0002)
                    Locked = N, LockingEnabled = Y, LockingSupported = Y, MBRDone = N, MBREnabled = N, MediaEncrypt = Y
                Geometry function (0x0003)
                    Align = Y, Alignment Granularity = 8 (4096), Logical Block size = 512, Lowest Aligned LBA = 0
                Opal SSC V2.00 function (0x0203)
                    Base comID = 0x1001, Initial PIN = 0x0, Reverted PIN = 0x0, comIDs = 1
                    Locking Admins = 4, Locking Users = 9
                sedutil-end
                smart-begin
                ATA Security is:  Disabled, NOT FROZEN [SEC1]
                smart-end
                disk=/dev/sdb tran=sata
                sedutil-begin
                Invalid or unsupported disk /dev/sdb
                sedutil-end
                smart-begin
                ATA Security is:  Unavailable
                smart-end
                sed-scan-end
                """);
            Assert.Multiple(() =>
            {
                Assert.That((disks[0].Support, disks[0].Locking, disks[0].Standard), Is.EqualTo((DiskSedSupport.Opal, DiskSedLocking.Enabled, "Opal 2.0")));
                Assert.That(disks[1].Support, Is.EqualTo(DiskSedSupport.None));
            });
        }

        void Parse_WhenSataWithoutSedutil_ShouldSayTcgOrAtaSecurityOnly()
        {
            var disks = DiskSedRules.Parse("""
                disk=/dev/sda tran=sata
                smart-begin
                ATA Security is:  Disabled, NOT FROZEN [SEC1]
                smart-end
                identify-begin
                  48      0      1      Trusted Computing feature set supported
                identify-end
                disk=/dev/sdb tran=sata
                smart-begin
                ATA Security is:  Disabled, NOT FROZEN [SEC1]
                smart-end
                identify-begin
                  48      0      0      Trusted Computing feature set supported
                identify-end
                sed-scan-end
                """);
            Assert.Multiple(() =>
            {
                Assert.That((disks[0].Support, disks[0].Reason), Is.EqualTo((DiskSedSupport.Tcg, DiskSedReason.TypeUnread)), "TCG présent, norme lue avec sedutil-cli seulement");
                Assert.That(DiskSedRules.Kind(disks[0], false), Is.EqualTo(DiskEncryptionKind.Unknown));
                Assert.That(disks[1].Support, Is.EqualTo(DiskSedSupport.AtaSecurity), "mot de passe ATA seulement : « non Opal »");
                Assert.That(DiskSedRules.Kind(disks[1], false), Is.EqualTo(DiskEncryptionKind.None));
            });
        }

        void Parse_WhenSasUsbOrNothingRead_ShouldBeUnknownWithTheReason()
        {
            var disks = DiskSedRules.Parse("""
                disk=/dev/sdc tran=sas
                smart-begin
                Transport protocol:   SAS (SPL-4)
                smart-end
                disk=/dev/sdd tran=usb
                smart-begin
                smart-end
                disk=/dev/sde tran=sata
                disk=/dev/nvme2n1 tran=nvme
                oacs=0x17
                l0=
                """);
            Assert.Multiple(() =>
            {
                Assert.That(disks.Select(d => d.Support), Is.All.EqualTo(DiskSedSupport.Unknown));
                Assert.That(disks.Select(d => d.Reason), Is.EqualTo(new[] { DiskSedReason.Sas, DiskSedReason.Usb, DiskSedReason.NoTool, DiskSedReason.DiscoveryUnreadable }));
                Assert.That(DiskSedRules.Parse(null), Is.Empty);
                Assert.That(DiskSedRules.Parse("commande refusée"), Is.Empty);
            });
        }

        void Level0_WhenTooShortOrNotHex_ShouldBeNull()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DiskSedRules.Level0(""), Is.Null);
                Assert.That(DiskSedRules.Level0("zz"), Is.Null);
                Assert.That(DiskSedRules.Level0("abc"), Is.Null);
                Assert.That(DiskSedRules.Level0(new string('0', 4096)), Is.Null, "réponse vide (tout à zéro)");
            });
        }

        void Kind_ShouldPutAnEnabledSedFirstThenDmCryptThenPossible()
        {
            var opal = Sed("/dev/a", DiskSedSupport.Opal, DiskSedLocking.Disabled);
            Assert.Multiple(() =>
            {
                Assert.That(DiskSedRules.Kind(opal with { Locking = DiskSedLocking.Enabled }, true), Is.EqualTo(DiskEncryptionKind.SedEnabled));
                Assert.That(DiskSedRules.Kind(opal, true), Is.EqualTo(DiskEncryptionKind.DmCrypt));
                Assert.That(DiskSedRules.Kind(opal, false), Is.EqualTo(DiskEncryptionKind.SedPossible));
                Assert.That(DiskSedRules.Kind(null, true), Is.EqualTo(DiskEncryptionKind.DmCrypt));
                Assert.That(DiskSedRules.Kind(null, false), Is.EqualTo(DiskEncryptionKind.Unknown), "SED pas lu : jamais « aucun »");
            });
        }

        void Hardware_ShouldNeedEveryDiskEnabledAndNeverWithCeph()
        {
            var seds = new Dictionary<(string, string), DiskSedDto>
            {
                [("pve1", "/dev/nvme1n1")] = Sed("/dev/nvme1n1", DiskSedSupport.Opal, DiskSedLocking.Enabled),
                [("pve2", "/dev/nvme1n1")] = Sed("/dev/nvme1n1", DiskSedSupport.Opal, DiskSedLocking.Disabled)
            };
            DiskSedDto? Of(string node, string dev) => seds.GetValueOrDefault((node, dev));
            var plan = new CephSetupPlanDto { Datacenter = new DatacenterRef("dc", "DC", default) };
            Assert.Multiple(() =>
            {
                Assert.That(DiskSedRules.HardwareBlockers([("pve1", "/dev/nvme1n1")], Of), Is.Empty);
                Assert.That(DiskSedRules.HardwareBlockers([("pve1", "/dev/nvme1n1"), ("pve2", "/dev/nvme1n1"), ("pve3", "/dev/sdb")], Of),
                    Is.EqualTo(new[] { "pve2 nvme1n1", "pve3 sdb" }), "SED pas activé, ou pas lu");
                Assert.That(DiskSedRules.DefaultChoice(2, 0, CephOsdEncryption.Hardware), Is.EqualTo(CephOsdEncryption.Hardware), "choisi et possible : gardé");
                Assert.That(DiskSedRules.DefaultChoice(2, 1, CephOsdEncryption.Hardware), Is.EqualTo(CephOsdEncryption.None), "plus possible : retiré");
                Assert.That(DiskSedRules.DefaultChoice(2, 1, CephOsdEncryption.Ceph), Is.EqualTo(CephOsdEncryption.Ceph), "choix de l'utilisateur gardé");
                Assert.That(DiskSedRules.DefaultChoice(0, 0, CephOsdEncryption.None), Is.EqualTo(CephOsdEncryption.None), "rien de coché");
                Assert.That(CephOsdBatchRules.Validate(new CephOsdBatchRequest { Disks = [new CephDiskRef { Node = "pve1", DevPath = "/dev/sdb" }], Hardware = true, Encrypted = true }, plan),
                    Is.EqualTo(Messages.CephOsdBatch_HardwareAndCeph));
            });
        }

        // LockingEnabled does not say that the global range locks on power loss ("initialSetup" only).
        void Hardware_WhenGlobalRangeNotConfirmed_ShouldRefuseAndNeverBeChosenByDefault()
        {
            var plan = new CephSetupPlanDto
            {
                Datacenter = new DatacenterRef("dc", "DC", default),
                Nodes = [new CephSetupNodeDto { Name = "pve1", State = CephNodeState.Ready, FreeDisks = [new CephFreeDiskDto { DevPath = "/dev/sdb" }] }]
            };
            CephOsdBatchRequest Ask(bool confirmed) =>
                new() { Disks = [new CephDiskRef { Node = "pve1", DevPath = "/dev/sdb" }], Hardware = true, HardwareRangeConfirmed = confirmed };
            Assert.Multiple(() =>
            {
                Assert.That(DiskSedRules.HardwareRangeAccepted(true, false), Is.False);
                Assert.That(DiskSedRules.HardwareRangeAccepted(true, true), Is.True);
                Assert.That(DiskSedRules.HardwareRangeAccepted(false, false), Is.True, "dm-crypt ou aucun : rien à confirmer");
                Assert.That(CephOsdBatchRules.Validate(Ask(false), plan), Is.EqualTo(Messages.CephOsdBatch_HardwareRangeUnconfirmed));
                Assert.That(Messages.CephOsdBatch_HardwareRangeUnconfirmed, Does.Contain("dm-crypt"), "dm-crypt proposé");
                Assert.That(CephOsdBatchRules.Validate(Ask(true), plan), Is.Null);
                Assert.That(DiskSedRules.DefaultChoice(2, 0, CephOsdEncryption.None), Is.EqualTo(CephOsdEncryption.None), "jamais « Matériel » d'office");
                Assert.That(DiskSedRules.DefaultChoice(2, 0, CephOsdEncryption.Ceph), Is.EqualTo(CephOsdEncryption.Ceph));
            });
        }

        // OSD creation reads the SED again on the node, never the cached reading.
        void SedCache_WhenOsdCreationAsksFresh_ShouldReadTheNodeAgain()
        {
            var now = DateTimeOffset.UnixEpoch.AddDays(1);
            Assert.Multiple(() =>
            {
                Assert.That(DiskEncryptionService.UseCached(false, now.AddMinutes(5), now), Is.True, "affichage : lecture gardée");
                Assert.That(DiskEncryptionService.UseCached(true, now.AddMinutes(5), now), Is.False, "création : relu");
                Assert.That(DiskEncryptionService.UseCached(false, now, now), Is.False, "délai passé");
            });
        }

        void OsdEncrypted_ShouldReadProxmoxDiskList()
        {
            var disks = JsonSerializer.Deserialize<List<PveDisk>>("""
                [{"devpath":"/dev/sda","osdid":-1,"osdid-list":null,"used":"BIOS boot"},
                 {"devpath":"/dev/sdb","osdid":"4","osdid-list":["4"],"osdencrypted":0,"used":"LVM"},
                 {"devpath":"/dev/sdc","osdid":"5","osdid-list":["5"],"osdencrypted":1,"used":"LVM"},
                 {"devpath":"/dev/sdd","osdid":6,"used":"LVM"}]
                """, PveJson.Options)!;
            Assert.That(disks.Select(d => NodeParsers.Disk(d).OsdEncrypted), Is.EqualTo(new bool?[] { null, false, true, null }));
        }

        void HealthFinding_ShouldListUnencryptedOsdsWithTheirSedChance()
        {
            var opal = Sed("/dev/nvme1n1", DiskSedSupport.Opal, DiskSedLocking.Disabled, "Opal 2.0");
            CephOsdEncryptionDto Osd(int id, string host, bool? dmCrypt, DiskSedDto? sed) =>
                new() { OsdId = id, Host = host, DevPath = sed?.DevPath ?? "/dev/sdb", DmCrypt = dmCrypt, Sed = sed, Kind = DiskSedRules.Kind(sed, dmCrypt) };
            var finding = HealthService.DiskEncryptionFinding(_Dc, [
                Osd(3, "pve2", false, null),
                Osd(0, "pve1", false, opal),
                Osd(1, "pve1", true, opal),
                Osd(2, "pve1", false, opal with { Locking = DiskSedLocking.Enabled }),
                Osd(4, "pve2", false, Sed("/dev/sdc", DiskSedSupport.AtaSecurity, DiskSedLocking.Disabled)),
                Osd(5, "pve3", null, null)
            ])!;
            Assert.Multiple(() =>
            {
                Assert.That((finding.Severity, finding.Check), Is.EqualTo((HealthSeverity.Info, HealthCheckIds.DiskEncryption)));
                Assert.That(finding.Items.Select(i => i.Label), Is.EqualTo(new[] { "osd.0", "osd.4" }), "ni dm-crypt ni SED activé, SED lu ; SED pas lu (osd.3) ou dm-crypt inconnu : rien d'affirmé");
                Assert.That(finding.Detail, Does.Contain("2 autres OSD"), "osd.3 (SED pas lu) et osd.5 (rien lu) sont dits à part");
                Assert.That(finding.Items[0].Note, Does.Contain("Opal 2.0"));
                Assert.That(finding.Items[0].Link, Is.EqualTo(AppLinks.Node("dc", "pve1", "disks")));
                Assert.That(HealthText.LinkLabel(finding.Link), Is.EqualTo(Messages.Sante_DiskEncryptionAction), "« Voir les disques »");
                Assert.That(HealthService.DiskEncryptionFinding(_Dc, [Osd(1, "pve1", true, null)]), Is.Null);
            });
        }

        void FakePve_ShouldAnswerTheScanAsTheScriptDoes()
        {
            var level0 = DiskSedRules.Level0(Wilco.FakePve.FakePveState.OpalLevel0(locking: true));
            Assert.That((level0?.Support, level0?.Locking, level0?.Standard), Is.EqualTo(((DiskSedSupport?)DiskSedSupport.Opal, (DiskSedLocking?)DiskSedLocking.Enabled, "Opal 2.0")));
        }
    }
}
