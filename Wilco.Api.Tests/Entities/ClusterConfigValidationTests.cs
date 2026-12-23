using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Cluster configuration: Proxmox calendar of a scheduled backup, HA group or rule, scheduled backup, datacenter
///     options (ProxmoxValidator), and pure core ClusterConfigRules (nodes in Proxmox format, MB/s ⇄ KiB/s, node networks).
/// </summary>
[TestFixture]
public sealed class ClusterConfigValidationTests
{
    /// <summary>"1,5" MB/s was read as 15 (comma taken for a thousands separator).</summary>
    [Test]
    public void TryParseLimit_WhenACommaIsTheDecimalSeparator_ShouldReadOneAndAHalf()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ClusterConfigRules.TryParseLimit("1,5"), Is.EqualTo(1.5m));
            Assert.That(ClusterConfigRules.TryParseLimit(" 1.5 "), Is.EqualTo(1.5m));
            Assert.That(ClusterConfigRules.ValidLimitText("1,5"), Is.True);
            Assert.That(ClusterConfigRules.ValidLimitText("-5"), Is.False);
        });
    }

    private static readonly string[] BackupSchedule_WhenProxmoxCalendarEvent_ShouldBeAcceptedCases =
    [
        "21:00",
        "mon..fri 02:30",
        "sat 03:00",
        "mon,wed,fri 01:00",
        "daily",
        "weekly",
        "*/30",
        "8..17:0/15",
        "*-*-01 02:00",
        "2026-10-16 22:00:00",
        "sun",
    ];

    [TestCase("")]
    [TestCase(null)]
    [TestCase("abc")]
    [TestCase("-1")]
    [TestCase("1001")]
    [TestCase("1.5")]
    public void HaPriorityText_WhenTheTextIsUnreadableOrOutOfRange_ShouldBeRefused(string? text) =>
        Assert.That(ProxmoxValidator.HaPriorityText(text), Is.EqualTo(Messages.Validation_HaRulePriority), "une priorité illisible devenait 0, valide");

    [TestCase(null, 3, 3, true)]
    [TestCase("basic", 3, 3, true)]
    [TestCase("static", 3, 3, false)]
    [TestCase("dynamic", 3, 3, false)]
    [TestCase("basic", 0, 3, false)]
    [TestCase("basic", 3, 1, false)]
    public void AdvisesStaticCrs_WhenTheClusterPlacesBasicWithHa_ShouldAdviseStaticOnly(string? crsHa, int haResources, int onlineNodes, bool advised) =>
        Assert.That(ClusterOptionsRules.AdvisesStaticCrs(crsHa, haResources, onlineNodes), Is.EqualTo(advised));

    [TestCase("0")]
    [TestCase("1")]
    [TestCase("1000")]
    public void HaPriorityText_WhenTheTextIsANumberInRange_ShouldBeAccepted(string text) =>
        Assert.That(ProxmoxValidator.HaPriorityText(text), Is.Null);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("BackupJob_WhenInvalid_ShouldSayWhy", BackupJob_WhenInvalid_ShouldSayWhy),
            ("BackupSchedule_WhenProxmoxCalendarEvent_ShouldBeAccepted", BackupSchedule_WhenProxmoxCalendarEvent_ShouldBeAccepted),
            ("BackupSchedule_WhenNotACalendarEvent_ShouldBeRefused", BackupSchedule_WhenNotACalendarEvent_ShouldBeRefused),
            ("ClusterOptions_WhenInvalid_ShouldSayWhy", ClusterOptions_WhenInvalid_ShouldSayWhy),
            ("ClusterOptions_WhenFieldOutOfBounds_ShouldGiveItsTypedMessage", ClusterOptions_WhenFieldOutOfBounds_ShouldGiveItsTypedMessage),
            ("ClusterOptionsForm_WhenGroupEdited_ShouldSendOnlyChangedKeysAndDeleteDefaults", ClusterOptionsForm_WhenGroupEdited_ShouldSendOnlyChangedKeysAndDeleteDefaults),
            ("ClusterOptionsChangedSince_WhenOnlyAnUnmanagedCrsKeyChanged_ShouldSayChanged", ClusterOptionsChangedSince_WhenOnlyAnUnmanagedCrsKeyChanged_ShouldSayChanged),
            ("ClusterOptionsFormat_ShouldWriteEachPropertyString", ClusterOptionsFormat_ShouldWriteEachPropertyString),
            ("ClusterOptionsDiffers_WhenExplicitDefault_ShouldCountAsDefault", ClusterOptionsDiffers_WhenExplicitDefault_ShouldCountAsDefault),
            ("HaRule_WhenInvalid_ShouldSayWhy", HaRule_WhenInvalid_ShouldSayWhy),
            ("ToKibAndBack_ShouldConvertMegabytesPerSecond", ToKibAndBack_ShouldConvertMegabytesPerSecond),
            ("ToKib_WhenShownValueUnchanged_ShouldKeepTheLimitRead", ToKib_WhenShownValueUnchanged_ShouldKeepTheLimitRead),
            ("ValidLimitText_WhenNotAPositiveRate_ShouldBeRefused", ValidLimitText_WhenNotAPositiveRate_ShouldBeRefused),
            ("HaRule_WhenPve9_ShouldRequireHaResources", HaRule_WhenPve9_ShouldRequireHaResources),
            ("NodesText_ShouldWriteMostPreferredFirstAndOmitZero", NodesText_ShouldWriteMostPreferredFirstAndOmitZero),
            ("HaRule_WhenGroupIsValid_ShouldBeAccepted", HaRule_WhenGroupIsValid_ShouldBeAccepted),
            ("CommonNetworks_ShouldKeepNetworksPresentOnEveryNode", CommonNetworks_ShouldKeepNetworksPresentOnEveryNode),
            ("NodesWithout_ShouldListNodesMissingTheNetwork", NodesWithout_ShouldListNodesMissingTheNetwork),
            ("BackupJob_WhenValid_ShouldBeAccepted", BackupJob_WhenValid_ShouldBeAccepted));

        void BackupJob_WhenInvalid_ShouldSayWhy()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ProxmoxValidator.BackupJob(Job() with { Id = "" }, isCreate: true), Is.Not.Null, "nom manquant à la création");
                Assert.That(ProxmoxValidator.BackupJob(Job() with { Id = "" }, isCreate: false), Is.Null, "nom ignoré à la modification");
                Assert.That(ProxmoxValidator.BackupJob(Job() with { Schedule = "chaque soir" }, true), Is.Not.Null, "horaire");
                Assert.That(ProxmoxValidator.BackupJob(Job() with { Mode = "hot" }, true), Is.Not.Null, "mode");
                Assert.That(ProxmoxValidator.BackupJob(Job() with { VmIds = [] }, true), Is.Not.Null, "aucune VM cochée");
                Assert.That(ProxmoxValidator.BackupJob(Job() with { Selection = BackupSelection.Pool }, true), Is.Not.Null, "pool manquant");
                Assert.That(ProxmoxValidator.BackupJob(Job() with { KeepDaily = 0 }, true), Is.Not.Null, "rétention nulle");
                Assert.That(ProxmoxValidator.BackupJob(Job() with { Comment = "a\nb" }, true), Is.Not.Null, "commentaire sur deux lignes");
            });
        }

        void BackupSchedule_WhenProxmoxCalendarEvent_ShouldBeAccepted()
        {
            var fautes = new List<string>();
            foreach (var schedule in BackupSchedule_WhenProxmoxCalendarEvent_ShouldBeAcceptedCases)
            {
                try { Check(schedule); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({schedule}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string schedule)
            {
                Assert.That(ProxmoxValidator.BackupSchedule(schedule), Is.Null);
            }
        }

        void BackupSchedule_WhenNotACalendarEvent_ShouldBeRefused()
        {
            var fautes = new List<string>();
            foreach (var schedule in BackupSchedule_WhenNotACalendarEvent_ShouldBeRefusedCases)
            {
                try { Check(schedule); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({schedule}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string schedule)
            {
                Assert.That(ProxmoxValidator.BackupSchedule(schedule), Is.EqualTo("Horaire invalide (ex. 21:00, mon..fri 02:30, sat 03:00)."));
            }
        }

        void ClusterOptions_WhenInvalid_ShouldSayWhy()
        {
            var migration = ClusterOptionsGroup.Migration;
            var bandwidth = ClusterOptionsGroup.Bandwidth;
            var all = new ClusterOptionsValues
            {
                HaShutdownPolicy = "migrate", CrsHa = "static", CrsRebalanceOnStart = true, Fencing = "watchdog", TagShape = "dense", TagOrdering = "config",
                RegisteredTags = ["prod", "sql"], UserTagAllow = "existing", TagColorMap = "prod:FF0000;sql:00FF00:000000", EmailFrom = "proxmox@lyon.example.com",
                MacPrefix = "02:00", MaxWorkers = 8, NextIdLower = 1000, NextIdUpper = 2000
            };
            Assert.Multiple(() =>
            {
                Assert.That(ProxmoxValidator.ClusterOptions(new ClusterOptionsValues { MigrationType = "secure", MigrationNetwork = "10.0.199.0/24" }, migration), Is.Null);
                Assert.That(ProxmoxValidator.ClusterOptions(new ClusterOptionsValues { MigrationType = "fast" }, migration), Is.Not.Null, "type");
                Assert.That(ProxmoxValidator.ClusterOptions(new ClusterOptionsValues { MigrationNetwork = "10.0.199.1" }, migration), Is.Not.Null, "adresse sans masque");
                Assert.That(ProxmoxValidator.ClusterOptions(new ClusterOptionsValues { BwMigration = 0 }, bandwidth), Is.Not.Null, "débit nul");
                Assert.That(ProxmoxValidator.ClusterOptions(new ClusterOptionsValues { BwMigration = ProxmoxValidator.MaxBwlimitKib + 1 }, bandwidth), Is.Not.Null,
                    "débit trop haut");
                Assert.That(ProxmoxValidator.ClusterOptions(new ClusterOptionsValues { HaShutdownPolicy = "reboot" }, ClusterOptionsGroup.Ha), Is.Not.Null, "politique HA");
                Assert.That(ProxmoxValidator.ClusterOptions(new ClusterOptionsValues { Fencing = "none" }, ClusterOptionsGroup.Ha), Is.Not.Null, "fencing");
                Assert.That(ProxmoxValidator.ClusterOptions(new ClusterOptionsValues { TagShape = "square" }, ClusterOptionsGroup.Tags), Is.Not.Null, "forme");
                Assert.That(ProxmoxValidator.ClusterOptions(new ClusterOptionsValues { RegisteredTags = ["prod", "Prod"] }, ClusterOptionsGroup.Tags), Is.Not.Null, "doublon");
                Assert.That(ProxmoxValidator.ClusterOptions(new ClusterOptionsValues { RegisteredTags = ["a b"] }, ClusterOptionsGroup.Tags), Is.Not.Null, "étiquette");
                Assert.That(ProxmoxValidator.ClusterOptions(new ClusterOptionsValues { Console = "vnc" }, ClusterOptionsGroup.Console), Is.Not.Null, "console");
                Assert.That(ProxmoxValidator.ClusterOptions(new ClusterOptionsValues { Keyboard = "azerty" }, ClusterOptionsGroup.Console), Is.Not.Null, "clavier");
                Assert.That(ProxmoxValidator.ClusterOptions(new ClusterOptionsValues { MacPrefix = "BD:24:11", Keyboard = "fr" }, ClusterOptionsGroup.Console), Is.Null,
                    "un champ d'un autre groupe ne bloque pas");
                Assert.That(ClusterOptionsRules.Groups.Select(g => ProxmoxValidator.ClusterOptions(all, g)), Has.All.Null, "tout valide");
            });
        }

        void ClusterOptions_WhenFieldOutOfBounds_ShouldGiveItsTypedMessage()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ProxmoxValidator.MacPrefix("BD:24:11"), Is.EqualTo(Messages.Validation_MacPrefix), "premier octet impair");
                Assert.That(ProxmoxValidator.MacPrefix("BC:24:11"), Is.Null);
                Assert.That(ProxmoxValidator.MacPrefix("bc:24"), Is.Null, "casse et 2 octets");
                Assert.That(ProxmoxValidator.MacPrefix("BC:24:11:22"), Is.Not.Null, "4 octets");
                Assert.That(ProxmoxValidator.NextIdLower(50), Is.EqualTo(Messages.Validation_NextIdLower));
                Assert.That(ProxmoxValidator.NextIdLower(100), Is.Null);
                Assert.That(ProxmoxValidator.NextIdUpper(1_000_000_001, null), Is.EqualTo(Messages.Validation_NextIdUpper));
                Assert.That(ProxmoxValidator.NextIdUpper(500, 500), Is.EqualTo(Messages.Validation_NextIdUpper), "pas au-dessus du premier");
                Assert.That(ProxmoxValidator.NextIdUpper(1_000_000_000, 100), Is.Null);
                Assert.That(ProxmoxValidator.EmailFrom("proxmox@"), Is.EqualTo(Messages.Validation_EmailFrom));
                Assert.That(ProxmoxValidator.EmailFrom(""), Is.Null, "vide : défaut");
                Assert.That(ProxmoxValidator.MaxWorkers(0), Is.EqualTo(Messages.Validation_MaxWorkers));
                Assert.That(ProxmoxValidator.Bwlimit(-5), Is.EqualTo(Messages.Validation_Bwlimit));
                Assert.That(ClusterConfigRules.ValidLimitText("-5"), Is.False, "« -5 » refusé à la frappe");
                Assert.That(ProxmoxValidator.ClusterNotes(new string('a', ProxmoxValidator.MaxClusterNotesLength + 1)), Is.EqualTo(Messages.Validation_ClusterNotes));
            });
        }

        void ClusterOptionsChangedSince_WhenOnlyAnUnmanagedCrsKeyChanged_ShouldSayChanged()
        {
            var seen = new ClusterOptionsValues { CrsHa = "static", CrsOther = "ha-auto-rebalance=1,ha-auto-rebalance-threshold=30" };

            Assert.Multiple(() =>
            {
                Assert.That(ClusterOptionsRules.ChangedSince(seen, seen with { CrsOther = "ha-auto-rebalance=1,ha-auto-rebalance-threshold=50" }, ClusterOptionsGroup.Ha), Is.True);
                Assert.That(ClusterOptionsRules.ChangedSince(seen, seen with { }, ClusterOptionsGroup.Ha), Is.False);
            });
        }

        void ClusterOptionsForm_WhenGroupEdited_ShouldSendOnlyChangedKeysAndDeleteDefaults()
        {
            var read = new ClusterOptionsValues { MigrationType = "insecure", BwMigration = 204_800, BwRestore = 153_600, HaShutdownPolicy = "migrate", Keyboard = "fr" };
            var bandwidth = Form(ClusterOptionsRules.Form(read, read with { BwRestore = 122_880, Keyboard = "de" }, ClusterOptionsGroup.Bandwidth));
            var reset = Form(ClusterOptionsRules.Form(read, read with { MigrationType = null }, ClusterOptionsGroup.Migration));
            var ha = Form(ClusterOptionsRules.Form(read, read with { HaShutdownPolicy = null, CrsRebalanceOnStart = true }, ClusterOptionsGroup.Ha));

            Assert.Multiple(() =>
            {
                Assert.That(bandwidth, Is.EqualTo(new Dictionary<string, string?> { ["bwlimit"] = "migration=204800,restore=122880" }),
                    "seule la clé du groupe, le clavier (autre groupe) ignoré");
                Assert.That(reset, Is.EqualTo(new Dictionary<string, string?> { ["delete"] = "migration" }), "défaut : retirée");
                Assert.That(ha, Is.EqualTo(new Dictionary<string, string?> { ["crs"] = "ha-rebalance-on-start=1", ["delete"] = "ha" }));
                Assert.That(ClusterOptionsRules.Form(read, read, ClusterOptionsGroup.Misc), Is.Empty, "rien de changé : rien n'est envoyé");
                Assert.That(ClusterOptionsRules.Changed(read, read with { NextIdLower = 1000 }, ClusterOptionsGroup.NextId), Is.True);
            });

            static Dictionary<string, string?> Form(List<KeyValuePair<string, string?>> form) => form.ToDictionary(p => p.Key, p => p.Value);
        }

        void ClusterOptionsFormat_ShouldWriteEachPropertyString()
        {
            var formatted = ClusterOptionsRules.Format(new ClusterOptionsValues
            {
                MigrationNetwork = "10.0.199.7/24", BwClone = 1024, BwMigration = 102_400, CrsHa = "static", NextIdLower = 1000, TagShape = "dense",
                TagCaseSensitive = true, TagColorMap = "prod:FF0000", RegisteredTags = ["prod", "sql"], UserTagAllow = "list", UserTagAllowList = ["web"], MaxWorkers = 8,
                Description = "Cluster de production\n"
            });

            Assert.Multiple(() =>
            {
                Assert.That(formatted["migration"], Is.EqualTo("type=secure,network=10.0.199.0/24"), "réseau ramené à son adresse, type par défaut");
                Assert.That(formatted["bwlimit"], Is.EqualTo("clone=1024,migration=102400"));
                Assert.That(formatted["crs"], Is.EqualTo("ha=static"));
                Assert.That(formatted["next-id"], Is.EqualTo("lower=1000"));
                Assert.That(formatted["tag-style"], Is.EqualTo("case-sensitive=1,color-map=prod:FF0000,shape=dense"));
                Assert.That(formatted["registered-tags"], Is.EqualTo("prod;sql"));
                Assert.That(formatted["user-tag-access"], Is.EqualTo("user-allow=list,user-allow-list=web"));
                Assert.That(formatted["max_workers"], Is.EqualTo("8"));
                Assert.That(formatted["description"], Is.EqualTo("Cluster de production"));
                Assert.That((formatted["ha"], formatted["fencing"], formatted["console"]), Is.EqualTo(((string?)null, (string?)null, (string?)null)), "absentes");
            });
        }

        void ClusterOptionsDiffers_WhenExplicitDefault_ShouldCountAsDefault()
        {
            var explicitDefaults = new ClusterOptionsValues
            {
                MigrationType = "secure", HaShutdownPolicy = "conditional", Fencing = "watchdog", NextIdLower = 100, NextIdUpper = 1_000_000, TagShape = "circle",
                MacPrefix = "bc:24:11", MaxWorkers = 4, CrsRebalanceOnStart = false
            };

            Assert.Multiple(() =>
            {
                Assert.That(ClusterOptionsRules.Groups.Where(g => ClusterOptionsRules.Differs(explicitDefaults, g)), Is.Empty);
                Assert.That(ClusterOptionsRules.Differs(new ClusterOptionsValues { BwRestore = 1024 }, ClusterOptionsGroup.Bandwidth), Is.True);
                Assert.That(ClusterOptionsRules.Differs(new ClusterOptionsValues { RegisteredTags = ["prod"] }, ClusterOptionsGroup.Tags), Is.True);
            });
        }

        void HaRule_WhenInvalid_ShouldSayWhy()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ProxmoxValidator.HaRule(Rule("1abc"), false), Is.Not.Null, "nom commençant par un chiffre");
                Assert.That(ProxmoxValidator.HaRule(Rule() with { Nodes = [] }, false), Is.Not.Null, "aucun nœud");
                Assert.That(ProxmoxValidator.HaRule(Rule(priority: 1001), false), Is.Not.Null, "priorité hors limites");
                Assert.That(ProxmoxValidator.HaRule(Rule() with { Nodes = [new("pve1", 1), new("pve1", 2)] }, false), Is.Not.Null, "nœud en double");
                Assert.That(ProxmoxValidator.HaRule(Rule(), false, ["pve1"]), Does.Contain("pve2"), "nœud inconnu du cluster");
                // A choice not made yet (no VM, no node) is only shown once the area has been touched; a real mistake, always.
                Assert.That(ProxmoxValidator.IsHaChoicePending(ProxmoxValidator.HaRule(Rule(), true), vms: true), Is.True, "aucune VM : choix en attente");
                Assert.That(ProxmoxValidator.IsHaChoicePending(ProxmoxValidator.HaRule(Rule() with { Nodes = [] }, false), vms: false), Is.True, "aucun nœud : choix en attente");
                Assert.That(ProxmoxValidator.IsHaChoicePending(ProxmoxValidator.HaRule(Rule(priority: 1001), false), vms: false), Is.False, "priorité hors limites : faute");
            });
        }

        void ToKibAndBack_ShouldConvertMegabytesPerSecond()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClusterConfigRules.ToKib(100m), Is.EqualTo(102_400));
                Assert.That(ClusterConfigRules.ToKib(null), Is.Null);
                Assert.That(ClusterConfigRules.ToKib(0m), Is.Null);
                Assert.That(ClusterConfigRules.ToMegabytes(102_400), Is.EqualTo(100m));
                Assert.That(ClusterConfigRules.ToMegabytes(1536), Is.EqualTo(1.5m));
            });
        }

        void ToKib_WhenShownValueUnchanged_ShouldKeepTheLimitRead()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClusterConfigRules.ToKib(ClusterConfigRules.ToMegabytes(1000), 1000), Is.EqualTo(1000), "1000 KiB/s affichés 1,0 : pas réécrits 1024");
                Assert.That(ClusterConfigRules.ToKib(ClusterConfigRules.ToMegabytes(50), 50), Is.EqualTo(50), "50 KiB/s affichés 0,0 : pas effacés");
                Assert.That(ClusterConfigRules.ToKib(2m, 1000), Is.EqualTo(2048), "saisie changée : convertie");
                Assert.That(ClusterConfigRules.ToKib(null, 1000), Is.Null, "champ vidé : sans limite");
                Assert.That(ClusterConfigRules.ToKib(null, null), Is.Null);
            });
        }

        void ValidLimitText_WhenNotAPositiveRate_ShouldBeRefused()
        {
            Assert.Multiple(() =>
            {
                foreach (var ok in new[] { "", "  ", "100", "1.5", "10240" })
                    Assert.That(ClusterConfigRules.ValidLimitText(ok), Is.True, ok);
                foreach (var bad in new[] { "-5", "0", "abc", "99999999999999", "10241" })
                    Assert.That(ClusterConfigRules.ValidLimitText(bad), Is.False, bad);
            });
        }

        void HaRule_WhenPve9_ShouldRequireHaResources()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ProxmoxValidator.HaRule(Rule(), usesRules: true), Is.Not.Null, "règle sans VM");
                Assert.That(ProxmoxValidator.HaRule(Rule("prod", 2, "vm:101", "ct:200"), usesRules: true), Is.Null);
                Assert.That(ProxmoxValidator.HaRule(Rule("prod", 2, "101"), usesRules: true), Is.Not.Null, "ressource sans type");
            });
        }

        void NodesText_ShouldWriteMostPreferredFirstAndOmitZero() =>
            Assert.That(ClusterConfigRules.NodesText([new HaNodePriorityDto("pve2", 1), new HaNodePriorityDto("pve3", 0), new HaNodePriorityDto("pve1", 2)]),
                Is.EqualTo("pve1:2,pve2:1,pve3"));

        void HaRule_WhenGroupIsValid_ShouldBeAccepted() =>
            Assert.That(ProxmoxValidator.HaRule(Rule(), usesRules: false, ["pve1", "pve2", "pve3"]), Is.Null);

        void CommonNetworks_ShouldKeepNetworksPresentOnEveryNode() =>
            Assert.That(ClusterConfigRules.CommonNetworks(_Addresses), Is.EqualTo(new[] { "10.0.100.0/24" }));

        void NodesWithout_ShouldListNodesMissingTheNetwork() =>
            Assert.That(ClusterConfigRules.NodesWithout("10.0.199.0/24", _Addresses), Is.EqualTo(new[] { "pve3" }));

        void BackupJob_WhenValid_ShouldBeAccepted() => Assert.That(ProxmoxValidator.BackupJob(Job(), isCreate: true), Is.Null);
    }

    private static readonly string[] BackupSchedule_WhenNotACalendarEvent_ShouldBeRefusedCases =
    [
        "",
        "25:00",
        "21:60",
        "tous les soirs",
        "mon..fri 02:30 extra trop",
        "*-13-01 02:00",
        "21h00",
    ];

    private static HaRuleRequest Rule(string name = "prod", int priority = 2, params string[] resources) => new()
    {
        Name = name, Nodes = [new HaNodePriorityDto("pve1", priority), new HaNodePriorityDto("pve2", 1)], Resources = resources
    };

    private static BackupJobRequest Job() => new()
    {
        Id = "sauvegarde-nuit", Schedule = "21:00", Storage = "pbs", Mode = "snapshot", Compress = "zstd", Selection = BackupSelection.VmIds, VmIds = [101, 102]
    };

    private static readonly Dictionary<string, IReadOnlyList<string>> _Addresses = new()
    {
        ["pve1"] = ["10.0.100.11/24", "10.0.199.11/24"],
        ["pve2"] = ["10.0.100.12/24", "10.0.199.12/24", "10.9.0.12/24"],
        ["pve3"] = ["10.0.100.13/24"]
    };
}
