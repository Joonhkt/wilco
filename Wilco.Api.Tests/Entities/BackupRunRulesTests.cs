using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Run now" a whole scheduled backup: covered VMs, one vzdump per node, settings carried over.</summary>
[TestFixture]
public sealed class BackupRunRulesTests
{
    private static readonly GuestSummary[] _Guests =
    [
        new() { DatacenterId = "dc", DatacenterName = "dc", VmId = 101, Node = "pve1", Name = "a", Pool = "prod" },
        new() { DatacenterId = "dc", DatacenterName = "dc", VmId = 102, Node = "pve2", Name = "b", Pool = "prod" },
        new() { DatacenterId = "dc", DatacenterName = "dc", VmId = 103, Node = "pve2", Name = "c" },
        new() { DatacenterId = "dc", DatacenterName = "dc", VmId = 104, Node = "pve1", Name = "d", Pool = "test" }
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Forms_WhenAllVmsExceptSome_ShouldGiveOneVzdumpPerNodeWithoutTheExcluded", Forms_WhenAllVmsExceptSome_ShouldGiveOneVzdumpPerNodeWithoutTheExcluded),
            ("Forms_WhenAListOfVms_ShouldKeepOnlyThoseThatExist", Forms_WhenAListOfVms_ShouldKeepOnlyThoseThatExist),
            ("Forms_WhenAPool_ShouldKeepTheVmsOfThePoolOnTheirNode", Forms_WhenAPool_ShouldKeepTheVmsOfThePoolOnTheirNode),
            ("Forms_WhenTheJobIsRestrictedToANode_ShouldSaveOnlyThatNode", Forms_WhenTheJobIsRestrictedToANode_ShouldSaveOnlyThatNode),
            ("Forms_ShouldCarryTheSettingsOfTheJob", Forms_ShouldCarryTheSettingsOfTheJob),
            ("Forms_WhenNothingIsCovered_ShouldBeEmpty", Forms_WhenNothingIsCovered_ShouldBeEmpty),
            ("Forms_WhenTheJobKeepsHourlyBackups_ShouldKeepThemInThePrune", Forms_WhenTheJobKeepsHourlyBackups_ShouldKeepThemInThePrune),
            ("Forms_WhenTheJobHasALimitAndRecipients_ShouldSendThem", Forms_WhenTheJobHasALimitAndRecipients_ShouldSendThem));

        void Forms_WhenAllVmsExceptSome_ShouldGiveOneVzdumpPerNodeWithoutTheExcluded()
        {
            var forms = BackupRunRules.Forms(new BackupJobDto { Id = "backup-1", Selection = BackupSelection.All, Excluded = [104] }, _Guests);
            Assert.That(forms.Select(f => (f.Node, f.Form["vmid"])), Is.EqualTo(new[] { ("pve1", "101"), ("pve2", "102,103") }));
        }

        void Forms_WhenAListOfVms_ShouldKeepOnlyThoseThatExist()
        {
            var forms = BackupRunRules.Forms(new BackupJobDto { Id = "backup-1", Selection = BackupSelection.VmIds, VmIds = [104, 103, 999] }, _Guests);
            Assert.That(forms.Select(f => (f.Node, f.Form["vmid"])), Is.EqualTo(new[] { ("pve1", "104"), ("pve2", "103") }));
        }

        void Forms_WhenAPool_ShouldKeepTheVmsOfThePoolOnTheirNode()
        {
            var forms = BackupRunRules.Forms(new BackupJobDto { Id = "backup-1", Selection = BackupSelection.Pool, Pool = "prod" }, _Guests);
            Assert.That(forms.Select(f => (f.Node, f.Form["vmid"])), Is.EqualTo(new[] { ("pve1", "101"), ("pve2", "102") }));
        }

        void Forms_WhenTheJobIsRestrictedToANode_ShouldSaveOnlyThatNode()
        {
            var forms = BackupRunRules.Forms(new BackupJobDto { Id = "backup-1", Selection = BackupSelection.All, Node = "pve2" }, _Guests);
            Assert.That(forms.Select(f => f.Node), Is.EqualTo(new[] { "pve2" }));
        }

        void Forms_ShouldCarryTheSettingsOfTheJob()
        {
            var job = new BackupJobDto
            {
                Id = "backup-1", Selection = BackupSelection.VmIds, VmIds = [101], Storage = "pbs-nas", Mode = "snapshot", Compress = "zstd", KeepLast = 3, KeepDaily = 7,
                OtherRetention = "keep-yearly=1", NotesTemplate = "{{guestname}}", FleecingStorage = "local-lvm"
            };
            var form = BackupRunRules.Forms(job, _Guests).Single().Form;
            Assert.That(form, Is.EqualTo(new Dictionary<string, string?>
            {
                ["vmid"] = "101", ["storage"] = "pbs-nas", ["mode"] = "snapshot", ["compress"] = "zstd", ["notes-template"] = "{{guestname}}",
                ["prune-backups"] = "keep-last=3,keep-daily=7,keep-yearly=1", ["fleecing"] = "enabled=1,storage=local-lvm"
            }));
        }

        void Forms_WhenTheJobHasALimitAndRecipients_ShouldSendThem()
        {
            var job = new BackupJobDto
            {
                Id = "backup-1", Selection = BackupSelection.VmIds, VmIds = [101], Storage = "nas", BwLimitKib = 51200, MailTo = "ops@example.org",
                NotificationMode = "legacy-sendmail"
            };
            var form = BackupRunRules.Forms(job, _Guests).Single().Form;
            Assert.That(form["bwlimit"], Is.EqualTo("51200"));
            Assert.That(form["mailto"], Is.EqualTo("ops@example.org"));
            Assert.That(form["notification-mode"], Is.EqualTo("legacy-sendmail"));
            Assert.That(BackupRunRules.Forms(job with { BwLimitKib = 0, MailTo = null, NotificationMode = null }, _Guests).Single().Form.Keys,
                Has.None.EqualTo("bwlimit").And.None.EqualTo("mailto").And.None.EqualTo("notification-mode"), "sans réglage : rien d'envoyé");
        }

        // Hourly retention: without it, the prune that follows "Run now" would erase the backups of the last hour.
        void Forms_WhenTheJobKeepsHourlyBackups_ShouldKeepThemInThePrune()
        {
            var job = new BackupJobDto { Id = "backup-1", Selection = BackupSelection.VmIds, VmIds = [101], Storage = "nas", KeepHourly = 24, KeepDaily = 7 };
            Assert.That(BackupRunRules.Forms(job, _Guests).Single().Form["prune-backups"], Is.EqualTo("keep-hourly=24,keep-daily=7"));
        }

        void Forms_WhenNothingIsCovered_ShouldBeEmpty() =>
            Assert.That(BackupRunRules.Forms(new BackupJobDto { Id = "backup-1", Selection = BackupSelection.VmIds, VmIds = [999] }, _Guests), Is.Empty);
    }
}
