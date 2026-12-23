using System.Reflection;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class NotificationCatalogTests
{
    private static readonly NotificationDefaultsDto _Defaults = new(1, 80, 30, 5);

    private static NotificationEventDef Def(string id) => NotificationCatalog.Find(id) ?? throw new AssertionException(id);

    [Test]
    public void Save_WhenFinalSaveFails_ShouldKeepSavedDefaultsInScreen()
    {
        // Each default threshold is saved one by one as a setting: the screen reports the saved value, even if the final save fails afterwards.
        var shown = _Defaults;
        shown = NotificationCatalog.WithDefault(shown, NotificationsSettings.DefaultDurationMinutes.Key, 7);
        shown = NotificationCatalog.WithDefault(shown, NotificationsSettings.DefaultFillPercent.Key, 90);
        shown = NotificationCatalog.WithDefault(shown, NotificationsSettings.DefaultDeadlineDays.Key, 14);
        shown = NotificationCatalog.WithDefault(shown, NotificationsSettings.DefaultCount.Key, 3);
        Assert.Multiple(() =>
        {
            Assert.That(shown, Is.EqualTo(new NotificationDefaultsDto(7, 90, 14, 3)));
            Assert.That(NotificationCatalog.WithDefault(_Defaults, "autre.cle", 5), Is.EqualTo(_Defaults), "une clé inconnue ne change rien");
        });
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Effective_WhenSavedRuleTicksNonApplicableColumns_ShouldForceThemOffAndDropDuplicateSystems", Effective_WhenSavedRuleTicksNonApplicableColumns_ShouldForceThemOffAndDropDuplicateSystems),
            ("Events_WhenListed_ShouldHaveUniqueIdsAndKnownHealthChecks", Events_WhenListed_ShouldHaveUniqueIdsAndKnownHealthChecks),
            ("StorageUnreachable_WhenASharedStorageIsInactive_ShouldWaitTheDelayAndSayWhy", StorageUnreachable_WhenASharedStorageIsInactive_ShouldWaitTheDelayAndSayWhy),
            ("Effective_WhenNothingSaved_ShouldGiveCatalogDefaultsWithOverrides", Effective_WhenNothingSaved_ShouldGiveCatalogDefaultsWithOverrides),
            ("Suppressed_WhenNodeOffline_ShouldMuteOtherEventsOfThatNodeOnly", Suppressed_WhenNodeOffline_ShouldMuteOtherEventsOfThatNodeOnly),
            ("Threshold_WhenRuleHasNoOwnValue_ShouldTakeDefaultOfItsKind", Threshold_WhenRuleHasNoOwnValue_ShouldTakeDefaultOfItsKind),
            ("Targets_WhenSystemChosenButNotConfigured_ShouldKeepOnlyConfigured", Targets_WhenSystemChosenButNotConfigured_ShouldKeepOnlyConfigured),
            ("OfHealthCheck_WhenInactiveStorage_ShouldGiveStorageEvent", OfHealthCheck_WhenInactiveStorage_ShouldGiveStorageEvent),
            ("""ThresholdText_WhenKindAndValue_ShouldGiveShortText (NotificationThresholdKind.Duration, 60, "1 h")""", () => ThresholdText_WhenKindAndValue_ShouldGiveShortText(NotificationThresholdKind.Duration, 60, "1 h")),
            ("""ThresholdText_WhenKindAndValue_ShouldGiveShortText (NotificationThresholdKind.Duration, 90, "90 min")""", () => ThresholdText_WhenKindAndValue_ShouldGiveShortText(NotificationThresholdKind.Duration, 90, "90 min")),
            ("""ThresholdText_WhenKindAndValue_ShouldGiveShortText (NotificationThresholdKind.Fill, 80, "80 %")""", () => ThresholdText_WhenKindAndValue_ShouldGiveShortText(NotificationThresholdKind.Fill, 80, "80 %")),
            ("""ThresholdText_WhenKindAndValue_ShouldGiveShortText (NotificationThresholdKind.Deadline, 30, "30 j")""", () => ThresholdText_WhenKindAndValue_ShouldGiveShortText(NotificationThresholdKind.Deadline, 30, "30 j")),
            ("""ThresholdText_WhenKindAndValue_ShouldGiveShortText (NotificationThresholdKind.Count, 5, "5 fois")""", () => ThresholdText_WhenKindAndValue_ShouldGiveShortText(NotificationThresholdKind.Count, 5, "5 fois")),
            ("ThresholdRefusal_WhenOutOfBounds_ShouldRefuse (NotificationThresholdKind.Fill, 101, true)", () => ThresholdRefusal_WhenOutOfBounds_ShouldRefuse(NotificationThresholdKind.Fill, 101, true)),
            ("ThresholdRefusal_WhenOutOfBounds_ShouldRefuse (NotificationThresholdKind.Fill, 100, false)", () => ThresholdRefusal_WhenOutOfBounds_ShouldRefuse(NotificationThresholdKind.Fill, 100, false)),
            ("ThresholdRefusal_WhenOutOfBounds_ShouldRefuse (NotificationThresholdKind.Duration, 0, true)", () => ThresholdRefusal_WhenOutOfBounds_ShouldRefuse(NotificationThresholdKind.Duration, 0, true)),
            ("ThresholdRefusal_WhenOutOfBounds_ShouldRefuse (NotificationThresholdKind.None, 3, true)", () => ThresholdRefusal_WhenOutOfBounds_ShouldRefuse(NotificationThresholdKind.None, 3, true)),
            ("OfHealthCheck_WhenPeakCheck_ShouldGiveHostAbove", OfHealthCheck_WhenPeakCheck_ShouldGiveHostAbove),
            ("BackupFailureAndSummaryShareRecipients_WhenSameSystemsOrNot_ShouldWarnOnlyWhenSame", BackupFailureAndSummaryShareRecipients_WhenSameSystemsOrNot_ShouldWarnOnlyWhenSame));

        void BackupFailureAndSummaryShareRecipients_WhenSameSystemsOrNot_ShouldWarnOnlyWhenSame()
        {
            var failed = new NotificationRuleDto { EventId = NotificationCatalog.BackupFailed, Immediate = true, Systems = [IntegrationType.Smtp, IntegrationType.Teams] };
            var summary = new NotificationRuleDto { EventId = NotificationCatalog.BackupEach, Immediate = true, Systems = [IntegrationType.Teams, IntegrationType.Smtp] };

            Assert.Multiple(() =>
            {
                Assert.That(NotificationCatalog.BackupFailureAndSummaryShareRecipients(failed, summary), Is.True);
                Assert.That(NotificationCatalog.BackupFailureAndSummaryShareRecipients(failed, summary with { Systems = [IntegrationType.Smtp] }), Is.False);
                Assert.That(NotificationCatalog.BackupFailureAndSummaryShareRecipients(failed, summary with { Immediate = false }), Is.False);
                Assert.That(NotificationCatalog.BackupFailureAndSummaryShareRecipients(failed with { Systems = [] }, summary with { Systems = [] }), Is.False);
                Assert.That(NotificationCatalog.BackupFailureAndSummaryShareRecipients(failed, summary with { Webhooks = ["w1"] }), Is.False);
            });
        }

        void Effective_WhenSavedRuleTicksNonApplicableColumns_ShouldForceThemOffAndDropDuplicateSystems()
        {
            var noHealth = NotificationCatalog.Events.First(e => !e.HealthApplicable);
            var saved = new NotificationRuleDto
            {
                EventId = noHealth.Id, Health = true, Report = true, Immediate = true, Systems = [IntegrationType.Teams, IntegrationType.Teams]
            };

            var rule = NotificationCatalog.Effective([saved]).Single(r => r.EventId == noHealth.Id);

            Assert.Multiple(() =>
            {
                Assert.That(rule.Health, Is.False);
                Assert.That(rule.Report, Is.EqualTo(noHealth.ReportApplicable));
                Assert.That(rule.Systems, Is.EqualTo(new[] { IntegrationType.Teams }));
            });
        }

        void Events_WhenListed_ShouldHaveUniqueIdsAndKnownHealthChecks()
        {
            var known = typeof(HealthCheckIds).GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!)
                .Concat(global::Entities.Modules.ModuleCatalog.HealthChecks.Select(c => c.Id)).ToHashSet(StringComparer.Ordinal);

            Assert.Multiple(() =>
            {
                Assert.That(NotificationCatalog.Events.Select(e => e.Id), Is.Unique);
                Assert.That(NotificationCatalog.Events.SelectMany(e => e.HealthChecks).Where(c => !known.Contains(c)), Is.Empty);
                Assert.That(NotificationCatalog.Events.SelectMany(e => e.HealthChecks), Is.Unique);
            });
        }

        void StorageUnreachable_WhenASharedStorageIsInactive_ShouldWaitTheDelayAndSayWhy()
        {
            var def = NotificationCatalog.OfHealthCheck("shared-storage-inactive");
            var rule = NotificationCatalog.Effective([]).First(r => r.EventId == NotificationCatalog.StorageUnreachable);
            Assert.Multiple(() =>
            {
                Assert.That(def?.Id, Is.EqualTo(NotificationCatalog.StorageUnreachable));
                Assert.That(def!.Threshold, Is.EqualTo(NotificationThresholdKind.Duration));
                Assert.That(rule.Threshold, Is.EqualTo(15));
                Assert.That(NotificationCatalog.OfHealthCheck("storage-full")?.Id, Is.EqualTo(NotificationCatalog.StorageFull));
                var nfs = StorageProbeRules.Probe("nfs", null);
                Assert.That(StorageProbeRules.Cause("nas", "10.0.0.9", nfs, true, false), Does.Contain("2049"));
                Assert.That(StorageProbeRules.Cause("nas", "10.0.0.9", nfs, false, false), Does.Contain("pare-feu").Or.Contain("firewall"));
                Assert.That(StorageProbeRules.Target("nfs", "10.0.0.9", "/export/vm", null, null), Is.EqualTo("10.0.0.9 : /export/vm"), "serveur et partage");
                Assert.That(StorageProbeRules.Target("cifs", "nas", null, "backup", null), Is.EqualTo("//nas/backup"));
                Assert.That(StorageProbeRules.Target("nfs", null, "/x", null, null), Is.Null);
                Assert.That(StorageProbeRules.Cause("nas", null, nfs, null, null), Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.StorageProbe_NoHost, "nas")));
            });
        }

        void Effective_WhenNothingSaved_ShouldGiveCatalogDefaultsWithOverrides()
        {
            var rules = NotificationCatalog.Effective([]);

            Assert.Multiple(() =>
            {
                Assert.That(rules, Has.Count.EqualTo(NotificationCatalog.Events.Count));
                Assert.That(rules.Single(r => r.EventId == NotificationCatalog.StorageFull).Threshold, Is.EqualTo(85));
                Assert.That(rules.Single(r => r.EventId == NotificationCatalog.NodeOffline).Threshold, Is.Null);
            });
        }

        void Suppressed_WhenNodeOffline_ShouldMuteOtherEventsOfThatNodeOnly()
        {
            var offline = new HashSet<string>(StringComparer.Ordinal) { "pve1" };

            Assert.Multiple(() =>
            {
                Assert.That(NotificationCatalog.Suppressed(NotificationCatalog.HostAbove, "pve1", offline), Is.True);
                Assert.That(NotificationCatalog.Suppressed(NotificationCatalog.NodeOffline, "pve1", offline), Is.False);
                Assert.That(NotificationCatalog.Suppressed(NotificationCatalog.HostAbove, "pve2", offline), Is.False);
            });
        }

        void Threshold_WhenRuleHasNoOwnValue_ShouldTakeDefaultOfItsKind()
        {
            var def = Def(NotificationCatalog.NodeOffline);
            var rule = NotificationCatalog.Default(def);

            Assert.Multiple(() =>
            {
                Assert.That(NotificationCatalog.Threshold(def, rule, _Defaults), Is.EqualTo(1));
                Assert.That(NotificationCatalog.Threshold(def, rule with { Threshold = 5 }, _Defaults), Is.EqualTo(5));
            });
        }

        void Targets_WhenSystemChosenButNotConfigured_ShouldKeepOnlyConfigured()
        {
            var rule = new NotificationRuleDto { EventId = "x", Immediate = true, Systems = [IntegrationType.Smtp, IntegrationType.Teams] };

            Assert.Multiple(() =>
            {
                Assert.That(NotificationCatalog.Targets(rule, [IntegrationType.Teams]), Is.EqualTo(new[] { IntegrationType.Teams }));
                Assert.That(NotificationCatalog.Targets(rule with { Immediate = false }, [IntegrationType.Teams]), Is.Empty);
            });
        }

        void OfHealthCheck_WhenInactiveStorage_ShouldGiveStorageEvent() =>
            Assert.Multiple(() =>
            {
                Assert.That(NotificationCatalog.OfHealthCheck(HealthCheckIds.SharedStorageInactive)?.Id, Is.EqualTo(NotificationCatalog.StorageUnreachable));
                Assert.That(NotificationCatalog.OfHealthCheck(HealthCheckIds.PbsStorageInactive)?.Id, Is.EqualTo(NotificationCatalog.StorageUnreachable));
            });

        void ThresholdText_WhenKindAndValue_ShouldGiveShortText(NotificationThresholdKind kind, int value, string expected) =>
            Assert.That(NotificationCatalog.ThresholdText(kind, value), Is.EqualTo(expected));

        void ThresholdRefusal_WhenOutOfBounds_ShouldRefuse(NotificationThresholdKind kind, int value, bool refused) =>
            Assert.That(NotificationCatalog.ThresholdRefusal(kind, value), refused ? Is.Not.Null : Is.Null);

        void OfHealthCheck_WhenPeakCheck_ShouldGiveHostAbove() =>
            Assert.That(NotificationCatalog.OfHealthCheck(HealthCheckIds.NodePeakCpu)?.Id, Is.EqualTo(NotificationCatalog.HostAbove));
    }
}
