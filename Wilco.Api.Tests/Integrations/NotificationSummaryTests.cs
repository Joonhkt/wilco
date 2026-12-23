using Entities.Models;
using Wilco.Api.Integrations;

namespace Wilco.Api.Tests.Integrations;

[TestFixture]
public sealed class NotificationSummaryTests
{
    private static readonly DateTimeOffset _From = new(2026, 9, 5, 8, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Build_WhenCountsGiven_ShouldSumPerChannelAndInTotal", Build_WhenCountsGiven_ShouldSumPerChannelAndInTotal),
            ("Build_WhenJournalEmpty_ShouldListEveryChannelAtZero", Build_WhenJournalEmpty_ShouldListEveryChannelAtZero),
            ("For_WhenChannelMissing_ShouldAnswerZero", For_WhenChannelMissing_ShouldAnswerZero),
            ("IsTest_WhenRowIsAChannelTest_ShouldStayOutOfTheCounters", IsTest_WhenRowIsAChannelTest_ShouldStayOutOfTheCounters),
            ("Start_WhenDaysGiven_ShouldGoBackAtLeastOneDay (30, 30)", () => Start_WhenDaysGiven_ShouldGoBackAtLeastOneDay(30, 30)),
            ("Start_WhenDaysGiven_ShouldGoBackAtLeastOneDay (0, 1)", () => Start_WhenDaysGiven_ShouldGoBackAtLeastOneDay(0, 1)),
            ("Start_WhenDaysGiven_ShouldGoBackAtLeastOneDay (-5, 1)", () => Start_WhenDaysGiven_ShouldGoBackAtLeastOneDay(-5, 1)));

        void IsTest_WhenRowIsAChannelTest_ShouldStayOutOfTheCounters()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NotificationSummary.IsTest(AuditEntityTypes.Integration), Is.True, "essai d'un webhook, du mail, de Teams ou d'Odoo");
                Assert.That(NotificationSummary.IsTest(null), Is.False, "notification sans objet : comptée");
                Assert.That(NotificationSummary.IsTest(AuditEntityTypes.Node), Is.False, "vraie alerte : comptée");
            });
        }

        void Build_WhenCountsGiven_ShouldSumPerChannelAndInTotal()
        {
            var summary = NotificationSummary.Build(30, _From,
            [
                (NotificationChannel.Odoo, NotificationStatus.Sent, 12), (NotificationChannel.Email, NotificationStatus.Sent, 80),
                (NotificationChannel.Email, NotificationStatus.Sent, 6), (NotificationChannel.Email, NotificationStatus.Failed, 3),
                (NotificationChannel.Teams, NotificationStatus.Disabled, 18), (NotificationChannel.Teams, NotificationStatus.Failed, -4),
                (NotificationChannel.Webhook, NotificationStatus.Sent, 27), (NotificationChannel.Webhook, NotificationStatus.Failed, 5)
            ]);

            Assert.Multiple(() =>
            {
                Assert.That(summary.For(NotificationChannel.Email),
                    Is.EqualTo(new NotificationChannelCountDto { Channel = NotificationChannel.Email, Sent = 86, Failed = 3 }));
                Assert.That(summary.For(NotificationChannel.Teams).Disabled, Is.EqualTo(18));
                Assert.That(summary.For(NotificationChannel.Teams).Failed, Is.Zero, "un nombre négatif est ignoré");
                Assert.That(summary.For(NotificationChannel.Odoo).Sent, Is.EqualTo(12));
                Assert.That((summary.Sent, summary.Failed, summary.Disabled), Is.EqualTo((98, 3, 18)), "le bandeau = la somme des tuiles : les webhooks n'y entrent pas");
            });
        }

        void Build_WhenJournalEmpty_ShouldListEveryChannelAtZero()
        {
            var summary = NotificationSummary.Build(30, _From, []);

            Assert.Multiple(() =>
            {
                Assert.That(summary.Days, Is.EqualTo(30));
                Assert.That(summary.From, Is.EqualTo(_From));
                Assert.That(summary.Channels.Select(c => c.Channel), Is.EqualTo(new[]
                {
                    NotificationChannel.Email, NotificationChannel.Teams, NotificationChannel.Odoo, NotificationChannel.Webhook
                }));
                Assert.That(summary.Sent + summary.Failed + summary.Disabled, Is.Zero);
            });
        }

        void For_WhenChannelMissing_ShouldAnswerZero()
        {
            var summary = new NotificationSummaryDto();

            Assert.That(summary.For(NotificationChannel.Teams), Is.EqualTo(new NotificationChannelCountDto { Channel = NotificationChannel.Teams }));
        }

        void Start_WhenDaysGiven_ShouldGoBackAtLeastOneDay(int days, int expected)
        {
            var now = new DateTimeOffset(2026, 10, 5, 8, 0, 0, TimeSpan.Zero);

            Assert.That(NotificationSummary.Start(now, days), Is.EqualTo(now.AddDays(-expected)));
        }
    }
}
