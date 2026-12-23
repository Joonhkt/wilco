using Entities.Models;
using Entities.Resources;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class HistoryValidatorTests
{
    private static readonly DateTimeOffset _Day = new(2026, 10, 3, 0, 0, 0, TimeSpan.FromHours(2));

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Notifications_WhenPeriodInvertedSearchTooLongOrTooManyValues_ShouldRefuse", Notifications_WhenPeriodInvertedSearchTooLongOrTooManyValues_ShouldRefuse),
            ("Audit_WhenCorrelationOrUserIsTooLong_ShouldRefuse", Audit_WhenCorrelationOrUserIsTooLong_ShouldRefuse),
            ("Jobs_WhenATextFilterIsTooLong_ShouldRefuse", Jobs_WhenATextFilterIsTooLong_ShouldRefuse),
            ("Jobs_WhenPeriodIsInvertedOrEmpty_ShouldRefuse", Jobs_WhenPeriodIsInvertedOrEmpty_ShouldRefuse),
            ("Notifications_WhenFiltersAreReasonable_ShouldAccept", Notifications_WhenFiltersAreReasonable_ShouldAccept),
            ("Jobs_WhenFiltersAreReasonable_ShouldAccept", Jobs_WhenFiltersAreReasonable_ShouldAccept),
            ("Audit_WhenPeriodIsInverted_ShouldRefuse", Audit_WhenPeriodIsInverted_ShouldRefuse));

        void Notifications_WhenPeriodInvertedSearchTooLongOrTooManyValues_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(HistoryValidator.Notifications(new NotificationQuery { From = _Day, To = _Day.AddHours(-1) }), Is.EqualTo(Messages.Jobs_Validation_Period));
                Assert.That(HistoryValidator.Notifications(new NotificationQuery { Search = new string('a', HistoryValidator.MaxTextLength + 1) }),
                    Is.EqualTo(Messages.Notifications_Validation_Text));
                Assert.That(HistoryValidator.Notifications(new NotificationQuery
                {
                    Channels = Enumerable.Repeat(NotificationChannel.Email, HistoryValidator.MaxFilterValues + 1).ToList()
                }), Is.Not.Null);
            });
        }

        void Audit_WhenCorrelationOrUserIsTooLong_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(HistoryValidator.Audit(new AuditQuery { CorrelationId = new string('c', HistoryValidator.MaxCorrelationLength + 1) }),
                    Is.EqualTo(Messages.Jobs_Validation_Correlation));
                Assert.That(HistoryValidator.Audit(new AuditQuery { User = new string('u', HistoryValidator.MaxTextLength + 1) }),
                    Is.EqualTo(Messages.Jobs_Validation_Text));
                Assert.That(HistoryValidator.Audit(new AuditQuery { CorrelationId = "semaphore-1234", User = "alice@example.com" }), Is.Null);
            });
        }

        void Jobs_WhenATextFilterIsTooLong_ShouldRefuse()
        {
            var tooLong = new string('a', HistoryValidator.MaxTextLength + 1);

            Assert.Multiple(() =>
            {
                Assert.That(HistoryValidator.Jobs(new JobQuery { Search = tooLong }), Is.EqualTo(Messages.Jobs_Validation_Text));
                Assert.That(HistoryValidator.Jobs(new JobQuery { RequestedBy = tooLong }), Is.EqualTo(Messages.Jobs_Validation_Text));
                Assert.That(HistoryValidator.Jobs(new JobQuery { Search = new string('a', HistoryValidator.MaxTextLength) }), Is.Null);
            });
        }

        void Jobs_WhenPeriodIsInvertedOrEmpty_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(HistoryValidator.Jobs(new JobQuery { From = _Day.AddDays(1), To = _Day }), Is.EqualTo(Messages.Jobs_Validation_Period));
                Assert.That(HistoryValidator.Jobs(new JobQuery { From = _Day, To = _Day }), Is.EqualTo(Messages.Jobs_Validation_Period));
                Assert.That(HistoryValidator.Jobs(new JobQuery { From = _Day }), Is.Null, "période ouverte");
            });
        }

        void Notifications_WhenFiltersAreReasonable_ShouldAccept() =>
            Assert.That(HistoryValidator.Notifications(new NotificationQuery
            {
                Channels = [NotificationChannel.Email, NotificationChannel.Odoo], Statuses = [NotificationStatus.Failed], Search = "vm-build",
                From = _Day, To = _Day.AddDays(1)
            }), Is.Null);

        void Jobs_WhenFiltersAreReasonable_ShouldAccept() =>
            Assert.That(HistoryValidator.Jobs(new JobQuery
            {
                Tool = ToolIds.Evacuate, State = JobState.Interrupted, RequestedBy = "alice", Search = "pve-node-03", From = _Day, To = _Day.AddDays(1)
            }), Is.Null);

        void Audit_WhenPeriodIsInverted_ShouldRefuse() =>
            Assert.That(HistoryValidator.Audit(new AuditQuery { From = _Day, To = _Day.AddHours(-1) }), Is.EqualTo(Messages.Jobs_Validation_Period));
    }
}
