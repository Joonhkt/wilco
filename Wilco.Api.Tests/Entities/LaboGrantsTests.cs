using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class LaboGrantsTests
{
    private static readonly TimeSpan _Paris = TimeSpan.FromHours(2);
    private static readonly DateTimeOffset _Now = new(2026, 10, 4, 12, 0, 0, _Paris);

    private static LaboExtensionRequestDto Request(int expiresInDays, int graceDays = 7, int extensionDays = 30, int reminderDays = 3, bool exists = true) => new()
    {
        Id = 1,
        EnvironmentName = "compil",
        RequesterName = "Julie Martin",
        EnvironmentExists = exists,
        ExpiresAt = _Now.AddDays(expiresInDays),
        DeleteAt = _Now.AddDays(expiresInDays + graceDays),
        ExtensionDays = extensionDays,
        ReminderDays = reminderDays
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("History_ShouldPutTheLatestNewsFirst", History_ShouldPutTheLatestNewsFirst),
            ("Effect_WhenNotExpired_ShouldExtendFromTheCurrentExpiryAndKeepTheGrace", Effect_WhenNotExpired_ShouldExtendFromTheCurrentExpiryAndKeepTheGrace),
            ("Effect_ShouldPlaceTheDatesOnTheTimelineWithTheLastOneAtItsWidth", Effect_ShouldPlaceTheDatesOnTheTimelineWithTheLastOneAtItsWidth),
            ("Effect_WhenAlreadyExpired_ShouldStartFromNow", Effect_WhenAlreadyExpired_ShouldStartFromNow),
            ("Effect_WhenTheEnvironmentIsGoneOrHasNoDates_ShouldBeNull", Effect_WhenTheEnvironmentIsGoneOrHasNoDates_ShouldBeNull),
            ("Effect_ShouldDescribeTheTimelineForAScreenReader", Effect_ShouldDescribeTheTimelineForAScreenReader),
            ("Effect_ShouldWarnWithinTheReminderDays (3, true)", () => Effect_ShouldWarnWithinTheReminderDays(3, true)),
            ("Effect_ShouldWarnWithinTheReminderDays (4, false)", () => Effect_ShouldWarnWithinTheReminderDays(4, false)),
            ("""Ago_ShouldCountCalendarDays (0, "aujourd'hui")""", () => Ago_ShouldCountCalendarDays(0, "aujourd'hui")),
            ("""Ago_ShouldCountCalendarDays (1, "hier")""", () => Ago_ShouldCountCalendarDays(1, "hier")),
            ("""Ago_ShouldCountCalendarDays (6, "il y a 6 j")""", () => Ago_ShouldCountCalendarDays(6, "il y a 6 j")),
            ("""ShortAuthor_ShouldKeepThePartBeforeTheAt ("amartin@example.com", "amartin")""", () => ShortAuthor_ShouldKeepThePartBeforeTheAt("amartin@example.com", "amartin")),
            ("""ShortAuthor_ShouldKeepThePartBeforeTheAt ("planificateur du labo", "planificateur du labo")""", () => ShortAuthor_ShouldKeepThePartBeforeTheAt("planificateur du labo", "planificateur du labo")),
            ("""ShortAuthor_ShouldKeepThePartBeforeTheAt (null, "")""", () => ShortAuthor_ShouldKeepThePartBeforeTheAt(null, "")));

        void History_ShouldPutTheLatestNewsFirst()
        {
            var requests = new[]
            {
                new LaboExtensionRequestDto { Id = 1, CreatedAt = _Now.AddDays(-10), DecidedAt = _Now.AddDays(-1), State = LaboExtensionState.Granted },
                new LaboExtensionRequestDto { Id = 2, CreatedAt = _Now.AddDays(-2), State = LaboExtensionState.Pending },
                new LaboExtensionRequestDto { Id = 3, CreatedAt = _Now.AddDays(-5), DecidedAt = _Now.AddDays(-4), State = LaboExtensionState.Refused }
            };

            Assert.That(LaboGrants.History(requests).Select(r => r.Id), Is.EqualTo(new long[] { 1, 3 }), "la demande en attente reste dans « Demandes », pas dans l'historique");
        }

        void Effect_WhenNotExpired_ShouldExtendFromTheCurrentExpiryAndKeepTheGrace()
        {
            var effect = LaboGrants.Effect(_Now, Request(9))!;

            Assert.That(effect.NewExpiresAt, Is.EqualTo(_Now.AddDays(39)));
            Assert.That(effect.NewDeleteAt, Is.EqualTo(_Now.AddDays(46)));
            Assert.That(effect.From, Is.EqualTo(_Now.AddDays(9)));
            Assert.That(effect.Days, Is.EqualTo(30));
            Assert.That(effect.ExpiresSoon, Is.False);
        }

        void Effect_ShouldPlaceTheDatesOnTheTimelineWithTheLastOneAtItsWidth()
        {
            var effect = LaboGrants.Effect(_Now, Request(9))!;

            Assert.That(effect.NewDeletePercent, Is.EqualTo(LaboGrants.TimelineWidth));
            Assert.That(effect.ExpiresPercent, Is.EqualTo(Math.Round(9.0 / 46 * 90, 1)));
            Assert.That(effect.DeletePercent, Is.EqualTo(Math.Round(16.0 / 46 * 90, 1)));
            Assert.That(effect.NewExpiresPercent, Is.EqualTo(Math.Round(39.0 / 46 * 90, 1)));
        }

        void Effect_WhenAlreadyExpired_ShouldStartFromNow()
        {
            var effect = LaboGrants.Effect(_Now, Request(-2))!;

            Assert.That(effect.From, Is.EqualTo(_Now));
            Assert.That(effect.NewExpiresAt, Is.EqualTo(_Now.AddDays(30)));
            Assert.That(effect.ExpiresPercent, Is.Zero);
            Assert.That(effect.ExpiresSoon, Is.True);
        }

        void Effect_WhenTheEnvironmentIsGoneOrHasNoDates_ShouldBeNull()
        {
            Assert.That(LaboGrants.Effect(_Now, Request(9, exists: false)), Is.Null);
            Assert.That(LaboGrants.Effect(_Now, Request(9) with { ExpiresAt = null }), Is.Null);
            Assert.That(LaboGrants.Effect(_Now, Request(9, extensionDays: 0)), Is.Null);
        }

        void Effect_ShouldDescribeTheTimelineForAScreenReader() =>
            Assert.That(LaboGrants.Effect(_Now, Request(9))!.Description,
                Is.EqualTo("Aujourd'hui : expiration le 13/10, suppression le 20/10 ; après accord : expiration le 12/11, suppression le 19/11"));

        void Effect_ShouldWarnWithinTheReminderDays(int expiresInDays, bool soon) =>
            Assert.That(LaboGrants.Effect(_Now, Request(expiresInDays))!.ExpiresSoon, Is.EqualTo(soon));

        void Ago_ShouldCountCalendarDays(int daysAgo, string expected) =>
            Assert.That(LaboGrants.Ago(_Now, _Now.AddDays(-daysAgo)), Is.EqualTo(expected));

        void ShortAuthor_ShouldKeepThePartBeforeTheAt(string? author, string expected) =>
            Assert.That(LaboGrants.ShortAuthor(author), Is.EqualTo(expected));
    }
}
