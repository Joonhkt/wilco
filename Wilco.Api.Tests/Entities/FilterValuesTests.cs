using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Multi-value filters of the job history and the audit log: the old single-value parameter and the list add up,
///     and both validation layers (interface and API) bound the number and length of values.
/// </summary>
[TestFixture]
public sealed class FilterValuesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Audit_WhenDatacenterFilterHasTooManyOrTooLongValues_ShouldRefuse", Audit_WhenDatacenterFilterHasTooManyOrTooLongValues_ShouldRefuse),
            ("Audit_WhenAFilterHasTooManyValuesOrATooLongValue_ShouldRefuse", Audit_WhenAFilterHasTooManyValuesOrATooLongValue_ShouldRefuse),
            ("Merge_ShouldJoinTheSingleValueAndTheListWithoutBlanksOrDuplicates", Merge_ShouldJoinTheSingleValueAndTheListWithoutBlanksOrDuplicates),
            ("SearchThreshold_ShouldBePublicWithEightValuesByDefault", SearchThreshold_ShouldBePublicWithEightValuesByDefault),
            ("Jobs_WhenAFilterHasTooManyValues_ShouldRefuse", Jobs_WhenAFilterHasTooManyValues_ShouldRefuse),
            ("Merge_OfAnEnumeration_ShouldJoinTheSingleValueAndTheList", Merge_OfAnEnumeration_ShouldJoinTheSingleValueAndTheList),
            ("Jobs_WhenSeveralValuesAreReasonable_ShouldAccept", Jobs_WhenSeveralValuesAreReasonable_ShouldAccept),
            ("Audit_WhenSeveralValuesAreReasonable_ShouldAccept", Audit_WhenSeveralValuesAreReasonable_ShouldAccept),
            ("Jobs_WhenAValueOfTheListIsTooLong_ShouldRefuse", Jobs_WhenAValueOfTheListIsTooLong_ShouldRefuse));

        void Audit_WhenDatacenterFilterHasTooManyOrTooLongValues_ShouldRefuse()
        {
            var tooMany = Enumerable.Range(0, HistoryValidator.MaxFilterValues + 1).Select(i => $"dc-{i}").ToList();
            var tooLong = new string('d', HistoryValidator.MaxTextLength + 1);

            Assert.Multiple(() =>
            {
                Assert.That(HistoryValidator.Audit(new AuditQuery { DatacenterIds = ["dc-a", "pbs-1"] }), Is.Null);
                Assert.That(HistoryValidator.Audit(new AuditQuery { DatacenterIds = tooMany }),
                    Does.Contain(HistoryValidator.MaxFilterValues.ToString(CultureInfo.InvariantCulture)));
                Assert.That(HistoryValidator.Audit(new AuditQuery { DatacenterIds = tooMany.Take(HistoryValidator.MaxFilterValues).ToList() }), Is.Null);
                Assert.That(HistoryValidator.Audit(new AuditQuery { DatacenterIds = ["dc-a", tooLong] }), Is.EqualTo(Messages.Jobs_Validation_Text));
                Assert.That(HistoryValidator.Audit(new AuditQuery { DatacenterId = tooLong }), Is.EqualTo(Messages.Jobs_Validation_Text), "l'ancien paramètre aussi");
            });
        }

        void Audit_WhenAFilterHasTooManyValuesOrATooLongValue_ShouldRefuse()
        {
            var tooMany = Enumerable.Range(0, HistoryValidator.MaxFilterValues + 1).Select(i => $"Action{i}").ToList();

            Assert.Multiple(() =>
            {
                Assert.That(HistoryValidator.Audit(new AuditQuery { Actions = tooMany }), Is.Not.Null);
                Assert.That(HistoryValidator.Audit(new AuditQuery { EntityTypes = [new string('e', HistoryValidator.MaxTextLength + 1)] }),
                    Is.EqualTo(Messages.Jobs_Validation_Text));
                Assert.That(HistoryValidator.Audit(new AuditQuery { Action = new string('a', HistoryValidator.MaxTextLength + 1) }),
                    Is.EqualTo(Messages.Jobs_Validation_Text), "l'ancien paramètre aussi");
            });
        }

        void Merge_ShouldJoinTheSingleValueAndTheListWithoutBlanksOrDuplicates()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FilterValues.Merge("Start", [" Stop ", "Start", "", null, "Reboot"]), Is.EqualTo(new[] { "Start", "Stop", "Reboot" }));
                Assert.That(FilterValues.Merge(null, null), Is.Empty);
                Assert.That(FilterValues.Merge("  ", []), Is.Empty);
                Assert.That(FilterValues.Merge("start", ["Start"]), Has.Count.EqualTo(2), "comparaison exacte, comme la base");
            });
        }

        void SearchThreshold_ShouldBePublicWithEightValuesByDefault()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ListSettings.SearchThreshold.Key, Is.EqualTo("interface.listes.recherche"));
                Assert.That(ListSettings.SearchThreshold.Default, Is.EqualTo("8"));
                Assert.That(ListSettings.SearchThreshold.Public, Is.True, "lu par l'interface de toute personne connectée");
                Assert.That(SettingsCatalog.Find(ListSettings.SearchThreshold.Key), Is.SameAs(ListSettings.SearchThreshold));
            });
        }

        void Jobs_WhenAFilterHasTooManyValues_ShouldRefuse()
        {
            var tooMany = Enumerable.Range(0, HistoryValidator.MaxFilterValues + 1).Select(i => $"dc-{i}").ToList();

            Assert.Multiple(() =>
            {
                Assert.That(HistoryValidator.Jobs(new JobQuery { DatacenterIds = tooMany }), Does.Contain(HistoryValidator.MaxFilterValues.ToString(CultureInfo.InvariantCulture)));
                Assert.That(HistoryValidator.Jobs(new JobQuery { DatacenterIds = tooMany.Take(HistoryValidator.MaxFilterValues).ToList() }), Is.Null);
            });
        }

        void Merge_OfAnEnumeration_ShouldJoinTheSingleValueAndTheList()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FilterValues.Merge<JobState>(JobState.Ok, [JobState.Error, JobState.Ok]), Is.EqualTo(new[] { JobState.Ok, JobState.Error }));
                Assert.That(FilterValues.Merge<JobState>(null, null), Is.Empty);
            });
        }

        void Jobs_WhenSeveralValuesAreReasonable_ShouldAccept() =>
            Assert.That(HistoryValidator.Jobs(new JobQuery
            {
                Tools = [ToolIds.Evacuate, "labo"], States = [JobState.Error, JobState.Interrupted], DatacenterIds = ["dc-a", "dc-b"]
            }), Is.Null);

        void Audit_WhenSeveralValuesAreReasonable_ShouldAccept() =>
            Assert.That(HistoryValidator.Audit(new AuditQuery
            {
                Modules = ["Snapshots", "Sécurité"], Actions = [AuditActions.Start, AuditActions.Stop], EntityTypes = [AuditEntityTypes.VirtualMachine]
            }), Is.Null);

        void Jobs_WhenAValueOfTheListIsTooLong_ShouldRefuse() =>
            Assert.That(HistoryValidator.Jobs(new JobQuery { Tools = ["labo", new string('t', HistoryValidator.MaxTextLength + 1)] }),
                Is.EqualTo(Messages.Jobs_Validation_Text));
    }
}
