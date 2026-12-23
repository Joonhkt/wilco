using Entities.Models;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Operations on the content of a PBS datastore: what is retyped to delete, what sets a group aside, labels, note of a
///     backup.
/// </summary>
[TestFixture]
public sealed class PbsOperationRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ProtectedGroups_WhenDeleteSetsGroupsAside_ShouldKeepTheOnesToUnprotect", ProtectedGroups_WhenDeleteSetsGroupsAside_ShouldKeepTheOnesToUnprotect),
            ("PruneRefusal_WhenNoActivePruneJobCoversTheGroup_ShouldSetItAside", PruneRefusal_WhenNoActivePruneJobCoversTheGroup_ShouldSetItAside),
            ("RetentionFor_ShouldPickTheClosestNamespaceOfTheStore", RetentionFor_ShouldPickTheClosestNamespaceOfTheStore),
            ("RetentionFor_WhenTheJobIsDisabledOrTooShallow_ShouldSkipIt", RetentionFor_WhenTheJobIsDisabledOrTooShallow_ShouldSkipIt),
            ("PruneJobs_WhenAPruneJobIsDisabledInPbs_ShouldNotRunIt", PruneJobs_WhenAPruneJobIsDisabledInPbs_ShouldNotRunIt),
            ("Refusal_WhenNothingToFix_ShouldSkipOwnerChangeAndUnprotect", Refusal_WhenNothingToFix_ShouldSkipOwnerChangeAndUnprotect),
            ("PruneRefusal_WhenTheJobIsTooShallowOrKeepsNothing_ShouldSetItAsideLikeTheApi", PruneRefusal_WhenTheJobIsTooShallowOrKeepsNothing_ShouldSetItAsideLikeTheApi),
            ("Notes_WhenTooLongOrWithControlCharacters_ShouldBeRefused", Notes_WhenTooLongOrWithControlCharacters_ShouldBeRefused),
            ("Refusal_WhenDeletingProtectedBackups_ShouldRefuseOnlyThatAction", Refusal_WhenDeletingProtectedBackups_ShouldRefuseOnlyThatAction),
            ("Title_ShouldNameTheGroupOrCountThem", Title_ShouldNameTheGroupOrCountThem),
            ("Expected_WhenOneGroup_ShouldBeTheGroupElseTheCount", Expected_WhenOneGroup_ShouldBeTheGroupElseTheCount),
            ("KeepQuery_ShouldOnlyCarryTheRulesOfTheJob", KeepQuery_ShouldOnlyCarryTheRulesOfTheJob));

        void PruneRefusal_WhenNoActivePruneJobCoversTheGroup_ShouldSetItAside()
        {
            // A group without a prune job made the whole batch be refused; it is set aside in the window, like a protected one.
            PbsJobDto[] jobs =
            [
                new() { Id = "p1", Type = "prune", Store = "ds1", Namespace = "paris" },
                new() { Id = "p2", Type = "prune", Store = "ds1", Namespace = "lyon", Disabled = true },
                new() { Id = "v1", Type = "verify", Store = "ds1" }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(PbsOperationRules.PruneRefusal(Group("101") with { Namespace = "paris/prod" }, "ds1", jobs), Is.Null, "parent couvert");
                Assert.That(PbsOperationRules.PruneRefusal(Group("102") with { Namespace = "lyon" }, "ds1", jobs), Does.StartWith("vm/102"), "job désactivé");
                Assert.That(PbsOperationRules.PruneRefusal(Group("103"), "ds1", jobs), Does.Contain("ds1"), "racine sans job");
                Assert.That(PbsOperationRules.PruneRefusal(Group("103"), "ds1", null), Is.Null, "jobs illisibles : l'API tranche");
            });
        }

        void RetentionFor_ShouldPickTheClosestNamespaceOfTheStore()
        {
            PbsRetention[] jobs =
            [
                new() { Store = "backups", KeepDaily = 14 },
                new() { Store = "backups", Ns = "clients", KeepLast = 3 },
                new() { Store = "archive", Ns = "clients/acme", KeepLast = 1 },
                new() { Store = "backups", Ns = "clients/acme" }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(PbsOperationRules.RetentionFor(jobs, "backups", "clients/acme")?.KeepLast, Is.EqualTo(3), "le job sans « garder » est ignoré");
                Assert.That(PbsOperationRules.RetentionFor(jobs, "backups", "")?.KeepDaily, Is.EqualTo(14));
                Assert.That(PbsOperationRules.RetentionFor(jobs, "backups", "clientsX")?.KeepDaily, Is.EqualTo(14), "pas un parent : la racine");
                Assert.That(PbsOperationRules.RetentionFor(jobs, "other", ""), Is.Null);
            });
        }

        void RetentionFor_WhenTheJobIsDisabledOrTooShallow_ShouldSkipIt()
        {
            PbsRetention[] jobs =
            [
                new() { Store = "backups", KeepDaily = 14, MaxDepth = 0 },
                new() { Store = "backups", Ns = "clients", KeepLast = 3, Disabled = true },
                new() { Store = "backups", Ns = "lab", KeepLast = 2, MaxDepth = 1 }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(PbsOperationRules.RetentionFor(jobs, "backups", "")?.KeepDaily, Is.EqualTo(14));
                Assert.That(PbsOperationRules.RetentionFor(jobs, "backups", "clients"), Is.Null, "job désactivé, racine en profondeur 0");
                Assert.That(PbsOperationRules.RetentionFor(jobs, "backups", "lab/a")?.KeepLast, Is.EqualTo(2));
                Assert.That(PbsOperationRules.RetentionFor(jobs, "backups", "lab/a/b"), Is.Null, "trop profond");
            });
        }

        void PruneJobs_WhenAPruneJobIsDisabledInPbs_ShouldNotRunIt()
        {
            PbsJobDto[] jobs =
            [
                new() { Id = "p-root", Type = "prune", Store = "backups" },
                new() { Id = "p-off", Type = "prune", Store = "backups", Disabled = true },
                new() { Id = "p-other", Type = "prune", Store = "archive" },
                new() { Id = "v-weekly", Type = "verify", Store = "backups" }
            ];
            Assert.Multiple(() =>
            {
                Assert.That(PbsOperationRules.PruneJobs(jobs, "backups"), Is.EqualTo(new[] { "p-root" }));
                Assert.That(PbsOperationRules.PruneJobs([jobs[1]], "backups"), Is.Empty, "seul job désactivé : rien à lancer (refus)");
            });
        }

        void Refusal_WhenNothingToFix_ShouldSkipOwnerChangeAndUnprotect()
        {
            var group = Group("101") with { SnapshotsRead = true };
            var unread = Group("102");
            var wrongOwner = Group("103") with { OwnerAlert = new PbsOwnerAlertDto { Owner = "root@pam", ExpectedOwner = "bkp@pbs", ChangeOwnerCommand = "" } };

            Assert.Multiple(() =>
            {
                Assert.That(PbsOperationRules.Refusal(PbsGroupAction.ChangeOwner, group), Is.Not.Null);
                Assert.That(PbsOperationRules.Refusal(PbsGroupAction.ChangeOwner, wrongOwner), Is.Null);
                Assert.That(PbsOperationRules.Refusal(PbsGroupAction.Unprotect, group), Is.Not.Null, "rien de protégé");
                Assert.That(PbsOperationRules.Refusal(PbsGroupAction.Unprotect, unread), Is.Null, "sauvegardes non lues : rien de deviné");
                Assert.That(PbsOperationRules.Refusal(PbsGroupAction.Delete, group), Is.Null);
            });
        }

        void PruneRefusal_WhenTheJobIsTooShallowOrKeepsNothing_ShouldSetItAsideLikeTheApi()
        {
            PbsJobDto[] jobs =
            [
                new() { Id = "p1", Type = "prune", Store = "ds1", Namespace = "paris", MaxDepth = 0 },
                new() { Id = "p2", Type = "prune", Store = "ds1", Namespace = "lyon", KeepsSomething = false }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(PbsOperationRules.PruneRefusal(Group("101") with { Namespace = "paris" }, "ds1", jobs), Is.Null, "son namespace");
                Assert.That(PbsOperationRules.PruneRefusal(Group("101") with { Namespace = "paris/prod" }, "ds1", jobs), Is.Not.Null, "max-depth 0");
                Assert.That(PbsOperationRules.PruneRefusal(Group("102") with { Namespace = "lyon" }, "ds1", jobs), Is.Not.Null, "sans rétention");
            });
        }

        void Notes_WhenTooLongOrWithControlCharacters_ShouldBeRefused()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PbsValidator.Notes("avant migration\nligne 2"), Is.Null);
                Assert.That(PbsValidator.Notes(null), Is.Null);
                Assert.That(PbsValidator.Notes(new string('a', PbsValidator.MaxNotesLength + 1)), Is.Not.Null);
                Assert.That(PbsValidator.Notes("a\u0007b"), Is.Not.Null);
            });
        }

        void ProtectedGroups_WhenDeleteSetsGroupsAside_ShouldKeepTheOnesToUnprotect()
        {
            var locked = Group("101") with { ProtectedCount = 1, SnapshotsRead = true };
            var open = Group("102");

            Assert.That(PbsOperationRules.ProtectedGroups([locked, open]).Select(g => g.BackupId), Is.EqualTo(new[] { "101" }));
        }

        void Refusal_WhenDeletingProtectedBackups_ShouldRefuseOnlyThatAction()
        {
            var group = Group("101") with { ProtectedCount = 2, SnapshotsRead = true };

            Assert.Multiple(() =>
            {
                Assert.That(PbsOperationRules.Refusal(PbsGroupAction.Delete, group), Does.Contain("vm/101").And.Contain("2"));
                Assert.That(PbsOperationRules.Refusal(PbsGroupAction.Verify, group), Is.Null);
                Assert.That(PbsOperationRules.Refusal(PbsGroupAction.Unprotect, group), Is.Null);
            });
        }

        void Title_ShouldNameTheGroupOrCountThem()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PbsOperationRules.Title(PbsGroupAction.Delete, [Ref("101")]), Is.EqualTo("Supprimer vm/101"));
                Assert.That(PbsOperationRules.Title(PbsGroupAction.Verify, [Ref("101"), Ref("102")]), Is.EqualTo("Vérifier 2 groupes"));
                Assert.That(PbsOperationRules.SnapshotLabel("vm", "101", new DateTimeOffset(2026, 10, 16, 12, 30, 5, TimeSpan.FromHours(2))),
                    Is.EqualTo("vm/101/2026-10-16T10:30:05Z"));
            });
        }

        void Expected_WhenOneGroup_ShouldBeTheGroupElseTheCount()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PbsOperationRules.Expected([Ref("101")]), Is.EqualTo("vm/101"));
                Assert.That(PbsOperationRules.Expected([Ref("101"), Ref("102"), Ref("103")]), Is.EqualTo("3"));
            });
        }

        void KeepQuery_ShouldOnlyCarryTheRulesOfTheJob() =>
            Assert.That(PbsOperationRules.KeepQuery(new PbsRetention { Store = "s", KeepDaily = 14, KeepWeekly = 8, KeepYearly = 0 }),
                Is.EquivalentTo(new Dictionary<string, string?> { ["keep-daily"] = "14", ["keep-weekly"] = "8" }));
    }

    private static PbsGroupRef Ref(string id) => new() { BackupType = "vm", BackupId = id };

    private static PbsGroupDto Group(string id) => new() { BackupType = "vm", BackupId = id };
}
