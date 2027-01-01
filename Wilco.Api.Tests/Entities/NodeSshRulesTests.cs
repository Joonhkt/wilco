using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Maintenance SSH key: OpenSSH format, fingerprint, restricted node script, "check" response; HA stop policy.</summary>
[TestFixture]
public sealed class NodeSshRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("CrushCommands_ShouldNeedVersionEightModifyTheNodeAndCarryOneCheckedArgument", CrushCommands_ShouldNeedVersionEightModifyTheNodeAndCarryOneCheckedArgument),
            ("RemovalCommands_ShouldNeedVersionTenTargetTheRemovedNodeAndCheckTheirArguments", RemovalCommands_ShouldNeedVersionTenTargetTheRemovedNodeAndCheckTheirArguments),
            ("Delnode_ShouldNeedVersionNineModifyTheClusterAndRefuseItselfAnOnlineNodeOrOneWithGuests", Delnode_ShouldNeedVersionNineModifyTheClusterAndRefuseItselfAnOnlineNodeOrOneWithGuests),
            ("Commands_ShouldSayWhichVersionKnowsThemAndWhichModifyTheNode", Commands_ShouldSayWhichVersionKnowsThemAndWhichModifyTheNode),
            ("OsdDiskArgument_ShouldAcceptOnlyAWholeDisk", OsdDiskArgument_ShouldAcceptOnlyAWholeDisk),
            ("RouteArgument_WhenAValueIsOutOfTheScriptBounds_ShouldSendNothing", RouteArgument_WhenAValueIsOutOfTheScriptBounds_ShouldSendNothing),
            ("DirsArgument_ShouldKeepOnlyPathsTheScriptAccepts", DirsArgument_ShouldKeepOnlyPathsTheScriptAccepts),
            ("NodeScript_ShouldCarryItsVersionAndControlEveryArgument", NodeScript_ShouldCarryItsVersionAndControlEveryArgument),
            ("NodeScript_WhenListenVersion21_ShouldReadSoftwareOnlyAndPoseEveryTemplate", NodeScript_WhenListenVersion21_ShouldReadSoftwareOnlyAndPoseEveryTemplate),
            ("OsdCreateArgument_ShouldAddTheOptionsOnlyWhenAsked", OsdCreateArgument_ShouldAddTheOptionsOnlyWhenAsked),
            ("ScriptState_WhenTheApplicationEmbedsVersionFour_ShouldUpdateThroughTheKeyFromVersionTwo", ScriptState_WhenTheApplicationEmbedsVersionFour_ShouldUpdateThroughTheKeyFromVersionTwo),
            ("VerifyLine_ShouldBeReadyOnlyWhenTheKeyWorksAndTheScriptIsCurrent", VerifyLine_ShouldBeReadyOnlyWhenTheKeyWorksAndTheScriptIsCurrent),
            ("OsdShellCommand_WhenTheArgumentWouldBeRefusedByTheScript_ShouldGiveNothing", OsdShellCommand_WhenTheArgumentWouldBeRefusedByTheScript_ShouldGiveNothing),
            ("OsdShellCommand_WhenCreatingWithOptions_ShouldGiveTheExactPvecephCommand", OsdShellCommand_WhenCreatingWithOptions_ShouldGiveTheExactPvecephCommand),
            ("Unlock_ShouldBeAVersion14WriteOnAVmOfTheNodeItself", Unlock_ShouldBeAVersion14WriteOnAVmOfTheNodeItself),
            ("ClientIp_ShouldNeedVersionElevenReadOnlyAndAnswerOnlyAControlledAddress", ClientIp_ShouldNeedVersionElevenReadOnlyAndAnswerOnlyAControlledAddress),
            ("OsdCommands_ShouldNeedVersionSixModifyTheNodeAndCarryOneCheckedArgument", OsdCommands_ShouldNeedVersionSixModifyTheNodeAndCarryOneCheckedArgument),
            ("NodeScript_ShouldControlTheRouteTargetsItselfAndBoundEveryTrace", NodeScript_ShouldControlTheRouteTargetsItselfAndBoundEveryTrace),
            ("NodeScript_ShouldControlTheListenArgumentAndReadOnlyThisNode", NodeScript_ShouldControlTheListenArgumentAndReadOnlyThisNode),
            ("UpdateCerts_ShouldNeedVersionTwelveModifyAndReloadTheInterface", UpdateCerts_ShouldNeedVersionTwelveModifyAndReloadTheInterface),
            ("CrushRulePrune_ShouldBeAVersion13WriteWithoutArgumentThatKeepsTheUsedRules", CrushRulePrune_ShouldBeAVersion13WriteWithoutArgumentThatKeepsTheUsedRules),
            ("NodeScript_ShouldControlTheOsdArgumentsBeforeRunningPveceph", NodeScript_ShouldControlTheOsdArgumentsBeforeRunningPveceph),
            ("InstallCommand_ShouldPoseTheScriptAndRestrictTheKeyToItOnce", InstallCommand_ShouldPoseTheScriptAndRestrictTheKeyToItOnce),
            ("PublicKeyBlob_ShouldFollowTheOpenSshEcdsaFormat", PublicKeyBlob_ShouldFollowTheOpenSshEcdsaFormat),
            ("UpgradeOnly_ShouldTakeNamesAloneAndReadWhatWouldBeRemoved", UpgradeOnly_ShouldTakeNamesAloneAndReadWhatWouldBeRemoved),
            ("Upgrade_WhenAlreadyRunning_ShouldReturnTheRealOutcome", Upgrade_WhenAlreadyRunning_ShouldReturnTheRealOutcome),
            ("NodeScript_WhenDirs_ShouldControlThePathAndOnlyRead", NodeScript_WhenDirs_ShouldControlThePathAndOnlyRead),
            ("NodeScript_ShouldAcceptOnlyTheKnownCommandsOnTheNodeItself", NodeScript_ShouldAcceptOnlyTheKnownCommandsOnTheNodeItself),
            ("ListenArgument_ShouldJoinVmIdsWithinTheScriptBounds", ListenArgument_ShouldJoinVmIdsWithinTheScriptBounds),
            ("Relevant_ShouldNeedARebootOrShutdownAndGuestsUnderHa", Relevant_ShouldNeedARebootOrShutdownAndGuestsUnderHa),
            ("RouteArgument_WithNoTargetOrTooMany_ShouldSendNothing", RouteArgument_WithNoTargetOrTooMany_ShouldSendNothing),
            ("ScriptState_WithTheEmbeddedVersion_ShouldBeCurrentAndVersionOneShouldNeedAReinstall", ScriptState_WithTheEmbeddedVersion_ShouldBeCurrentAndVersionOneShouldNeedAReinstall),
            ("IsRouteTarget_WhenTrailingNewline_ShouldRefuseIt", IsRouteTarget_WhenTrailingNewline_ShouldRefuseIt),
            ("Fingerprint_ShouldBeTheUnpaddedBase64Sha256LikeSshKeygen", Fingerprint_ShouldBeTheUnpaddedBase64Sha256LikeSshKeygen),
            ("NeedsTriedKey_WhenUnlocking_ShouldDemandATriedNodeFirst", NeedsTriedKey_WhenUnlocking_ShouldDemandATriedNodeFirst),
            ("""ParseCheck_ShouldReadTheScriptVersionFromItsAnswer ("wilco-maint 1 pve-node-03\n", 1)""", () => ParseCheck_ShouldReadTheScriptVersionFromItsAnswer("wilco-maint 1 pve-node-03\n", 1)),
            ("""ParseCheck_ShouldReadTheScriptVersionFromItsAnswer ("wilco-maint 2 pbs\n", 2)""", () => ParseCheck_ShouldReadTheScriptVersionFromItsAnswer("wilco-maint 2 pbs\n", 2)),
            ("""ParseCheck_ShouldReadTheScriptVersionFromItsAnswer ("wilco-maint 0 pve1\n", Garbage)""", () => ParseCheck_ShouldReadTheScriptVersionFromItsAnswer("wilco-maint 0 pve1\n", NodeScriptVersion.Garbage)),
            ("""ParseCheck_ShouldReadTheScriptVersionFromItsAnswer ("wilco-maint -3 pve1\n", Garbage)""", () => ParseCheck_ShouldReadTheScriptVersionFromItsAnswer("wilco-maint -3 pve1\n", NodeScriptVersion.Garbage)),
            ("""ParseCheck_ShouldReadTheScriptVersionFromItsAnswer ("wilco-maint 0.50.1.1 pve1\n", 0.50.1.1)""", () => ParseCheck_ShouldReadTheScriptVersionFromItsAnswer("wilco-maint 0.50.1.1 pve1\n", NodeScriptVersion.Of(0, 50, 1, 1))),
            ("""ParseCheck_ShouldReadTheScriptVersionFromItsAnswer ("wilco-maint 0.50.1.1 \n", null)""", () => ParseCheck_ShouldReadTheScriptVersionFromItsAnswer("wilco-maint 0.50.1.1 \n", null)),
            ("ScriptVersion_ShouldBeItsOwnAndRankOldIntegersBeforeIt", ScriptVersion_ShouldBeItsOwnAndRankOldIntegersBeforeIt),
            ("FakeScriptVersion_ShouldBeTheOneEmbeddedByTheApplication", FakeScriptVersion_ShouldBeTheOneEmbeddedByTheApplication),
            ("RouteArgument_WithValidValues_ShouldJoinHopsWaitAndTargets", RouteArgument_WithValidValues_ShouldJoinHopsWaitAndTargets),
            ("""OsdIdArgument_ShouldBeAPlainNumberWithinTheScriptBounds (0, "0")""", () => OsdIdArgument_ShouldBeAPlainNumberWithinTheScriptBounds(0, "0")),
            ("""OsdIdArgument_ShouldBeAPlainNumberWithinTheScriptBounds (42, "42")""", () => OsdIdArgument_ShouldBeAPlainNumberWithinTheScriptBounds(42, "42")),
            ("OsdIdArgument_ShouldBeAPlainNumberWithinTheScriptBounds (-1, null)", () => OsdIdArgument_ShouldBeAPlainNumberWithinTheScriptBounds(-1, null)),
            ("OsdIdArgument_ShouldBeAPlainNumberWithinTheScriptBounds (100_000, null)", () => OsdIdArgument_ShouldBeAPlainNumberWithinTheScriptBounds(100_000, null)),
            ("""OsdCreateCommand_WhenTheDiskIsNotTakenByTheScript_ShouldKeepClassAndEncryption ("/dev/sdd", "ssd", true, "pveceph osd create /dev/sdd --crush-device-class ssd --encrypted 1")""", () => OsdCreateCommand_WhenTheDiskIsNotTakenByTheScript_ShouldKeepClassAndEncryption("/dev/sdd", "ssd", true, "pveceph osd create /dev/sdd --crush-device-class ssd --encrypted 1")),
            ("""OsdCreateCommand_WhenTheDiskIsNotTakenByTheScript_ShouldKeepClassAndEncryption ("/dev/xvdb", "ssd", true, "pveceph osd create /dev/xvdb --crush-device-class ssd --encrypted 1")""", () => OsdCreateCommand_WhenTheDiskIsNotTakenByTheScript_ShouldKeepClassAndEncryption("/dev/xvdb", "ssd", true, "pveceph osd create /dev/xvdb --crush-device-class ssd --encrypted 1")),
            ("""OsdCreateCommand_WhenTheDiskIsNotTakenByTheScript_ShouldKeepClassAndEncryption ("/dev/xvdb", null, false, "pveceph osd create /dev/xvdb")""", () => OsdCreateCommand_WhenTheDiskIsNotTakenByTheScript_ShouldKeepClassAndEncryption("/dev/xvdb", null, false, "pveceph osd create /dev/xvdb")),
            ("""ShutdownPolicy_ShouldReadTheHaOptionWithProxmoxDefault (null, "conditional")""", () => ShutdownPolicy_ShouldReadTheHaOptionWithProxmoxDefault(null, "conditional")),
            ("""ShutdownPolicy_ShouldReadTheHaOptionWithProxmoxDefault ("", "conditional")""", () => ShutdownPolicy_ShouldReadTheHaOptionWithProxmoxDefault("", "conditional")),
            ("""ShutdownPolicy_ShouldReadTheHaOptionWithProxmoxDefault ("shutdown_policy=migrate", "migrate")""", () => ShutdownPolicy_ShouldReadTheHaOptionWithProxmoxDefault("shutdown_policy=migrate", "migrate")),
            ("""ShutdownPolicy_ShouldReadTheHaOptionWithProxmoxDefault ("shutdown_policy=freeze", "freeze")""", () => ShutdownPolicy_ShouldReadTheHaOptionWithProxmoxDefault("shutdown_policy=freeze", "freeze")),
            ("""ShutdownPolicy_ShouldReadTheHaOptionWithProxmoxDefault ("other=1, shutdown_policy=failover", "failover")""", () => ShutdownPolicy_ShouldReadTheHaOptionWithProxmoxDefault("other=1, shutdown_policy=failover", "failover")));

        void CrushCommands_ShouldNeedVersionEightModifyTheNodeAndCarryOneCheckedArgument()
        {
            var script = NodeSshRules.NodeScript();

            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(8), "zones (site/zone, règle 2z), reçu par self-update");
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.CrushSite), Is.EqualTo(8));
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.CrushRule), Is.EqualTo(8));
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.CrushSite) && NodeSshRules.Modifies(NodeSshCommand.CrushRule), Is.True, "armement et audit");
                Assert.That(NodeSshRules.Wire(NodeSshCommand.CrushSite, NodeSshRules.CrushSiteArgument(" Paris")), Is.EqualTo("crush-site Paris"), "casse gardée");
                Assert.That(NodeSshRules.Wire(NodeSshCommand.CrushSite, NodeSshRules.CrushSiteArgument("zone-c", " S1")), Is.EqualTo("crush-site zone-c/S1"));
                Assert.That(NodeSshRules.CrushSiteArgument(null), Is.EqualTo("_"), "hors site");
                Assert.That(NodeSshRules.CrushSiteArgument("pa ris"), Is.Null);
                Assert.That(NodeSshRules.CrushSiteArgument(null, "s1"), Is.Null, "zone sans site");
                Assert.That(NodeSshRules.CrushSiteArgument("paris", "s/1"), Is.Null);
                Assert.That(NodeSshRules.CrushSiteArgument("paris", "default"), Is.Null);
                Assert.That(NodeSshRules.CrushSiteArgument("paris", "paris"), Is.Null, "zone distincte du site");
                Assert.That(NodeSshRules.Wire(NodeSshCommand.CrushRule, NodeSshRules.CrushRuleArgument("wilco_sites_2")), Is.EqualTo("crush-rule 2"));
                Assert.That(NodeSshRules.CrushRuleArgument("wilco_sites_2z_ssd"), Is.EqualTo("2z_ssd"), "règle d'une classe de disques");
                Assert.That(NodeSshRules.CrushRuleArgument("wilco_sites_1_nvme"), Is.EqualTo("1_nvme"));
                Assert.That(NodeSshRules.CrushRuleArgument("wilco_hosts_ssd"), Is.EqualTo("h_ssd"), "retour hors sites, une classe");
                Assert.That(NodeSshRules.CrushRuleArgument("wilco_hosts_"), Is.Null);
                Assert.That(NodeSshRules.CrushRuleArgument("wilco_sites_3"), Is.Null);
                Assert.That(NodeSshRules.CrushRuleArgument("wilco_sites_1z"), Is.Null);
                Assert.That(NodeSshRules.CrushRuleArgument("wilco_sites_2_SSD"), Is.Null);
                Assert.That(NodeSshRules.CrushRuleArgument("replicated_rule"), Is.Null, "règle de Proxmox : rien à créer");
                Assert.That(script, Does.Contain("ceph osd crush move \"$node\" \"$stype=$site\""), "le nœud lui-même, jamais un autre");
                Assert.That(script, Does.Contain("ceph osd crush move \"$node\" \"$btype=$zone\""));
                Assert.That(script, Does.Contain("ceph osd crush move \"$zone\" \"$stype=$site\""));
                Assert.That(script, Does.Contain("crush_bucket \"$zone\" \"${levels#* }\""));
                Assert.That(script, Does.Contain("host|osd|root|*' '*) echo \"$1 : déjà un bucket $type\" >&2; exit 3 ;;"), "un nœud, un disque ou une racine de ce nom est refusé");
                Assert.That(script, Does.Not.Contain("datacenter=\"$site\"").And.Not.Contain("room=\"$zone\""), "tout niveau sous la racine (room, rack, zone)");
                Assert.That(script, Does.Contain("create-replicated \"$rule\" default \"${levels% *}\"").And.Contain("step choose firstn 0 type %s"),
                    "règle répartie au niveau des sites de la carte");
                Assert.That(script, Does.Contain("[ \"$zone\" != \"$site\" ] || refuse"));
                Assert.That(script, Does.Contain("old=$(crush_place \"$node\")"), "seuls l'ancien site et l'ancienne zone du nœud peuvent être retirés");
                Assert.That(script, Does.Contain("drop_if_empty \"${old#* }\"\n    drop_if_empty \"${old% *}\""), "la zone avant le site");
                Assert.That(script, Does.Not.Contain("empty_sites"), "plus aucun site vide du cluster retiré au passage");
                Assert.That(script, Does.Contain("grep -Eq '^((1|2|2z)(_[a-z0-9_]{1,16})?|h_[a-z0-9_]{1,16})$' || refuse"));
                Assert.That(script, Does.Contain("/^# choose_args/"), "règle insérée avant les choose_args");
                Assert.That(script, Does.Contain("ceph osd setcrushmap -i \"$work/new\" \"$epoch\""), "carte reposée seulement si personne ne l'a changée");
                Assert.That(script, Does.Contain("case \"$1\" in ''|default|*'\n'*) refuse ;; esac"), "vide, default, saut de ligne refusés");
                Assert.That(script, Does.Contain("LC_ALL=C grep -Eq '^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$' || refuse"), "premier caractère alphanumérique : jamais une option");
            });
        }

        void RemovalCommands_ShouldNeedVersionTenTargetTheRemovedNodeAndCheckTheirArguments()
        {
            var script = NodeSshRules.NodeScript();
            NodeSshCommand[] removal = [NodeSshCommand.GuestConfs, NodeSshCommand.ConfMove, NodeSshCommand.ConfDrop, NodeSshCommand.OsdPurge, NodeSshCommand.NodeForget];

            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(10), "retrait d'un nœud, reçu par self-update");
                Assert.That(removal.Select(NodeSshRules.MinVersion), Is.All.EqualTo(10));
                Assert.That(removal.Select(c => NodeSshRules.Modifies(c)), Is.EqualTo(new[] { false, true, true, true, true }), "guest-confs : lecture seule");
                Assert.That(removal.Select(c => NodeSshRules.Wire(c)), Is.EqualTo(new[] { "guest-confs", "conf-move", "conf-drop", "osd-purge", "node-forget" }));
                Assert.That(NodeSshRules.ConfMoveArgument("pve3", 101, "pve1", "pve2"), Is.EqualTo("pve3:101:pve1"));
                Assert.That(NodeSshRules.ConfMoveArgument("pve3", 101, "pve3", "pve2"), Is.Null, "jamais vers lui-même");
                Assert.That(NodeSshRules.ConfMoveArgument("pve2", 101, "pve1", "pve2"), Is.Null, "jamais le nœud qui lance la commande");
                Assert.That(NodeSshRules.ConfMoveArgument("pve3", 99, "pve1", "pve2"), Is.Null, "n° de VM de Proxmox");
                Assert.That(NodeSshRules.ConfMoveArgument("pve3", 101, "x;reboot", "pve2"), Is.Null);
                Assert.That(NodeSshRules.ConfDropArgument("pve3", 111, "pve1"), Is.EqualTo("pve3:111"));
                Assert.That(NodeSshRules.ConfDropArgument("../etc", 111, "pve1"), Is.Null);
                Assert.That(NodeSshRules.RemoteNode(NodeSshCommand.ConfMove, "pve3:101:pve1"), Is.EqualTo("pve3"), "audit sur le nœud retiré");
                Assert.That(NodeSshRules.RemoteNode(NodeSshCommand.NodeForget, "pve3"), Is.EqualTo("pve3"));
                Assert.That(NodeSshRules.RemoteNode(NodeSshCommand.OsdPurge, "4"), Is.Null, "commande de cluster, tracée sur le nœud qui la lance");
                Assert.That(script, Does.Contain("offline_node \"$src\""), "conf-move et conf-drop : nœud hors ligne seulement");
                Assert.That(script, Does.Contain("[ \"$(member_state \"$dst\")\" = online ]"), "cible en ligne");
                Assert.That(script, Does.Contain("bad=$(local_disks \"$conf\")"), "disques partagés seulement");
                Assert.That(script, Does.Contain("*) echo \"osd.$arg est encore en marche"), "jamais un OSD en marche");
                Assert.That(script, Does.Contain("ceph osd purge \"$arg\" --yes-i-really-mean-it"));
                Assert.That(script, Does.Contain("[ \"$(member_state \"$arg\")\" = absent ]"), "node-forget : nœud déjà sorti du cluster");
                Assert.That(script, Does.Contain("ceph osd crush remove \"$arg\""), "bucket CRUSH vide retiré");
                Assert.That(script, Does.Contain("guest-confs) node_arg; offline_node \"$arg\""));
            });
        }

        void Delnode_ShouldNeedVersionNineModifyTheClusterAndRefuseItselfAnOnlineNodeOrOneWithGuests()
        {
            var script = NodeSshRules.NodeScript();

            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(9), "delnode, reçu par self-update");
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.Delnode), Is.EqualTo(9));
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.CrushSite), Is.EqualTo(8), "les autres commandes gardent leur version");
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.Delnode), Is.True, "armement et audit");
                Assert.That(NodeSshRules.Wire(NodeSshCommand.Delnode, NodeSshRules.DelnodeArgument("pve3", "pve1")), Is.EqualTo("delnode pve3"));
                Assert.That(NodeSshRules.DelnodeArgument("pve1", "pve1"), Is.Null, "jamais le nœud qui lance la commande");
                Assert.That(NodeSshRules.DelnodeArgument("PVE1", "pve1"), Is.Null);
                Assert.That(NodeSshRules.DelnodeArgument("../etc", "pve1"), Is.Null);
                Assert.That(NodeSshRules.DelnodeArgument("pve3;reboot", "pve1"), Is.Null);
                Assert.That(NodeSshRules.DelnodeArgument("-f", "pve1"), Is.Null);
                Assert.That(NodeSshRules.DelnodeArgument("pve3\n", "pve1"), Is.Null);
                Assert.That(NodeSshRules.DelnodeArgument("", "pve1"), Is.Null);
                Assert.That(NodeSshRules.DelnodeArgument(null, "pve1"), Is.Null);
                Assert.That(NodeSshRules.ManualEquivalent(NodeSshCommand.Delnode, "pve3"), Is.EqualTo("pvecm delnode pve3"));
                Assert.That(script, Does.Contain("grep -Eq '^[A-Za-z0-9][A-Za-z0-9.-]{0,62}$' || refuse"), "nom contrôlé par le script");
                Assert.That(script, Does.Contain("[ \"$arg\" != \"$node\" ] ||"), "jamais lui-même");
                Assert.That(script, Does.Contain("/etc/pve/.members"), "état du nœud lu dans le cluster");
                Assert.That(script, Does.Contain("offline) ;;"), "seul un nœud hors ligne est retiré");
                Assert.That(script, Does.Contain("\"/etc/pve/nodes/$arg\"/qemu-server/*.conf \"/etc/pve/nodes/$arg\"/lxc/*.conf"), "VM ou conteneur restant : refus");
                Assert.That(script, Does.Contain("pvecm delnode \"$arg\""));
                Assert.That(script, Does.Contain("rm -rf -- \"/etc/pve/nodes/$arg\""), "dossier du nœud nettoyé après");
                Assert.That(script.IndexOf("pvecm delnode", StringComparison.Ordinal), Is.LessThan(script.IndexOf("rm -rf --", StringComparison.Ordinal)));
            });
        }

        void Commands_ShouldSayWhichVersionKnowsThemAndWhichModifyTheNode()
        {
            Assert.Multiple(() =>
            {
                foreach (var command in Enum.GetValues<NodeSshCommand>())
                    Assert.That(NodeSshRules.MinVersion(command), Is.InRange(1, NodeSshRules.ScriptVersion), command.ToString());
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.Upgrade), Is.EqualTo(1), "déjà dans le premier script");
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.Governor), Is.EqualTo(2));
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.Route), Is.EqualTo(3), "rebonds, reçus par self-update");
                Assert.That(Enum.GetValues<NodeSshCommand>().Where(c => !NodeSshRules.Modifies(c)),
                    Is.EquivalentTo(new[]
                    {
                        NodeSshCommand.Check, NodeSshCommand.Facts, NodeSshCommand.Route, NodeSshCommand.Listen, NodeSshCommand.GuestConfs, NodeSshCommand.ClientIp,
                        NodeSshCommand.JoinFacts, NodeSshCommand.Dirs, NodeSshCommand.HostFacts, NodeSshCommand.PkgStatus, NodeSshCommand.PkgPending,
                        NodeSshCommand.DiskIo, NodeSshCommand.CephDiag, NodeSshCommand.CephLayout, NodeSshCommand.CephCrashList,
                        NodeSshCommand.CephConfigGet, NodeSshCommand.HostPackages, NodeSshCommand.DefenderStatus, NodeSshCommand.NicPinCheck,
                        NodeSshCommand.NicPinVerify, NodeSshCommand.CorosyncPing, NodeSshCommand.CorosyncConfRead, NodeSshCommand.PbsProbe, NodeSshCommand.SysUsage, NodeSshCommand.CorosyncLinks, NodeSshCommand.CephPoolQuotas, NodeSshCommand.ChronyTracking, NodeSshCommand.RootPubkey, NodeSshCommand.NicSpeeds,
                        NodeSshCommand.DiskSedScan, NodeSshCommand.DistCheck, NodeSshCommand.Pve8to9,
                        NodeSshCommand.BootFacts, NodeSshCommand.DmiMemory, NodeSshCommand.VhostFacts, NodeSshCommand.CephOkToStop, NodeSshCommand.CephSpace,
                        NodeSshCommand.PackagesBusy
                    }),
                    "lectures : ni armement, ni audit");
                Assert.That((int)NodeSshCommand.PackagesBusy, Is.EqualTo(135), "même numéro que la version Rust");
                Assert.That(((int)NodeSshCommand.UpgradeOnly, NodeSshRules.MinVersion(NodeSshCommand.UpgradeOnly)),
                    Is.EqualTo((136, NodeScriptVersion.Parse("1.0.0-beta.6"))), "chosen packages of a host");
                Assert.That(new[] { NodeSshCommand.PackagesBusy, NodeSshCommand.NetApply }.Select(NodeSshRules.MinVersion),
                    Is.All.EqualTo(NodeScriptVersion.Parse("1.0.0-beta.4")), "packages-busy, et cidr6 dans le plan réseau");
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.Dirs), Is.EqualTo(16), "dossiers du fleecing, reçu par self-update");
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.Listen), Is.EqualTo(4), "services, reçu par self-update");
                Assert.That(new[] { NodeSshCommand.ChronyTracking, NodeSshCommand.RootPubkey, NodeSshCommand.QDeviceUninstall, NodeSshCommand.QnetdInstall, NodeSshCommand.QnetdRemove }
                    .Select(NodeSshRules.MinVersion), Is.All.EqualTo(54), "chrony-tracking et hôte du QDevice");
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.NicSpeeds), Is.EqualTo(55), "nic-speeds");
                Assert.That(NodeSshRules.Wire(NodeSshCommand.NicSpeeds, null), Is.EqualTo("nic-speeds"));
                Assert.That(new[] { NodeSshCommand.QDeviceUninstall, NodeSshCommand.QnetdInstall, NodeSshCommand.QnetdRemove }.Where(NodeSshRules.Modifies),
                    Has.Exactly(3).Items, "écritures : qdevice-uninstall, qnetd-install, qnetd-remove");
                Assert.That(NodeSshRules.Wire(NodeSshCommand.Route, "15:2:172.22.0.1"), Is.EqualTo("route 15:2:172.22.0.1"));
                Assert.That(NodeSshRules.Wire(NodeSshCommand.Governor, "performance"), Is.EqualTo("governor performance"));
                Assert.That(NodeSshRules.Wire(NodeSshCommand.NagRemove, null), Is.EqualTo("nag-remove"));
                Assert.That(Enum.GetValues<NodeSshCommand>().Where(c => c >= NodeSshCommand.BootFacts && c < NodeSshCommand.CrushRuleCreate && c != NodeSshCommand.KernelPurge).Select(NodeSshRules.MinVersion),
                    Is.All.EqualTo(72), "noyaux, Ceph, MDS et ceph-mon-compact : seuil des anciens scripts gardé");
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.KernelPurge), Is.EqualTo(NodeScriptVersion.Parse("1.0.0-beta.2")),
                    "kernel-purge : paquets de série purgés depuis 1.0.0-beta.2, un script plus ancien est mis à jour avant");
                Assert.That(Enum.GetValues<NodeSshCommand>().Where(c => c is >= NodeSshCommand.CrushRuleCreate and <= NodeSshCommand.CrushRuleRename).Select(c => (NodeSshRules.MinVersion(c), NodeSshRules.Modifies(c))),
                    Is.All.EqualTo((NodeSshRules.CrushRulesSince, true)), "règles CRUSH (créer, retirer, renommer), toutes des écritures");
                Assert.That(new[] { NodeSshCommand.CephSpace, NodeSshCommand.CephTrashPurge, NodeSshCommand.CephBalancerUpmap }.Select(c => (NodeSshRules.MinVersion(c), NodeSshRules.Modifies(c))),
                    Is.EqualTo(new[] { (NodeSshRules.CephCleanupSince, false), (NodeSshRules.CephCleanupSince, true), (NodeSshRules.CephCleanupSince, true) }),
                    "faire de la place : une lecture, deux écritures");
                Assert.That(Enum.GetValues<NodeSshCommand>().Select(c => NodeSshRules.Wire(c)), Is.Unique, "un mot par commande");
            });
        }

        void OsdDiskArgument_ShouldAcceptOnlyAWholeDisk()
        {
            (string? devPath, string? expected)[] table =
            [
                ("/dev/sdd", "sdd"),
                ("/dev/sdab", "sdab"),
                ("/dev/vdb", "vdb"),
                ("/dev/nvme0n1", "nvme0n1"),
                ("/dev/sdd1", null),
                ("/dev/nvme0n1p1", null),
                ("/dev/dm-3", null),
                ("/dev/sdd;reboot", null),
                ("/dev/sdd\n", null),
                ("/dev/../sda", null),
                ("sdd", null),
                ("/dev/SDD", null),
                (null, null),
            ];
            var fautes = new List<string>();
            foreach (var (devPath, expected) in table)
                try { OsdDiskArgument_ShouldAcceptOnlyAWholeDiskCas(devPath, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({devPath}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void RouteArgument_WhenAValueIsOutOfTheScriptBounds_ShouldSendNothing()
        {
            (int hops, int wait, string target)[] table =
            [
                (0, 2, "172.22.0.1"),
                (31, 2, "172.22.0.1"),
                (15, 0, "172.22.0.1"),
                (15, 6, "172.22.0.1"),
                (15, 2, "010.2.0.1"),
                (15, 2, "172.22.0"),
                (15, 2, "172.22.0.256"),
                (15, 2, "pbs.example.org"),
                (15, 2, "fe80::1"),
                (15, 2, "172.22.0.1;reboot"),
                (15, 2, "-n"),
                (15, 2, " 172.22.0.1"),
            ];
            var fautes = new List<string>();
            foreach (var (hops, wait, target) in table)
                try { RouteArgument_WhenAValueIsOutOfTheScriptBounds_ShouldSendNothingCas(hops, wait, target); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({hops}, {wait}, {target}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void DirsArgument_ShouldKeepOnlyPathsTheScriptAccepts()
        {
            (string path, string? attendu)[] table =
            [
                ("/var/lib/vz", "/var/lib/vz"),
                (" /var/lib/vz/ ", "/var/lib/vz"),
                ("/", "/"),
                ("/mnt/pve/cob-nas_2.x", "/mnt/pve/cob-nas_2.x"),
                ("var/lib", null),
                ("/var/../etc", null),
                ("/var/./lib", null),
                ("/var//lib", null),
                ("/var/lib vz", null),
                ("/var/$(id)", null),
                ("", null),
            ];
            var fautes = new List<string>();
            foreach (var (path, attendu) in table)
                try { Assert.That(DirsArgument_ShouldKeepOnlyPathsTheScriptAcceptsCas(path), Is.EqualTo(attendu)); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({path}, {attendu}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void NodeScript_ShouldCarryItsVersionAndControlEveryArgument()
        {
            var script = NodeSshRules.NodeScript();

            Assert.Multiple(() =>
            {
                Assert.That(script, Does.StartWith("#!/bin/sh\n"));
                Assert.That(script, Does.Contain($"{NodeSshRules.VersionMarker}{NodeSshRules.ScriptVersionText}\n"), "repère contrôlé par self-update");
                Assert.That(script, Does.Contain($"version={NodeSshRules.ScriptVersionText}\n"));
                Assert.That(script, Does.Contain($"self={NodeSshRules.ScriptPath}\n"));
                Assert.That(script, Does.Contain("set -f"), "aucun joker développé dans la commande reçue");
                Assert.That(script, Does.Contain("[ $# -le 2 ] || refuse"), "au plus un argument");
                Assert.That(script, Does.Contain("word_arg() { case \"$arg\" in ''|*[!a-z0-9_]*) refuse ;; esac; }"), "nom de governor contrôlé");
                Assert.That(script, Does.Contain("! sh -n \"$self.new\"").And.Contain("mv \"$self.new\" \"$self\""), "nouveau script contrôlé puis remplacé d'un coup");
                Assert.That(script, Does.Contain("systemctl enable --quiet wilco-cpu-governor.service"), "governor gardé au redémarrage");
                Assert.That(script, Does.Not.Contain("After=multi-user.target"), "pas de cycle d'ordre avec la cible qui le réclame");
                Assert.That(script, Does.Contain("if [ \"$state\" = removed ]; then echo \"nag=removed\"; exit 0; fi"), "bandeau : rien à faire s'il est déjà retiré");
                Assert.That(script, Does.Contain("cp -p \"$toolkit\" \"$toolkit.wilco-orig\""), "fichier d'origine sauvegardé");
                Assert.That(script, Does.Not.Contain("@VERSION@").And.Not.Contain("@SCRIPT@").And.Not.Contain("\r"));
                Assert.That(script.Split('\n'), Has.None.EqualTo("WILCO"), "ne ferme pas le heredoc de la commande d'installation");
            });
        }

        void NodeScript_WhenListenVersion21_ShouldReadSoftwareOnlyAndPoseEveryTemplate()
        {
            var script = NodeSshRules.NodeScript();
            var probe = NodeScriptParts.Quoted("probe");
            var powershell = NodeScriptParts.WindowsProbe;

            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(NodeSshRules.SoftwareSince), "logiciels, reçu par self-update");
                Assert.That(script, Does.Not.Match("@[A-Z]+@"), "gabarits posés");
                Assert.That(probe, Does.Not.Contain("'"), "le probe est entre apostrophes dans le script");
                Assert.That(script, Does.Contain("dpkg-query -W").And.Contain("rpm -qa").And.Contain("head -n 5000"));
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(22), "contexte SELinux, erreur de rpm, apk");
                Assert.That(script, Does.Contain("/proc/self/attr/current").And.Contain("pkgerr=rpm").And.Contain("apk list -I"));
                Assert.That(script, Does.Contain($"--timeout {NodeSshRules.WindowsProbeSeconds} -- powershell -NoProfile -NonInteractive"));
                Assert.That(probe + powershell, Does.Not.Contain("Set-").And.Not.Contain("apt ").And.Not.Contain(" rm ").And.Not.Contain("Remove-"), "lecture seule");
            });
        }

        void OsdCreateArgument_ShouldAddTheOptionsOnlyWhenAsked()
        {
            (string devPath, string? deviceClass, bool encrypted, string? expected)[] table =
            [
                ("/dev/sdd", null, false, "sdd"),
                ("/dev/sdd", "", false, "sdd"),
                ("/dev/sdd", "ssd", false, "sdd:ssd:0"),
                ("/dev/nvme0n1", null, true, "nvme0n1:_:1"),
                ("/dev/sdd", "hdd", true, "sdd:hdd:1"),
                ("/dev/sdd", "rapide", false, null),
                ("/dev/sdd1", null, false, null),
            ];
            var fautes = new List<string>();
            foreach (var (devPath, deviceClass, encrypted, expected) in table)
                try { OsdCreateArgument_ShouldAddTheOptionsOnlyWhenAskedCas(devPath, deviceClass, encrypted, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({devPath}, {deviceClass}, {encrypted}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void VerifyLine_ShouldBeReadyOnlyWhenTheKeyWorksAndTheScriptIsCurrent()
        {
            var ok = NodeSshRules.VerifyLine(new NodeSshTestDto { Success = true, Message = "", ScriptVersion = NodeSshRules.ScriptVersion });
            Assert.That(ok.Ready, Is.True);
            Assert.That(ok.Text, Does.Contain($"v{NodeSshRules.ScriptVersionText}"));
            Assert.That(NodeSshRules.VerifyLine(new NodeSshTestDto { Success = true, Message = "", ScriptVersion = NodeSshRules.SelfUpdateSince }).Ready, Is.EqualTo(NodeSshRules.SelfUpdateSince == NodeSshRules.ScriptVersion));
            foreach (var reason in new[] { NodeSshVerifyReason.KeyMissing, NodeSshVerifyReason.Unreachable, NodeSshVerifyReason.ScriptMissing, NodeSshVerifyReason.Other })
            {
                var line = NodeSshRules.VerifyLine(new NodeSshTestDto { Success = false, Message = "long", Reason = reason });
                Assert.That(line.Ready, Is.False);
                Assert.That(line.Text, Is.Not.Empty.And.Not.EqualTo("long"));
            }
        }

        void ScriptState_WhenTheApplicationEmbedsVersionFour_ShouldUpdateThroughTheKeyFromVersionTwo()
        {
            (int? version, NodeSshScriptState expected)[] table =
            [
                (null, NodeSshScriptState.Unknown),
                (1, NodeSshScriptState.Reinstall),
                (2, NodeSshScriptState.SelfUpdate),
                (3, NodeSshScriptState.SelfUpdate),
                (4, NodeSshScriptState.Current),
                (5, NodeSshScriptState.Newer),
            ];
            var fautes = new List<string>();
            foreach (var (version, expected) in table)
                try { ScriptState_WhenTheApplicationEmbedsVersionFour_ShouldUpdateThroughTheKeyFromVersionTwoCas(version, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({version}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void OsdShellCommand_WhenTheArgumentWouldBeRefusedByTheScript_ShouldGiveNothing()
        {
            (NodeSshCommand command, string argument)[] table =
            [
                (NodeSshCommand.OsdCreate, "sdd1"),
                (NodeSshCommand.OsdCreate, "-f"),
                (NodeSshCommand.OsdCreate, ""),
                (NodeSshCommand.OsdDestroy, "05"),
                (NodeSshCommand.OsdDestroy, "5;reboot"),
                (NodeSshCommand.OsdDestroy, "-1"),
            ];
            var fautes = new List<string>();
            foreach (var (command, argument) in table)
                try { OsdShellCommand_WhenTheArgumentWouldBeRefusedByTheScript_ShouldGiveNothingCas(command, argument); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({command}, {argument}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void OsdShellCommand_WhenCreatingWithOptions_ShouldGiveTheExactPvecephCommand()
        {
            (string argument, string? expected)[] table =
            [
                ("sdd", "pveceph osd create /dev/sdd"),
                ("sdd:ssd:0", "pveceph osd create /dev/sdd --crush-device-class ssd"),
                ("sdd:_:1", "pveceph osd create /dev/sdd --encrypted 1"),
                ("sdd:nvme:1", "pveceph osd create /dev/sdd --crush-device-class nvme --encrypted 1"),
                ("sdd:ssd", null),
                ("sdd:ssd:2", null),
            ];
            var fautes = new List<string>();
            foreach (var (argument, expected) in table)
                try { OsdShellCommand_WhenCreatingWithOptions_ShouldGiveTheExactPvecephCommandCas(argument, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({argument}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Unlock_ShouldBeAVersion14WriteOnAVmOfTheNodeItself()
        {
            var script = NodeSshRules.NodeScript();

            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(14), "verrou resté, reçu par self-update");
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.Unlock), Is.EqualTo(14));
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.Unlock), Is.True, "écriture : armement et audit");
                Assert.That(NodeSshRules.Wire(NodeSshCommand.Unlock, NodeSshRules.UnlockArgument(213)), Is.EqualTo("unlock 213"));
                Assert.That(NodeSshRules.UnlockArgument(99), Is.Null, "n° hors bornes");
                Assert.That(NodeSshRules.RemoteNode(NodeSshCommand.Unlock, "213"), Is.Null, "VM du nœud lui-même");
                Assert.That(script, Does.Contain("qm unlock \"$arg\""));
                Assert.That(script, Does.Contain("pct unlock \"$arg\""));
                Assert.That(script, Does.Contain("/etc/pve/qemu-server/$arg.conf"), "seulement une VM de ce nœud");
            });
        }

        void ClientIp_ShouldNeedVersionElevenReadOnlyAndAnswerOnlyAControlledAddress()
        {
            var script = NodeSshRules.NodeScript();

            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(11), "adresse de wilco, reçu par self-update");
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.ClientIp), Is.EqualTo(11));
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.ClientIp), Is.False, "lecture : ni armement, ni audit");
                Assert.That(NodeSshRules.Wire(NodeSshCommand.ClientIp), Is.EqualTo("client-ip"));
                Assert.That(script, Does.Contain("client-ip) no_arg"), "aucun argument");
                Assert.That(script, Does.Contain("client=${SSH_CLIENT:-}"), "variable absente : pas d'arrêt par set -u");
                Assert.That(script, Does.Contain("client=${client%% *}"), "première partie de $SSH_CLIENT");
                Assert.That(script, Does.Contain("''|*[!0-9A-Fa-f.:]*) echo \"adresse du client illisible\" >&2; exit 3"), "rien d'autre qu'une adresse");
                Assert.That(script, Does.Contain($"echo \"{WilcoAddressRules.ClientIpAnswer}$client\""));
            });
        }

        void OsdCommands_ShouldNeedVersionSixModifyTheNodeAndCarryOneCheckedArgument()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(6), "osd-create et osd-destroy, reçu par self-update");
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.OsdCreate), Is.EqualTo(6));
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.OsdDestroy), Is.EqualTo(6));
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.OsdCreate) && NodeSshRules.Modifies(NodeSshCommand.OsdDestroy), Is.True, "armement et audit");
                Assert.That(NodeSshRules.Wire(NodeSshCommand.OsdCreate, NodeSshRules.OsdDiskArgument("/dev/sdd")), Is.EqualTo("osd-create sdd"));
                Assert.That(NodeSshRules.Wire(NodeSshCommand.OsdDestroy, NodeSshRules.OsdIdArgument(5)), Is.EqualTo("osd-destroy 5"));
                Assert.That(NodeSshRules.OsdShellCommand(NodeSshCommand.OsdCreate, "nvme1n1"), Is.EqualTo("pveceph osd create /dev/nvme1n1"));
                Assert.That(NodeSshRules.OsdShellCommand(NodeSshCommand.OsdDestroy, "12"), Is.EqualTo("pveceph osd destroy 12 --cleanup 1"));
                Assert.That(NodeSshRules.OsdShellCommand(NodeSshCommand.Upgrade, "12"), Is.Null);
            });
        }

        void NodeScript_ShouldControlTheRouteTargetsItselfAndBoundEveryTrace()
        {
            var script = NodeSshRules.NodeScript();

            Assert.Multiple(() =>
            {
                Assert.That(script, Does.Contain("  route) route_arg\n"), "argument contrôlé avant tout");
                Assert.That(script, Does.Contain("case \"$arg\" in ''|*[!0-9.,:]*) refuse ;; esac"), "chiffres, points, virgules et deux-points seulement");
                Assert.That(script, Does.Contain($"[ \"$hops\" -le {NodeSshRules.RouteMaxHops} ]").And.Contain($"[ \"$wait\" -le {NodeSshRules.RouteMaxWait} ]"));
                Assert.That(script, Does.Contain($"[ \"$count\" -le {NodeSshRules.RouteMaxTargets} ] || refuse"));
                Assert.That(script, Does.Contain("ipv4 \"$target\" || refuse").And.Contain("case \"$octet\" in 0?*) return 1 ;; esac"), "IPv4 sans zéro de tête");
                Assert.That(script, Does.Contain("timeout \"$limit\" traceroute -n").And.Contain("timeout \"$limit\" mtr -r -n").And.Contain("timeout \"$limit\" tracepath -n"),
                    "chaque traceroute borné dans le temps, sans résolution de noms");
                Assert.That(script, Does.Contain("echo none"), "repli propre sans outil");
            });
        }

        void NodeScript_ShouldControlTheListenArgumentAndReadOnlyThisNode()
        {
            var script = NodeSshRules.NodeScript();

            Assert.Multiple(() =>
            {
                Assert.That(script, Does.Contain("listen) listen_arg"));
                Assert.That(script, Does.Contain($"curl -skL --max-redirs {NodeSshRules.ListenMaxRedirects} ").And.Contain($"--max-redirect={NodeSshRules.ListenMaxRedirects} "),
                    "titre de la page d'arrivée d'un site qui redirige, redirections bornées");
                Assert.That(script, Does.Contain($"[ \"$count\" -le {NodeSshRules.ListenMaxGuests} ] || refuse"));
                Assert.That(script.IndexOf("docker ps --format", StringComparison.Ordinal), Is.GreaterThan(0).And.LessThan(script.IndexOf("get() {", StringComparison.Ordinal)),
                    "Docker lu avant les pages web (un délai de pct exec ne le coupe plus)");
                Assert.That(script, Does.Contain("PATH=$PATH:/usr/local/bin:/usr/bin:/snap/bin"), "pct exec : PATH élargi pour trouver docker");
                Assert.That(script, Does.Contain("/etc/pve/nodes/$node/lxc/$guest.conf").And.Contain("/etc/pve/nodes/$node/qemu-server/$guest.conf"));
            });
        }

        void UpdateCerts_ShouldNeedVersionTwelveModifyAndReloadTheInterface()
        {
            var script = NodeSshRules.NodeScript();

            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(12), "certificats, reçu par self-update");
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.UpdateCerts), Is.EqualTo(12));
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.UpdateCerts), Is.True, "écriture : armement et audit");
                Assert.That(NodeSshRules.Wire(NodeSshCommand.UpdateCerts), Is.EqualTo("updatecerts"));
                Assert.That(script, Does.Contain("updatecerts) no_arg"), "aucun argument");
                Assert.That(script, Does.Contain("pvecm updatecerts --force"));
                Assert.That(script, Does.Contain("systemctl reload-or-restart pveproxy"));
            });
        }

        void CrushRulePrune_ShouldBeAVersion13WriteWithoutArgumentThatKeepsTheUsedRules()
        {
            var script = NodeSshRules.NodeScript();

            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(13), "règles inutilisées, reçu par self-update");
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.CrushRulePrune), Is.EqualTo(13));
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.CrushRulePrune), Is.True, "écriture : armement et audit");
                Assert.That(NodeSshRules.Wire(NodeSshCommand.CrushRulePrune, null), Is.EqualTo("crush-rule-prune"));
                Assert.That(script, Does.Contain("crush-rule-prune) no_arg"), "aucun argument");
                Assert.That(script, Does.Contain("wilco_(sites|hosts)_"), "seulement les règles de l'application");
                Assert.That(script, Does.Contain("ceph osd crush rule rm \"$rule\""));
            });
        }

        void NodeScript_ShouldControlTheOsdArgumentsBeforeRunningPveceph()
        {
            var script = NodeSshRules.NodeScript();

            Assert.Multiple(() =>
            {
                Assert.That(script, Does.Contain("  osd-create) osd_opts; disk_arg; pveceph osd create \"/dev/$arg\" $opts ;;"), "disque contrôlé avant tout");
                Assert.That(script, Does.Contain("grep -Eq '^(_|hdd|ssd|nvme):(0|1)(:(_|sd[a-z]+|vd[a-z]+|nvme[0-9]+n[0-9]+):(_|sd[a-z]+|vd[a-z]+|nvme[0-9]+n[0-9]+))?$' || refuse"),
                    "options contrôlées (DB/WAL compris)");
                Assert.That(script, Does.Contain("[ \"$oo_db\" != \"$arg\" ] && [ \"$oo_wal\" != \"$arg\" ] || refuse"), "DB et WAL jamais sur le disque de l'OSD");
                Assert.That(script, Does.Contain("  osd-destroy) osd_arg; pveceph osd destroy \"$arg\" --cleanup 1 ;;"));
                Assert.That(script, Does.Contain("grep -Eq '^(sd[a-z]+|vd[a-z]+|nvme[0-9]+n[0-9]+)$' || refuse"), "disque entier seulement");
                Assert.That(script, Does.Contain("[ -b \"/dev/$arg\" ]"), "périphérique bloc existant");
                Assert.That(script, Does.Contain("osd_arg() { case \"$arg\" in ''|*[!0-9]*|0?*) refuse ;; esac; [ ${#arg} -le 5 ] || refuse; }"),
                    "n° sans zéro de tête, borné");
            });
        }

        void InstallCommand_ShouldPoseTheScriptAndRestrictTheKeyToItOnce()
        {
            var line = "ecdsa-sha2-nistp256 AAAAE2VjZHNh wilco-maintenance";

            var command = NodeSshRules.InstallCommand(line);

            Assert.Multiple(() =>
            {
                Assert.That(command, Does.StartWith($"cat > {NodeSshRules.ScriptPath} <<'WILCO'\n#!/bin/sh"));
                Assert.That(command, Does.Contain(NodeSshRules.AuthorizedKeyCommand(line)).And.Contain($"restrict,pty,command=\"{NodeSshRules.ScriptPath}\" {line}"),
                    "ajoutée une seule fois, limitée au script, pseudo-terminal permis");
                Assert.That(command, Does.EndWith($"SSH_ORIGINAL_COMMAND=check {NodeSshRules.ScriptPath}"), "vérifiée sur place");
                Assert.That(command, Does.Contain("mkdir -p /root/.ssh && chmod 700 /root/.ssh\n"), "un PBS n'a pas toujours de dossier .ssh");
                Assert.That(command, Does.Not.Contain("\r"));
            });
        }

        void PublicKeyBlob_ShouldFollowTheOpenSshEcdsaFormat()
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var parameters = key.ExportParameters(false);

            var blob = NodeSshRules.PublicKeyBlob(parameters);

            var fields = ReadStrings(blob);
            Assert.Multiple(() =>
            {
                Assert.That(Encoding.ASCII.GetString(fields[0]), Is.EqualTo("ecdsa-sha2-nistp256"));
                Assert.That(Encoding.ASCII.GetString(fields[1]), Is.EqualTo("nistp256"));
                Assert.That(fields[2], Is.EqualTo(new byte[] { 0x04 }.Concat(parameters.Q.X!).Concat(parameters.Q.Y!).ToArray()), "point non compressé");
                Assert.That(NodeSshRules.PublicKeyLine(blob), Is.EqualTo($"ecdsa-sha2-nistp256 {Convert.ToBase64String(blob)} {NodeSshRules.KeyComment}"));
            });
        }

        // <summary>
        // An update already in progress is awaited, then its real outcome returned (unit failed: code 1), no longer
        // "succeeded" whatever happens.
        // </summary>
        void Upgrade_WhenAlreadyRunning_ShouldReturnTheRealOutcome()
        {
            var script = NodeSshRules.NodeScript();
            var start = script.IndexOf("node_upgrade() {", StringComparison.Ordinal);
            var upgrade = script[start..script.IndexOf("nag_state() {", start, StringComparison.Ordinal)];

            var lines = upgrade.Split('\n').Select(l => l.Trim()).ToList();
            var wait = lines.IndexOf("while systemctl is-active --quiet \"$upgrade_unit\"; do sleep 2; done");

            Assert.Multiple(() =>
            {
                Assert.That(wait, Is.GreaterThan(0), "fin attendue");
                Assert.That(lines[wait + 1], Is.EqualTo("if systemctl is-failed --quiet \"$upgrade_unit\"; then status=1; fi"), "issue réelle lue");
                Assert.That(upgrade, Does.Contain("[ \"$status\" -eq 0 ] || {"), "code rendu");
            });
        }

        void UpgradeOnly_ShouldTakeNamesAloneAndReadWhatWouldBeRemoved()
        {
            string[][] refused = [[], ["openssl libssl3"], ["openssl;reboot"], ["$(id)"], ["-o"], ["openssl-"], ["openssl\n"], [.. Enumerable.Range(0, NodeSshRules.PackagesMax + 1).Select(i => $"p{i}")]];
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.UpgradeOnlyArgument(["openssl", "libssl3t64", "openssl", "g++-14"]), Is.EqualTo("openssl,libssl3t64,g++-14"));
                foreach (var names in refused)
                    Assert.That(NodeSshRules.UpgradeOnlyArgument(names), Is.Null, string.Join(" ", names));
                Assert.That(NodeSshRules.UpgradeOnlyRemovals("Reading package lists...\nRemv pve-manager [9.0.10]\nRemv proxmox-ve [9.0.0]\n"), Is.EqualTo(new[] { "pve-manager", "proxmox-ve" }));
                Assert.That(NodeSshRules.UpgradeOnlyRemovals("Setting up openssl ..."), Is.Empty);
            });
        }

        void NodeScript_WhenDirs_ShouldControlThePathAndOnlyRead()
        {
            var script = NodeSshRules.NodeScript();

            Assert.Multiple(() =>
            {
                Assert.That(script, Does.Contain("dirs) dir_arg"), "chemin contrôlé avant tout");
                Assert.That(script, Does.Contain("case \"$arg/\" in */./*|*/../*) refuse ;; esac"), "ni . ni ..");
                Assert.That(script, Does.Contain($"head -n {NodeSshRules.DirsMaxEntries}").And.Contain($"-le {NodeSshRules.DirsMaxPath} ]"), "bornes du script");
                Assert.That(script, Does.Contain("timeout 5 df -B1 --output=fstype,source,avail"), "un montage réseau figé ne bloque pas");
                Assert.That(script, Does.Not.Contain("@MAXDIRS@").And.Not.Contain("@MAXPATH@"));
            });
        }

        void NodeScript_ShouldAcceptOnlyTheKnownCommandsOnTheNodeItself()
        {
            var script = NodeSshRules.NodeScript();

            Assert.Multiple(() =>
            {
                foreach (var command in Enum.GetValues<NodeSshCommand>())
                    Assert.That(script, Does.Match($@"  {NodeSshRules.Wire(command)}\)\s"), command.ToString());
                Assert.That(script, Does.Contain("node=$(hostname)"), "jamais un nœud venu de l'application");
                Assert.That(script, Does.Contain("*) echo \"commande refusée"));
                Assert.That(script, Does.Contain("DEBIAN_FRONTEND=noninteractive").And.Contain("--force-confold"), "aucune question d'apt");
            });
        }

        void ListenArgument_ShouldJoinVmIdsWithinTheScriptBounds()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ListenArgument([101, 215]), Is.EqualTo("101,215"));
                Assert.That(NodeSshRules.ListenArgument([]), Is.Null);
                Assert.That(NodeSshRules.ListenArgument([99]), Is.Null, "n° de VM de Proxmox : 100 et plus");
                Assert.That(NodeSshRules.ListenArgument([.. Enumerable.Range(100, NodeSshRules.ListenMaxGuests + 1)]), Is.Null);
            });
        }

        void Relevant_ShouldNeedARebootOrShutdownAndGuestsUnderHa()
        {
            Assert.Multiple(() =>
            {
                Assert.That(HaPolicyRules.Relevant(MaintenanceOperations.All, haManaged: true), Is.True);
                Assert.That(HaPolicyRules.Relevant(MaintenanceOperations.Shutdown, haManaged: true), Is.True);
                Assert.That(HaPolicyRules.Relevant(MaintenanceOperations.All, haManaged: false), Is.False);
                Assert.That(HaPolicyRules.Relevant(MaintenanceOperations.Evacuate | MaintenanceOperations.Update, haManaged: true), Is.False);
            });
        }

        void RouteArgument_WithNoTargetOrTooMany_ShouldSendNothing()
        {
            var many = Enumerable.Range(1, NodeSshRules.RouteMaxTargets + 1).Select(i => $"10.0.0.{i}").ToList();

            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.RouteArgument(15, 2, []), Is.Null);
                Assert.That(NodeSshRules.RouteArgument(15, 2, many), Is.Null);
                Assert.That(NodeSshRules.RouteArgument(15, 2, many.Take(NodeSshRules.RouteMaxTargets).ToList()), Is.Not.Null);
            });
        }

        void ScriptState_WithTheEmbeddedVersion_ShouldBeCurrentAndVersionOneShouldNeedAReinstall()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptState(NodeSshRules.ScriptVersion), Is.EqualTo(NodeSshScriptState.Current));
                Assert.That(NodeSshRules.ScriptState(1), Is.EqualTo(NodeSshScriptState.Reinstall), "le premier script ne sait pas se mettre à jour");
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(NodeSshRules.SelfUpdateSince));
            });
        }

        void IsRouteTarget_WhenTrailingNewline_ShouldRefuseIt() =>
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.IsRouteTarget("10.0.100.1"), Is.True);
                Assert.That(NodeSshRules.IsRouteTarget("10.0.100.1\n"), Is.False);
            });

        void Fingerprint_ShouldBeTheUnpaddedBase64Sha256LikeSshKeygen()
        {
            var blob = "abc"u8.ToArray();

            Assert.That(NodeSshRules.Fingerprint(blob), Is.EqualTo("SHA256:ungWv48Bz+pBQUDeXa4iI7ADYaOWF3qctBD/YfIAFa0"));
        }

        void NeedsTriedKey_WhenUnlocking_ShouldDemandATriedNodeFirst() =>
            Assert.That(Enum.GetValues<NodeSshCommand>().Where(NodeSshRules.NeedsTriedKey), Is.EqualTo(new[] { NodeSshCommand.Unlock }),
                "débloquer une VM n'est jamais le premier contact SSH avec un nœud");

        void ParseCheck_ShouldReadTheScriptVersionFromItsAnswer(string output, int? expected) =>
            Assert.That(NodeSshRules.ParseCheck(output)?.Version, Is.EqualTo(expected));

        // The script has its own number, raised at each change of the script, not that of the wilco version. Old integer always older,
        // unreadable older than everything (never "newer" by mistake), pre-release before the final, text rendered as written.
        void ScriptVersion_ShouldBeItsOwnAndRankOldIntegersBeforeIt()
        {
            var app = NodeSshRules.ScriptVersion;
            static int R(string text) => NodeScriptVersion.Parse(text) ?? 0;
            (string? Text, NodeSshScriptState State)[] table =
            [
                (null, NodeSshScriptState.Unknown), ("1", NodeSshScriptState.Reinstall), ("72", NodeSshScriptState.SelfUpdate),
                ("73", NodeSshScriptState.SelfUpdate), ("999999", NodeSshScriptState.SelfUpdate), ("0.50.1", NodeSshScriptState.SelfUpdate),
                ("1.0.0-beta.3", NodeSshScriptState.SelfUpdate), ("1.0.0-beta.5", NodeSshScriptState.SelfUpdate), ("1.0.0-beta.6", NodeSshScriptState.Current),
                ("9.0.0.0", NodeSshScriptState.Newer),
                ("abc", NodeSshScriptState.SelfUpdate), ("1000000", NodeSshScriptState.SelfUpdate), ("0.50.1.1.1", NodeSshScriptState.SelfUpdate),
                ("10.0.0", NodeSshScriptState.SelfUpdate), ("0.50.1.9500", NodeSshScriptState.SelfUpdate), ("0.50.x", NodeSshScriptState.SelfUpdate)
            ];
            Assert.Multiple(() =>
            {
                Assert.That(app, Is.GreaterThanOrEqualTo(NodeScriptVersion.AppBase));
                foreach (var (text, state) in table)
                    Assert.That(NodeSshRules.ScriptState(NodeScriptVersion.Parse(text)), Is.EqualTo(state), text ?? "null");
                Assert.That(R("0.50.1.2"), Is.GreaterThan(R("0.50.1.1")));
                Assert.That(R("0.51.0"), Is.GreaterThan(R("0.50.99.8999")));
                Assert.That(R("1.0.0-beta.1"), Is.LessThan(R("1.0.0-beta.2")));
                Assert.That(R("1.0.0-beta.2"), Is.LessThan(R("1.0.0")));
                Assert.That(R("1.0.0-beta.2"), Is.GreaterThan(R("0.99.99.8999")));
                foreach (var text in new[] { "73", "0.50.1.1", "0.50.1", "1.0.0", "1.0.0-beta.2", "9.99.99.8999" })
                    Assert.That(NodeScriptVersion.Text(NodeScriptVersion.Parse(text)), Is.EqualTo(text), "rendu tel qu'écrit");
                Assert.That(NodeScriptVersion.Text(null), Is.EqualTo("?"));
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.BootFacts), Is.EqualTo(72), "un ancien script qui les connaît garde ses lectures");
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.CrushRuleCreate), Is.EqualTo(NodeScriptVersion.AppBase), "un ancien entier ne les connaît pas");
                Assert.That(NodeScriptVersion.Parse("73"), Is.LessThan(NodeSshRules.CrushRulesSince));
            });
        }

        void FakeScriptVersion_ShouldBeTheOneEmbeddedByTheApplication() =>
            Assert.That(new Wilco.FakePve.FakePveOptions().SshScriptVersion, Is.EqualTo(NodeSshRules.ScriptVersion), "la démo installe le script de l'application");

        void RouteArgument_WithValidValues_ShouldJoinHopsWaitAndTargets() =>
            Assert.That(NodeSshRules.RouteArgument(15, 2, ["172.22.0.1", "10.0.100.20"]), Is.EqualTo("15:2:172.22.0.1,10.0.100.20"));

        void OsdIdArgument_ShouldBeAPlainNumberWithinTheScriptBounds(int id, string? expected) =>
            Assert.That(NodeSshRules.OsdIdArgument(id), Is.EqualTo(expected));

        void OsdCreateCommand_WhenTheDiskIsNotTakenByTheScript_ShouldKeepClassAndEncryption(string device, string? cls, bool encrypted, string expected) =>
            Assert.That(NodeSshRules.OsdCreateCommand(device, cls, encrypted), Is.EqualTo(expected));

        void ShutdownPolicy_ShouldReadTheHaOptionWithProxmoxDefault(string? ha, string expected) =>
            Assert.That(HaPolicyRules.ShutdownPolicy(ha), Is.EqualTo(expected));
    }

    private static void ScriptState_WhenTheApplicationEmbedsVersionFour_ShouldUpdateThroughTheKeyFromVersionTwoCas(int? version, NodeSshScriptState expected) =>
        Assert.That(NodeSshRules.ScriptState(version, current: 4, selfUpdateSince: 2), Is.EqualTo(expected));

    private static string? DirsArgument_ShouldKeepOnlyPathsTheScriptAcceptsCas(string path) => NodeSshRules.DirsArgument(path);

    private static void RouteArgument_WhenAValueIsOutOfTheScriptBounds_ShouldSendNothingCas(int hops, int wait, string target) =>
        Assert.That(NodeSshRules.RouteArgument(hops, wait, [target]), Is.Null);

    private static void OsdDiskArgument_ShouldAcceptOnlyAWholeDiskCas(string? devPath, string? expected) =>
        Assert.That(NodeSshRules.OsdDiskArgument(devPath), Is.EqualTo(expected));

    private static void OsdShellCommand_WhenTheArgumentWouldBeRefusedByTheScript_ShouldGiveNothingCas(NodeSshCommand command, string argument) =>
        Assert.That(NodeSshRules.OsdShellCommand(command, argument), Is.Null);

    private static void OsdCreateArgument_ShouldAddTheOptionsOnlyWhenAskedCas(string devPath, string? deviceClass, bool encrypted, string? expected) =>
        Assert.That(NodeSshRules.OsdCreateArgument(devPath, deviceClass, encrypted), Is.EqualTo(expected));

    private static void OsdShellCommand_WhenCreatingWithOptions_ShouldGiveTheExactPvecephCommandCas(string argument, string? expected) =>
        Assert.That(NodeSshRules.OsdShellCommand(NodeSshCommand.OsdCreate, argument), Is.EqualTo(expected));

    private static List<byte[]> ReadStrings(byte[] blob)
    {
        var fields = new List<byte[]>();
        var offset = 0;
        while (offset < blob.Length)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(blob.AsSpan(offset, 4));
            fields.Add(blob.AsSpan(offset + 4, length).ToArray());
            offset += 4 + length;
        }

        return fields;
    }

    [Test]
    public void ParseCheck_WhenTheSameVersionCarriesAnotherContent_ShouldBeToUpdate()
    {
        var current = NodeScriptVersion.Of(1, 2, 0);
        var other = NodeSshRules.ParseCheck("wilco-maint 1.2.0 pve1\nscript=0123456789abcdef\n", current, "fedcba9876543210");
        var same = NodeSshRules.ParseCheck("wilco-maint 1.2.0 pve1\nscript=fedcba9876543210\n", current, "fedcba9876543210");
        var older = NodeSshRules.ParseCheck("wilco-maint 1.1.0 pve1\nscript=0123456789abcdef\n", current, "fedcba9876543210");
        var unsaid = NodeSshRules.ParseCheck("wilco-maint 1.2.0 pve1\n", current, "fedcba9876543210");

        Assert.Multiple(() =>
        {
            Assert.That(other?.Version, Is.EqualTo(NodeScriptVersion.Stale));
            Assert.That(NodeSshRules.ScriptState(other?.Version, current, NodeSshRules.SelfUpdateSince), Is.EqualTo(NodeSshScriptState.SelfUpdate), "à mettre à jour par la clé");
            Assert.That(same, Is.EqualTo(new NodeSshCheck(current, "pve1", "fedcba9876543210")));
            Assert.That(older?.Version, Is.EqualTo(NodeScriptVersion.Of(1, 1, 0)), "plus ancienne : la version suffit");
            Assert.That(unsaid, Is.EqualTo(new NodeSshCheck(current, "pve1")), "script qui ne donne pas d'empreinte : sa version");
        });
    }

    [Test]
    public void NodeScript_WhenBuilt_ShouldAnswerItsContentHashToCheck()
    {
        var script = NodeSshRules.NodeScript();

        Assert.Multiple(() =>
        {
            Assert.That(NodeSshRules.ScriptHash, Does.Match("^[0-9a-f]{16}$"));
            Assert.That(script, Does.Contain($"\ncontent={NodeSshRules.ScriptHash}\n"));
            Assert.That(script, Does.Contain("echo \"script=$content\"").And.Not.Contain("@SCRIPTHASH@"));
        });
    }
}
