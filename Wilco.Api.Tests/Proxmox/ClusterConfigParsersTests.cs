using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Reading of the scheduled backups and datacenter options, forms written to Proxmox (HA, backups, options).</summary>
[TestFixture]
public sealed class ClusterConfigParsersTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("BackupJob_WhenAdvancedSettingsAreSet_ShouldReadThem", BackupJob_WhenAdvancedSettingsAreSet_ShouldReadThem),
            ("BackupJobForm_WhenProxmoxMailIsDropped_ShouldDeleteMailtoAndMailnotification", BackupJobForm_WhenProxmoxMailIsDropped_ShouldDeleteMailtoAndMailnotification),
            ("BackupJobForm_WhenAdvancedSettingsAreCleared_ShouldDeleteThem", BackupJobForm_WhenAdvancedSettingsAreCleared_ShouldDeleteThem),
            ("WithUntouched_WhenACallerLeavesAdvancedSettingsNull_ShouldKeepTheReadValues", WithUntouched_WhenACallerLeavesAdvancedSettingsNull_ShouldKeepTheReadValues),
            ("SendsProxmoxMail_ShouldFollowTheNotificationMode", SendsProxmoxMail_ShouldFollowTheNotificationMode),
            ("Options_WhenProxyReplicationAndAutoRebalanceAreSet_ShouldReadThem", Options_WhenProxyReplicationAndAutoRebalanceAreSet_ShouldReadThem),
            ("OptionsForm_WhenAutoRebalanceIsTurnedOnOrOff_ShouldWriteTheWholeCrsBody", OptionsForm_WhenAutoRebalanceIsTurnedOnOrOff_ShouldWriteTheWholeCrsBody),
            ("OptionsForm_WhenReplicationNetworkAndProxyChange_ShouldWriteOnlyThoseKeys", OptionsForm_WhenReplicationNetworkAndProxyChange_ShouldWriteOnlyThoseKeys),
            ("HaForms_ShouldWriteGroupOrRule", HaForms_ShouldWriteGroupOrRule),
            ("BackupJobForm_WhenModeAndCompressionAreNotChosen_ShouldLeaveThoseOfTheNode", BackupJobForm_WhenModeAndCompressionAreNotChosen_ShouldLeaveThoseOfTheNode),
            ("BackupJobForm_WhenUpdatedToAll_ShouldDeleteWhatIsNoLongerUsed", BackupJobForm_WhenUpdatedToAll_ShouldDeleteWhatIsNoLongerUsed),
            ("Changes_WhenHaRuleAndOptionsEdited_ShouldCompareWithWhatWasRead", Changes_WhenHaRuleAndOptionsEdited_ShouldCompareWithWhatWasRead),
            ("BackupJob_WhenListWithPruneString_ShouldReadEverything", BackupJob_WhenListWithPruneString_ShouldReadEverything),
            ("BackupJobForm_WhenGuestsAreAddedToAJob_ShouldKeepItsFleecingAndCompression", BackupJobForm_WhenGuestsAreAddedToAJob_ShouldKeepItsFleecingAndCompression),
            ("BackupJob_WhenFleecingIsSet_ShouldReadItsStorageAndWriteItBack", BackupJob_WhenFleecingIsSet_ShouldReadItsStorageAndWriteItBack),
            ("BackupJobForm_WhenCreated_ShouldNeverDelete", BackupJobForm_WhenCreated_ShouldNeverDelete),
            ("BackupJobForm_WhenEditedJobHasHourlyOrYearlyRetention_ShouldKeepIt", BackupJobForm_WhenEditedJobHasHourlyOrYearlyRetention_ShouldKeepIt),
            ("BackupJob_WhenAllWithPruneObjectAndDisabled_ShouldReadSelectionAndRetention", BackupJob_WhenAllWithPruneObjectAndDisabled_ShouldReadSelectionAndRetention),
            ("Options_WhenStringOrObject_ShouldReadMigrationAndLimits", Options_WhenStringOrObject_ShouldReadMigrationAndLimits),
            ("Options_WhenPve9Objects_ShouldReadEveryGroup", Options_WhenPve9Objects_ShouldReadEveryGroup),
            ("OptionsForm_WhenCrsHasAutoRebalanceKeys_ShouldSendThemBackUnchanged", OptionsForm_WhenCrsHasAutoRebalanceKeys_ShouldSendThemBackUnchanged),
            ("OptionsForm_WhenCrsHasAnUnknownFutureKey_ShouldKeepIt", OptionsForm_WhenCrsHasAnUnknownFutureKey_ShouldKeepIt),
            ("OptionsForm_WhenOtherPropertyStringsHaveAllTheirKeys_ShouldKeepThemOnAnotherChange", OptionsForm_WhenOtherPropertyStringsHaveAllTheirKeys_ShouldKeepThemOnAnotherChange),
            ("BackupJobForm_WhenEditedJobKeepsAll_ShouldKeepItOnlyWithoutCount", BackupJobForm_WhenEditedJobKeepsAll_ShouldKeepItOnlyWithoutCount),
            ("BackupJob_WhenOldStarttimeAndDow_ShouldKeepTheDays", BackupJob_WhenOldStarttimeAndDow_ShouldKeepTheDays),
            ("Changes_WhenBackupJobEdited_ShouldListEachValueBeforeAndAfter", Changes_WhenBackupJobEdited_ShouldListEachValueBeforeAndAfter));

        void HaForms_ShouldWriteGroupOrRule()
        {
            var request = new HaRuleRequest
            {
                Name = "prod", Nodes = [new HaNodePriorityDto("pve1", 2), new HaNodePriorityDto("pve2", 1)], Strict = true, Failback = false, Resources = ["vm:101"]
            };

            var group = Form(ClusterConfigParsers.HaGroupForm(request, isCreate: true));
            var rule = Form(ClusterConfigParsers.HaRuleForm(request, isCreate: false));

            Assert.Multiple(() =>
            {
                Assert.That(group, Is.EquivalentTo(new Dictionary<string, string?>
                {
                    ["group"] = "prod", ["nodes"] = "pve1:2,pve2:1", ["restricted"] = "1", ["nofailback"] = "1"
                }));
                Assert.That(rule, Is.EquivalentTo(new Dictionary<string, string?>
                {
                    ["type"] = "node-affinity", ["nodes"] = "pve1:2,pve2:1", ["strict"] = "1", ["resources"] = "vm:101", ["disable"] = "0",
                    ["delete"] = "comment"
                }), "modification : sans le nom, « type » exigé par Proxmox");
            });
        }

        void BackupJobForm_WhenModeAndCompressionAreNotChosen_ShouldLeaveThoseOfTheNode()
        {
            // Empty ones: not written (node's vzdump.conf), removed on modification if they were set; chosen ones: written as is.
            var request = new BackupJobRequest { Id = "nuit", Schedule = "21:00", Storage = "pbs", Mode = "", Compress = "", Selection = BackupSelection.All };

            var created = Form(ClusterConfigParsers.BackupJobForm(request, isCreate: true));
            var updated = Form(ClusterConfigParsers.BackupJobForm(request, isCreate: false));
            var chosen = Form(ClusterConfigParsers.BackupJobForm(request with { Mode = "stop", Compress = "zstd" }, isCreate: false));
            var read = ClusterConfigParsers.BackupJob(Json("""{"id":"nuit","all":1,"storage":"pbs","schedule":"21:00"}"""));

            Assert.Multiple(() =>
            {
                Assert.That(created.ContainsKey("mode") || created.ContainsKey("compress"), Is.False);
                Assert.That(updated.ContainsKey("mode") || updated.ContainsKey("compress"), Is.False);
                Assert.That(updated["delete"], Does.Contain("mode").And.Contain("compress"));
                Assert.That((chosen["mode"], chosen["compress"]), Is.EqualTo(("stop", "zstd")));
                Assert.That((read.Mode, read.Compress), Is.EqualTo(((string?)null, (string?)null)), "absents à la lecture : ceux du nœud");
                Assert.That(ProxmoxValidator.BackupJob(request, isCreate: true), Is.Null, "vides acceptés");
            });
        }

        void BackupJobForm_WhenUpdatedToAll_ShouldDeleteWhatIsNoLongerUsed()
        {
            var form = Form(ClusterConfigParsers.BackupJobForm(new BackupJobRequest
            {
                Id = "nuit", Schedule = " 21:00 ", Storage = "pbs", Mode = "snapshot", Compress = "zstd", Selection = BackupSelection.All, Excluded = [110, 105],
                KeepLast = 3
            }, isCreate: false));

            Assert.Multiple(() =>
            {
                Assert.That(form.ContainsKey("id"), Is.False, "l'identifiant est dans l'adresse");
                Assert.That(form["schedule"], Is.EqualTo("21:00"));
                Assert.That(form["all"], Is.EqualTo("1"));
                Assert.That(form["exclude"], Is.EqualTo("105,110"));
                Assert.That(form["prune-backups"], Is.EqualTo("keep-last=3"));
                Assert.That(form["delete"], Is.EqualTo("vmid,pool,node,notes-template,comment,fleecing"));
            });
        }

        void Changes_WhenHaRuleAndOptionsEdited_ShouldCompareWithWhatWasRead()
        {
            var rule = ClusterConfigParsers.Request(new HaPlacementDto
            {
                Name = "prod", Kind = "node-affinity", Nodes = [new("pve1", 2), new("pve2", 1)], Restricted = false, Resources = ["vm:101"]
            });
            var options = new ClusterOptionsValues { BwMigration = 1024 };

            Assert.Multiple(() =>
            {
                Assert.That(ClusterConfigParsers.Changes(ClusterConfigParsers.HaRuleForm(rule, isCreate: false),
                    ClusterConfigParsers.HaRuleForm(rule with { Strict = true }, isCreate: false)), Is.EqualTo("strict : 0 → 1"));
                Assert.That(ClusterConfigParsers.Changes(ClusterOptionsRules.GroupForm(options, ClusterOptionsGroup.Bandwidth),
                    ClusterOptionsRules.GroupForm(options with { BwMigration = 2048 }, ClusterOptionsGroup.Bandwidth)), Is.EqualTo("bwlimit : migration=1024 → migration=2048"));
                Assert.That(ClusterConfigParsers.Changes(ClusterOptionsRules.GroupForm(options, ClusterOptionsGroup.Migration),
                    ClusterOptionsRules.GroupForm(options with { MigrationNetwork = "10.0.199.0/24" }, ClusterOptionsGroup.Migration)),
                    Is.EqualTo("migration : — → type=secure,network=10.0.199.0/24"));
                Assert.That(ClusterConfigParsers.Changes(ClusterOptionsRules.GroupForm(options, ClusterOptionsGroup.Misc), ClusterOptionsRules.GroupForm(options, ClusterOptionsGroup.Misc)), Is.Empty);
            });
        }

        void BackupJob_WhenListWithPruneString_ShouldReadEverything()
        {
            var job = ClusterConfigParsers.BackupJob(Json("""
                {"id":"nuit","enabled":1,"schedule":"21:00","storage":"pbs","mode":"snapshot","vmid":"101,102","prune-backups":"keep-last=3,keep-daily=7",
                 "notes-template":"{{guestname}}","next-run":1792177200}
                """));

            Assert.Multiple(() =>
            {
                Assert.That(job.Id, Is.EqualTo("nuit"));
                Assert.That(job.Selection, Is.EqualTo(BackupSelection.VmIds));
                Assert.That(job.VmIds, Is.EqualTo(new[] { 101, 102 }));
                Assert.That((job.KeepLast, job.KeepDaily, job.KeepWeekly), Is.EqualTo((3, 7, (int?)null)));
                Assert.That(job.NextRun, Is.EqualTo(DateTimeOffset.FromUnixTimeSeconds(1792177200)));
            });
        }

        void BackupJobForm_WhenGuestsAreAddedToAJob_ShouldKeepItsFleecingAndCompression()
        {
            // "Add to" and "Enable" (VM page, uncovered VMs): the rest of the backup does not change, fleecing and compression included.
            var job = ClusterConfigParsers.BackupJob(Json("""{"id":"nuit","vmid":"101","storage":"pbs","schedule":"21:00","fleecing":"enabled=1,storage=local-lvm"}"""));

            var added = Form(ClusterConfigParsers.BackupJobForm(BackupCoverageRules.WithGuests(job, [105]), isCreate: false));
            var activated = Form(ClusterConfigParsers.BackupJobForm(BackupCoverageRules.Activated(job with { Enabled = false }), isCreate: false));

            Assert.Multiple(() =>
            {
                Assert.That(added["vmid"], Is.EqualTo("101,105"));
                Assert.That(added["fleecing"], Is.EqualTo("enabled=1,storage=local-lvm"));
                Assert.That(added.GetValueOrDefault("delete") ?? "", Does.Not.Contain("fleecing"));
                Assert.That(added.ContainsKey("compress") || added.ContainsKey("mode"), Is.False, "absents : ceux du nœud, jamais réécrits");
                Assert.That(activated["fleecing"], Is.EqualTo("enabled=1,storage=local-lvm"));
            });
        }

        void BackupJob_WhenFleecingIsSet_ShouldReadItsStorageAndWriteItBack()
        {
            var job = ClusterConfigParsers.BackupJob(Json("""{"id":"nuit","all":1,"fleecing":"enabled=1,storage=local-lvm"}"""));
            var without = ClusterConfigParsers.BackupJob(Json("""{"id":"nuit","all":1,"fleecing":"enabled=0"}"""));
            var form = Form(ClusterConfigParsers.BackupJobForm(ClusterConfigParsers.Request(job) with { Mode = "snapshot", Compress = "zstd" }, isCreate: false));
            var removed = Form(ClusterConfigParsers.BackupJobForm(ClusterConfigParsers.Request(without) with { Mode = "snapshot", Compress = "zstd" }, isCreate: false));

            Assert.Multiple(() =>
            {
                Assert.That(job.FleecingStorage, Is.EqualTo("local-lvm"));
                Assert.That(without.FleecingStorage, Is.Null);
                Assert.That(form["fleecing"], Is.EqualTo("enabled=1,storage=local-lvm"));
                Assert.That(removed["delete"], Does.Contain("fleecing"));
            });
        }

        void BackupJobForm_WhenCreated_ShouldNeverDelete()
        {
            var form = Form(ClusterConfigParsers.BackupJobForm(new BackupJobRequest
            {
                Id = "nuit", Schedule = "21:00", Storage = "pbs", Mode = "snapshot", Compress = "zstd", Selection = BackupSelection.Pool, Pool = "prod"
            }, isCreate: true));

            Assert.Multiple(() =>
            {
                Assert.That(form["id"], Is.EqualTo("nuit"));
                Assert.That(form["pool"], Is.EqualTo("prod"));
                Assert.That(form.ContainsKey("delete"), Is.False);
                Assert.That(form.ContainsKey("all"), Is.False);
            });
        }

        void BackupJobForm_WhenEditedJobHasHourlyOrYearlyRetention_ShouldKeepIt()
        {
            var job = ClusterConfigParsers.BackupJob(Json("""
                {"id":"nuit","schedule":"21:00","storage":"pbs","all":1,"compress":"1","prune-backups":"keep-hourly=24,keep-daily=7,keep-yearly=2"}
                """));

            var form = Form(ClusterConfigParsers.BackupJobForm(ClusterConfigParsers.Request(job) with { KeepDaily = 14 }, isCreate: false, job.OtherRetention));

            Assert.Multiple(() =>
            {
                Assert.That(job.Compress, Is.EqualTo("lzo"), "« 1 » : ancien nom de lzo");
                Assert.That(form["prune-backups"], Is.EqualTo("keep-hourly=24,keep-daily=14,keep-yearly=2"));
            });
        }

        void BackupJob_WhenAdvancedSettingsAreSet_ShouldReadThem()
        {
            var job = ClusterConfigParsers.BackupJob(Json("""
                {"id":"nuit","schedule":"21:00","storage":"pbs","all":1,"mailto":"ops@example.org","mailnotification":"always",
                 "notification-mode":"legacy-sendmail","bwlimit":51200,"repeat-missed":1,"prune-backups":"keep-hourly=12,keep-daily=7"}
                """));

            Assert.Multiple(() =>
            {
                Assert.That(job.MailTo, Is.EqualTo("ops@example.org"));
                Assert.That(job.NotificationMode, Is.EqualTo("legacy-sendmail"));
                Assert.That(job.BwLimitKib, Is.EqualTo(51200));
                Assert.That(job.RepeatMissed, Is.True);
                Assert.That(job.KeepHourly, Is.EqualTo(12));
                Assert.That(job.OtherRetention, Is.Null, "keep-hourly est montré par le formulaire");
            });
        }

        void BackupJobForm_WhenProxmoxMailIsDropped_ShouldDeleteMailtoAndMailnotification()
        {
            var job = ClusterConfigParsers.BackupJob(Json("""{"id":"nuit","schedule":"21:00","storage":"pbs","all":1,"mailto":"ops@example.org"}"""));

            var dropped = Form(ClusterConfigParsers.BackupJobForm(ClusterConfigParsers.Request(job) with { DropProxmoxMail = true }, isCreate: false));
            var kept = Form(ClusterConfigParsers.BackupJobForm(ClusterConfigParsers.Request(job), isCreate: false));

            Assert.Multiple(() =>
            {
                Assert.That(dropped["delete"]!.Split(','), Does.Contain("mailto").And.Contain("mailnotification"));
                Assert.That((kept.GetValueOrDefault("delete") ?? "").Split(','), Does.Not.Contain("mailto"), "jamais retiré en silence");
                Assert.That(kept.ContainsKey("mailto"), Is.False, "le formulaire ne réécrit pas l'adresse");
            });
        }

        void BackupJobForm_WhenAdvancedSettingsAreCleared_ShouldDeleteThem()
        {
            var request = new BackupJobRequest
            {
                Id = "nuit", Schedule = "21:00", Storage = "pbs", Selection = BackupSelection.All, BwLimitKib = 0, RepeatMissed = false, NotificationMode = "",
                KeepHourly = 0
            };
            var set = Form(ClusterConfigParsers.BackupJobForm(
                request with { BwLimitKib = 10240, RepeatMissed = true, NotificationMode = "notification-system", KeepHourly = 6 }, isCreate: false));
            var cleared = Form(ClusterConfigParsers.BackupJobForm(request, isCreate: false));

            Assert.Multiple(() =>
            {
                Assert.That(set["bwlimit"], Is.EqualTo("10240"));
                Assert.That(set["repeat-missed"], Is.EqualTo("1"));
                Assert.That(set["notification-mode"], Is.EqualTo("notification-system"));
                Assert.That(set["prune-backups"], Is.EqualTo("keep-hourly=6"));
                Assert.That(cleared["delete"]!.Split(','), Is.SupersetOf(new[] { "bwlimit", "repeat-missed", "notification-mode", "prune-backups" }));
            });
        }

        void WithUntouched_WhenACallerLeavesAdvancedSettingsNull_ShouldKeepTheReadValues()
        {
            var job = ClusterConfigParsers.BackupJob(Json("""
                {"id":"nuit","schedule":"21:00","storage":"pbs","vmid":"100","bwlimit":2048,"repeat-missed":1,"notification-mode":"notification-system",
                 "prune-backups":"keep-hourly=4"}
                """));

            var request = ClusterConfigParsers.WithUntouched(BackupCoverageRules.WithGuests(job, [101]), job);
            var form = Form(ClusterConfigParsers.BackupJobForm(request, isCreate: false, job.OtherRetention));

            Assert.Multiple(() =>
            {
                Assert.That(form["bwlimit"], Is.EqualTo("2048"));
                Assert.That(form["repeat-missed"], Is.EqualTo("1"));
                Assert.That(form["notification-mode"], Is.EqualTo("notification-system"));
                Assert.That(form["prune-backups"], Is.EqualTo("keep-hourly=4"));
                Assert.That(form["vmid"], Is.EqualTo("100,101"));
            });
        }

        void SendsProxmoxMail_ShouldFollowTheNotificationMode()
        {
            var job = new BackupJobDto { Id = "nuit", MailTo = "ops@example.org" };

            Assert.Multiple(() =>
            {
                Assert.That(BackupJobRules.SendsProxmoxMail(job), Is.True, "absent : auto, mailto rempli → mail direct");
                Assert.That(BackupJobRules.SendsProxmoxMail(job with { NotificationMode = "legacy-sendmail" }), Is.True);
                Assert.That(BackupJobRules.SendsProxmoxMail(job with { NotificationMode = "notification-system" }), Is.False, "mailto ignoré");
                Assert.That(BackupJobRules.SendsProxmoxMail(job with { MailTo = null }), Is.False);
            });
        }

        void BackupJob_WhenAllWithPruneObjectAndDisabled_ShouldReadSelectionAndRetention()
        {
            var job = ClusterConfigParsers.BackupJob(Json("""{"id":"tout","enabled":0,"all":1,"exclude":"105","prune-backups":{"keep-weekly":"4"}}"""));

            Assert.Multiple(() =>
            {
                Assert.That(job.Enabled, Is.False);
                Assert.That(job.Selection, Is.EqualTo(BackupSelection.All));
                Assert.That(job.Excluded, Is.EqualTo(new[] { 105 }));
                Assert.That(job.KeepWeekly, Is.EqualTo(4));
            });
        }

        void Options_WhenStringOrObject_ShouldReadMigrationAndLimits()
        {
            var text = ClusterConfigParsers.Options(Json("""{"migration":"secure,network=10.0.199.0/24","bwlimit":"migration=102400,default=51200"}""")).Values;
            var objects = ClusterConfigParsers.Options(Json("""{"migration":{"type":"insecure"},"bwlimit":{"restore":20480}}""")).Values;

            Assert.Multiple(() =>
            {
                Assert.That((text.MigrationType, text.MigrationNetwork), Is.EqualTo(("secure", "10.0.199.0/24")));
                Assert.That((text.BwMigration, text.BwDefault, text.BwMove), Is.EqualTo((102_400L, 51_200L, (long?)null)));
                Assert.That((objects.MigrationType, objects.MigrationNetwork, objects.BwRestore), Is.EqualTo(("insecure", (string?)null, 20_480L)));
            });
        }

        void Options_WhenPve9Objects_ShouldReadEveryGroup()
        {
            // GET /cluster/options of PVE 9: properties split into objects, 0/1 booleans, tag lists as arrays.
            var read = ClusterConfigParsers.Options(Json("""
                {"ha":{"shutdown_policy":"migrate"},"crs":{"ha":"static","ha-rebalance-on-start":1},"fencing":"watchdog","next-id":{"lower":1000,"upper":2000},
                 "tag-style":{"shape":"dense","ordering":"config","case-sensitive":0,"color-map":"prod:FF0000"},"registered-tags":["prod","sql"],
                 "user-tag-access":{"user-allow":"list","user-allow-list":["web","db"]},"console":"xtermjs","keyboard":"fr","email_from":"proxmox@lyon.example.com",
                 "mac_prefix":"BC:24:11","max_workers":8,"description":"Cluster de production\n"}
                """)).Values;
            var strings = ClusterConfigParsers.Options(Json("""
                {"ha":"shutdown_policy=freeze","crs":"ha=basic,ha-rebalance-on-start=0","next-id":"lower=500","tag-style":"shape=full,case-sensitive=1",
                 "registered-tags":"prod;test","user-tag-access":"user-allow=list,user-allow-list=web;db"}
                """)).Values;

            Assert.Multiple(() =>
            {
                Assert.That((read.HaShutdownPolicy, read.CrsHa, read.CrsRebalanceOnStart, read.Fencing), Is.EqualTo(("migrate", "static", (bool?)true, "watchdog")));
                Assert.That((read.NextIdLower, read.NextIdUpper), Is.EqualTo(((int?)1000, (int?)2000)));
                Assert.That((read.TagShape, read.TagOrdering, read.TagCaseSensitive, read.TagColorMap), Is.EqualTo(("dense", "config", (bool?)false, "prod:FF0000")));
                Assert.That(read.RegisteredTags, Is.EqualTo(new[] { "prod", "sql" }));
                Assert.That((read.UserTagAllow, read.UserTagAllowList), Is.EqualTo(("list", (IReadOnlyList<string>)["web", "db"])));
                Assert.That((read.Console, read.Keyboard, read.EmailFrom, read.MacPrefix, read.MaxWorkers), Is.EqualTo(("xtermjs", "fr", "proxmox@lyon.example.com", "BC:24:11", (int?)8)));
                Assert.That(read.Description, Does.StartWith("Cluster de production"));
                Assert.That((strings.HaShutdownPolicy, strings.CrsRebalanceOnStart, strings.NextIdLower), Is.EqualTo(("freeze", (bool?)false, (int?)500)));
                Assert.That((strings.TagShape, strings.TagCaseSensitive), Is.EqualTo(("full", (bool?)true)));
                Assert.That((strings.RegisteredTags, strings.UserTagAllowList), Is.EqualTo(((IReadOnlyList<string>)["prod", "test"], (IReadOnlyList<string>)["web", "db"])));
            });
        }

        void OptionsForm_WhenCrsHasAutoRebalanceKeys_ShouldSendThemBackUnchanged()
        {
            // PVE 9.1: crs also carries ha-auto-rebalance*, which wilco does not manage; a PUT replaces the whole property.
            var read = ClusterConfigParsers.Options(Json("""
                {"crs":{"ha":"dynamic","ha-rebalance-on-start":0,"ha-auto-rebalance":1,"ha-auto-rebalance-threshold":30,"ha-auto-rebalance-hold-duration":5,
                 "ha-auto-rebalance-margin":10,"ha-auto-rebalance-method":"bruteforce"}}
                """)).Values;
            const string others = "ha-auto-rebalance=1,ha-auto-rebalance-hold-duration=5,ha-auto-rebalance-margin=10,ha-auto-rebalance-method=bruteforce,ha-auto-rebalance-threshold=30";

            var onStart = Form(ClusterOptionsRules.Form(read, read with { CrsRebalanceOnStart = true }, ClusterOptionsGroup.Ha));
            var mode = Form(ClusterOptionsRules.Form(read, read with { CrsHa = "static" }, ClusterOptionsGroup.Ha));
            var policy = Form(ClusterOptionsRules.Form(read, read with { HaShutdownPolicy = "freeze" }, ClusterOptionsGroup.Ha));

            Assert.Multiple(() =>
            {
                Assert.That(onStart["crs"], Is.EqualTo($"ha=dynamic,ha-rebalance-on-start=1,{others}"));
                Assert.That(mode["crs"], Is.EqualTo($"ha=static,{others}"));
                Assert.That(policy.ContainsKey("crs"), Is.False, "crs inchangé : pas envoyé");
            });
        }

        void Options_WhenProxyReplicationAndAutoRebalanceAreSet_ShouldReadThem()
        {
            var read = ClusterConfigParsers.Options(Json("""
                {"http_proxy":"http://proxy.lan:3128","replication":"network=10.0.198.0/24,type=insecure","crs":"ha=dynamic,ha-auto-rebalance=1,ha-auto-rebalance-threshold=30"}
                """)).Values;

            Assert.Multiple(() =>
            {
                Assert.That(read.HttpProxy, Is.EqualTo("http://proxy.lan:3128"));
                Assert.That(read.ReplicationNetwork, Is.EqualTo("10.0.198.0/24"));
                Assert.That(read.ReplicationType, Is.EqualTo("insecure"));
                Assert.That(read.CrsHa, Is.EqualTo("dynamic"));
                Assert.That(read.CrsAutoRebalance, Is.True);
                Assert.That(read.CrsOther, Is.EqualTo("ha-auto-rebalance-threshold=30"), "ha-auto-rebalance est géré, ses réglages fins restent gardés");
            });
        }

        void OptionsForm_WhenAutoRebalanceIsTurnedOnOrOff_ShouldWriteTheWholeCrsBody()
        {
            var read = ClusterConfigParsers.Options(Json("""{"crs":"ha=static,ha-auto-rebalance-threshold=30"}""")).Values;

            var on = Form(ClusterOptionsRules.Form(read, read with { CrsHa = "dynamic", CrsAutoRebalance = true }, ClusterOptionsGroup.Ha));
            var turnedOn = read with { CrsHa = "dynamic", CrsAutoRebalance = true };
            var off = Form(ClusterOptionsRules.Form(turnedOn, turnedOn with { CrsAutoRebalance = null }, ClusterOptionsGroup.Ha));

            Assert.Multiple(() =>
            {
                Assert.That(on["crs"], Is.EqualTo("ha=dynamic,ha-auto-rebalance=1,ha-auto-rebalance-threshold=30"));
                Assert.That(off["crs"], Is.EqualTo("ha=dynamic,ha-auto-rebalance-threshold=30"));
            });
        }

        void OptionsForm_WhenReplicationNetworkAndProxyChange_ShouldWriteOnlyThoseKeys()
        {
            var read = ClusterConfigParsers.Options(Json("""{"migration":"type=secure","replication":"type=insecure","http_proxy":"http://old:8080"}""")).Values;

            var replication = Form(ClusterOptionsRules.Form(read, read with { ReplicationNetwork = "10.0.198.7/24" }, ClusterOptionsGroup.Migration));
            var proxy = Form(ClusterOptionsRules.Form(read, read with { HttpProxy = null }, ClusterOptionsGroup.Misc));

            Assert.Multiple(() =>
            {
                Assert.That(replication["replication"], Is.EqualTo("network=10.0.198.0/24,type=insecure"), "type gardé, réseau ramené à son adresse");
                Assert.That(replication.ContainsKey("migration"), Is.False);
                Assert.That(proxy["delete"], Is.EqualTo("http_proxy"));
                Assert.That(ProxmoxValidator.HttpProxy("http://proxy.lan:3128"), Is.Null);
                Assert.That(ProxmoxValidator.HttpProxy("http://user:secret@proxy.lan:3128"), Is.Not.Null, "pas de mot de passe dans datacenter.cfg ni au journal");
                Assert.That(ProxmoxValidator.HttpProxy("https://proxy.lan"), Is.Not.Null, "Proxmox n'accepte que http://");
            });
        }

        void OptionsForm_WhenCrsHasAnUnknownFutureKey_ShouldKeepIt()
        {
            var read = ClusterConfigParsers.Options(Json("""{"crs":"ha=basic,ha-future-knob=7"}""")).Values;

            var form = Form(ClusterOptionsRules.Form(read, read with { CrsRebalanceOnStart = true }, ClusterOptionsGroup.Ha));

            Assert.That(form["crs"], Is.EqualTo("ha=basic,ha-rebalance-on-start=1,ha-future-knob=7"));
        }

        void OptionsForm_WhenOtherPropertyStringsHaveAllTheirKeys_ShouldKeepThemOnAnotherChange()
        {
            var read = ClusterConfigParsers.Options(Json("""{"bwlimit":{"clone":1,"default":2,"migration":3,"move":4,"restore":5},"next-id":{"lower":200,"upper":900}}""")).Values;

            var bandwidth = Form(ClusterOptionsRules.Form(read, read with { BwDefault = 9 }, ClusterOptionsGroup.Bandwidth));
            var nextId = Form(ClusterOptionsRules.Form(read, read with { NextIdLower = 300 }, ClusterOptionsGroup.NextId));

            Assert.Multiple(() =>
            {
                Assert.That(bandwidth["bwlimit"], Is.EqualTo("clone=1,default=9,migration=3,move=4,restore=5"));
                Assert.That(nextId["next-id"], Is.EqualTo("lower=300,upper=900"));
            });
        }

        void BackupJobForm_WhenEditedJobKeepsAll_ShouldKeepItOnlyWithoutCount()
        {
            var job = ClusterConfigParsers.BackupJob(Json("""{"id":"tout","schedule":"21:00","storage":"pbs","all":1,"prune-backups":{"keep-all":1}}"""));

            var untouched = Form(ClusterConfigParsers.BackupJobForm(ClusterConfigParsers.Request(job), isCreate: false, job.OtherRetention));
            var counted = Form(ClusterConfigParsers.BackupJobForm(ClusterConfigParsers.Request(job) with { KeepLast = 3 }, isCreate: false, job.OtherRetention));

            Assert.Multiple(() =>
            {
                Assert.That(untouched["prune-backups"], Is.EqualTo("keep-all=1"), "rien saisi : tout est gardé, comme avant");
                Assert.That(counted["prune-backups"], Is.EqualTo("keep-last=3"), "keep-all ne se combine pas avec un nombre");
            });
        }

        void BackupJob_WhenOldStarttimeAndDow_ShouldKeepTheDays()
        {
            var weekly = ClusterConfigParsers.BackupJob(Json("""{"id":"ancien","starttime":"02:30","dow":"sat","all":1}"""));
            var daily = ClusterConfigParsers.BackupJob(Json("""{"id":"ancien","starttime":"02:30","all":1}"""));

            Assert.Multiple(() =>
            {
                Assert.That(weekly.Schedule, Is.EqualTo("sat 02:30"));
                Assert.That(daily.Schedule, Is.EqualTo("02:30"));
            });
        }

        void Changes_WhenBackupJobEdited_ShouldListEachValueBeforeAndAfter()
        {
            var before = ClusterConfigParsers.Request(new BackupJobDto
            {
                Id = "nuit", Schedule = "01:00", Storage = "pbs", Mode = "snapshot", Compress = "zstd", Selection = BackupSelection.All, KeepLast = 3, Comment = "prod"
            });
            var after = before with { Schedule = "02:00", Enabled = false, Comment = null, Node = "pve1" };

            var changes = ClusterConfigParsers.Changes(ClusterConfigParsers.BackupJobForm(before, isCreate: true), ClusterConfigParsers.BackupJobForm(after, isCreate: true));

            Assert.That(changes, Is.EqualTo("schedule : 01:00 → 02:00 ; enabled : 1 → 0 ; node : — → pve1 ; comment : prod → —"));
        }
    }

    private static Dictionary<string, string?> Form(IEnumerable<KeyValuePair<string, string?>> form) => form.ToDictionary(p => p.Key, p => p.Value);
}
