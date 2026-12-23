extern alias WilcoWeb;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class IntegrationOverviewTests
{
    private static readonly DateTimeOffset _At = new(2026, 10, 2, 10, 14, 0, TimeSpan.Zero);

    private static IntegrationDto Ready(IntegrationType type = IntegrationType.Smtp, bool? lastTest = null) => new()
    {
        Type = type, Enabled = true, Configured = true, Url = "smtp.office365.com", Username = "wilco", HasSecret = true, UpdatedAt = _At,
        UpdatedBy = "am@example.com", LastTestAt = lastTest is null ? null : _At, LastTestSuccess = lastTest
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ToRequest_WhenToggled_ShouldKeepSettingsAndStoredSecret", ToRequest_WhenToggled_ShouldKeepSettingsAndStoredSecret),
            ("Note_WhenSeveralApply_ShouldFollowPriority", Note_WhenSeveralApply_ShouldFollowPriority),
            ("Channel_WhenNotificationType_ShouldMapItsChannel", Channel_WhenNotificationType_ShouldMapItsChannel),
            ("KeyOf_WhenGatus_ShouldHaveNoAssistantSoTheTileOpensItsSettings", KeyOf_WhenGatus_ShouldHaveNoAssistantSoTheTileOpensItsSettings),
            ("Note_WhenConnectorSkipsCertificate_ShouldWarnBeforeTheSuccessfulTest", Note_WhenConnectorSkipsCertificate_ShouldWarnBeforeTheSuccessfulTest),
            ("PrimaryAction_WhenReady_ShouldTestOtherwiseConfigure", PrimaryAction_WhenReady_ShouldTestOtherwiseConfigure),
            ("GuacamoleFigures_WhenSessionsOpen_ShouldCountConnectionsAndSessions", GuacamoleFigures_WhenSessionsOpen_ShouldCountConnectionsAndSessions),
            ("UptimeFigures_WhenOneDown_ShouldCountMonitorsAndDownOnes", UptimeFigures_WhenOneDown_ShouldCountMonitorsAndDownOnes),
            ("Author_WhenBackgroundSend_ShouldSayAutomatic", Author_WhenBackgroundSend_ShouldSayAutomatic),
            ("SplitList_WhenLinesCommasOrSemicolons_ShouldTrimAndDropEmpty", SplitList_WhenLinesCommasOrSemicolons_ShouldTrimAndDropEmpty),
            ("ShortDate_WhenSetOrNever_ShouldFormatToTheMinuteOrBeEmpty", ShortDate_WhenSetOrNever_ShouldFormatToTheMinuteOrBeEmpty),
            ("ToRequest_WhenTeams_ShouldNotSendTheDisplayedHost", ToRequest_WhenTeams_ShouldNotSendTheDisplayedHost),
            ("ChannelFigure_WhenConfigured_ShouldCountSentNotifications", ChannelFigure_WhenConfigured_ShouldCountSentNotifications),
            ("ChannelFigure_WhenInactiveWithDisabledEntries_ShouldCountThem", ChannelFigure_WhenInactiveWithDisabledEntries_ShouldCountThem),
            ("ChannelFigure_WhenInactiveWithoutDisabledEntries_ShouldShowSent", ChannelFigure_WhenInactiveWithoutDisabledEntries_ShouldShowSent),
            ("DisabledShown_WhenSomeChannelsAreConfigured_ShouldCountOnlyTheUnconfiguredOnes", DisabledShown_WhenSomeChannelsAreConfigured_ShouldCountOnlyTheUnconfiguredOnes),
            ("Health_WhenNeverSaved_ShouldBeOff", Health_WhenNeverSaved_ShouldBeOff),
            ("Health_WhenDisabled_ShouldBeOffEvenIfLastTestFailed", Health_WhenDisabled_ShouldBeOffEvenIfLastTestFailed),
            ("Health_WhenLastTestFailed_ShouldBeFailed", Health_WhenLastTestFailed_ShouldBeFailed),
            ("Health_WhenSecretUnreadable_ShouldBeFailed", Health_WhenSecretUnreadable_ShouldBeFailed),
            ("Health_WhenEnabledButIncomplete_ShouldBeWarning", Health_WhenEnabledButIncomplete_ShouldBeWarning),
            ("Health_WhenReadyAndNotFailed_ShouldBeOk (null)", () => Health_WhenReadyAndNotFailed_ShouldBeOk(null)),
            ("Health_WhenReadyAndNotFailed_ShouldBeOk (true)", () => Health_WhenReadyAndNotFailed_ShouldBeOk(true)),
            ("""Host_WhenAddressOrPlainValue_ShouldKeepTheHostOnly ("http://odoo.example.com:8090/odoo", "odoo.example.com")""", () => Host_WhenAddressOrPlainValue_ShouldKeepTheHostOnly("http://odoo.example.com:8090/odoo", "odoo.example.com")),
            ("""Host_WhenAddressOrPlainValue_ShouldKeepTheHostOnly ("https://kuma.example/status", "kuma.example")""", () => Host_WhenAddressOrPlainValue_ShouldKeepTheHostOnly("https://kuma.example/status", "kuma.example")),
            ("""Host_WhenAddressOrPlainValue_ShouldKeepTheHostOnly ("teams.example.com", "teams.example.com")""", () => Host_WhenAddressOrPlainValue_ShouldKeepTheHostOnly("teams.example.com", "teams.example.com")),
            ("""Host_WhenAddressOrPlainValue_ShouldKeepTheHostOnly (" it@example.com ", "it@example.com")""", () => Host_WhenAddressOrPlainValue_ShouldKeepTheHostOnly(" it@example.com ", "it@example.com")),
            ("""Host_WhenAddressOrPlainValue_ShouldKeepTheHostOnly (null, "")""", () => Host_WhenAddressOrPlainValue_ShouldKeepTheHostOnly(null, "")),
            ("TestAddress_WhenLocalLoginIsNotAMail_ShouldTakeTheAccountMail", TestAddress_WhenLocalLoginIsNotAMail_ShouldTakeTheAccountMail),
            ("""DisabledLabel_WhenCounted_ShouldSayNotSentAndAgree (1, "non envoyée (canal coupé)")""", () => DisabledLabel_WhenCounted_ShouldSayNotSentAndAgree(1, "non envoyée (canal coupé)")),
            ("""DisabledLabel_WhenCounted_ShouldSayNotSentAndAgree (4, "non envoyées (canal coupé)")""", () => DisabledLabel_WhenCounted_ShouldSayNotSentAndAgree(4, "non envoyées (canal coupé)")));

        void ToRequest_WhenToggled_ShouldKeepSettingsAndStoredSecret()
        {
            var smtp = Ready() with { Port = 587, Options = new IntegrationOptions { FromAddress = "wilco@example.com", ItRecipients = ["it@example.com"] } };

            var request = IntegrationOverview.ToRequest(smtp, enabled: false);

            Assert.Multiple(() =>
            {
                Assert.That(request.Enabled, Is.False);
                Assert.That(request.Url, Is.EqualTo("smtp.office365.com"));
                Assert.That(request.Port, Is.EqualTo(587));
                Assert.That(request.Username, Is.EqualTo("wilco"));
                Assert.That(request.Secret, Is.Null, "secret vide : celui enregistré est gardé");
                Assert.That(request.ClearSecret, Is.False);
                Assert.That(request.Options, Is.SameAs(smtp.Options));
            });
        }

        void Note_WhenSeveralApply_ShouldFollowPriority()
        {
            Assert.Multiple(() =>
            {
                Assert.That(IntegrationOverview.Note(new IntegrationDto()), Is.EqualTo(IntegrationNote.NotConfigured));
                Assert.That(IntegrationOverview.Note(Ready(lastTest: false) with { Enabled = false }), Is.EqualTo(IntegrationNote.Disabled));
                Assert.That(IntegrationOverview.Note(Ready(lastTest: false) with { SecretUnreadable = true }), Is.EqualTo(IntegrationNote.SecretUnreadable));
                Assert.That(IntegrationOverview.Note(Ready(lastTest: false) with { Configured = false }), Is.EqualTo(IntegrationNote.Incomplete));
                Assert.That(IntegrationOverview.Note(Ready(lastTest: false)), Is.EqualTo(IntegrationNote.TestFailed));
                Assert.That(IntegrationOverview.Note(Ready(lastTest: true)), Is.EqualTo(IntegrationNote.TestSucceeded));
                Assert.That(IntegrationOverview.Note(Ready()), Is.EqualTo(IntegrationNote.NeverTested));
            });
        }

        void KeyOf_WhenGatus_ShouldHaveNoAssistantSoTheTileOpensItsSettings()
        {
            // The tile only opens a wizard if the type has one (otherwise "Set up" and the switch had no effect).
            Assert.Multiple(() =>
            {
                Assert.That(WilcoWeb::Wilco.Pages.Integrations.IntegrationAssistant.KeyOf(IntegrationType.Gatus), Is.Null);
                Assert.That(WilcoWeb::Wilco.Pages.Integrations.IntegrationAssistant.KeyOf(IntegrationType.UptimeKuma), Is.Not.Null);
            });
        }

        void Channel_WhenNotificationType_ShouldMapItsChannel()
        {
            Assert.Multiple(() =>
            {
                Assert.That(IntegrationOverview.Channel(IntegrationType.Smtp), Is.EqualTo(NotificationChannel.Email));
                Assert.That(IntegrationOverview.Channel(IntegrationType.Teams), Is.EqualTo(NotificationChannel.Teams));
                Assert.That(IntegrationOverview.Channel(IntegrationType.Odoo), Is.EqualTo(NotificationChannel.Odoo));
                Assert.That(IntegrationOverview.Channel(IntegrationType.Semaphore), Is.Null);
            });
        }

        void Note_WhenConnectorSkipsCertificate_ShouldWarnBeforeTheSuccessfulTest()
        {
            var guacamole = Ready(IntegrationType.Guacamole, lastTest: true) with { Options = new IntegrationOptions { SkipTlsVerification = true } };

            Assert.Multiple(() =>
            {
                Assert.That(IntegrationOverview.Note(guacamole), Is.EqualTo(IntegrationNote.InsecureTls));
                Assert.That(IntegrationOverview.Note(guacamole with { LastTestSuccess = false }), Is.EqualTo(IntegrationNote.TestFailed));
                Assert.That(IntegrationOverview.Health(guacamole), Is.EqualTo(IntegrationHealth.Ok));
            });
        }

        void PrimaryAction_WhenReady_ShouldTestOtherwiseConfigure()
        {
            Assert.Multiple(() =>
            {
                Assert.That(IntegrationOverview.PrimaryAction(Ready(lastTest: true)), Is.EqualTo(IntegrationPrimaryAction.Test));
                Assert.That(IntegrationOverview.PrimaryAction(Ready(lastTest: false)), Is.EqualTo(IntegrationPrimaryAction.Configure));
                Assert.That(IntegrationOverview.PrimaryAction(new IntegrationDto { Type = IntegrationType.Odoo }), Is.EqualTo(IntegrationPrimaryAction.Configure));
            });
        }

        void GuacamoleFigures_WhenSessionsOpen_ShouldCountConnectionsAndSessions()
        {
            GuacamoleConnectionDto[] connections =
            [
                new() { Identifier = "1", ActiveConnections = 2 }, new() { Identifier = "2" }, new() { Identifier = "3", ActiveConnections = 1 },
                new() { Identifier = "4", ActiveConnections = -1 }
            ];

            Assert.That(IntegrationOverview.GuacamoleFigures(connections), Is.EqualTo((4, 3)));
        }

        void UptimeFigures_WhenOneDown_ShouldCountMonitorsAndDownOnes()
        {
            UptimeMonitorDto[] monitors =
            [
                new() { Id = 1, Status = UptimeStatus.Up }, new() { Id = 2, Status = UptimeStatus.Down }, new() { Id = 3, Status = UptimeStatus.Pending },
                new() { Id = 4 }
            ];

            Assert.That(IntegrationOverview.UptimeFigures(monitors), Is.EqualTo((4, 1)));
        }

        void Author_WhenBackgroundSend_ShouldSayAutomatic()
        {
            Assert.Multiple(() =>
            {
                Assert.That(IntegrationOverview.Author(IntegrationOverview.SystemAuthor), Is.EqualTo("Automatique"));
                Assert.That(IntegrationOverview.Author("julie.martin"), Is.EqualTo("julie.martin"));
            });
        }

        void ToRequest_WhenTeams_ShouldNotSendTheDisplayedHost()
        {
            var teams = Ready(IntegrationType.Teams) with { Url = "prod-12.westeurope.logic.azure.com" };

            Assert.That(IntegrationOverview.ToRequest(teams, enabled: true).Url, Is.Empty);
        }

        void ChannelFigure_WhenConfigured_ShouldCountSentNotifications()
        {
            var counts = new NotificationChannelCountDto { Channel = NotificationChannel.Email, Sent = 86, Failed = 2, Disabled = 4 };

            Assert.That(IntegrationOverview.ChannelFigure(Ready(), counts), Is.EqualTo((86, false)));
        }

        void ChannelFigure_WhenInactiveWithDisabledEntries_ShouldCountThem()
        {
            var counts = new NotificationChannelCountDto { Channel = NotificationChannel.Teams, Disabled = 18 };

            Assert.That(IntegrationOverview.ChannelFigure(new IntegrationDto { Type = IntegrationType.Teams }, counts), Is.EqualTo((18, true)));
        }

        void ChannelFigure_WhenInactiveWithoutDisabledEntries_ShouldShowSent()
        {
            var counts = new NotificationChannelCountDto { Channel = NotificationChannel.Odoo, Sent = 3 };

            Assert.That(IntegrationOverview.ChannelFigure(new IntegrationDto { Type = IntegrationType.Odoo }, counts), Is.EqualTo((3, false)));
        }

        void DisabledShown_WhenSomeChannelsAreConfigured_ShouldCountOnlyTheUnconfiguredOnes()
        {
            var summary = new NotificationSummaryDto
            {
                Channels =
                [
                    new() { Channel = NotificationChannel.Email, Disabled = 20 }, new() { Channel = NotificationChannel.Teams, Disabled = 4 },
                    new() { Channel = NotificationChannel.Odoo, Disabled = 7 }
                ]
            };
            var integrations = new[] { Ready(), Ready(IntegrationType.Teams), new IntegrationDto { Type = IntegrationType.Odoo } };

            Assert.That((IntegrationOverview.DisabledShown(integrations, summary), IntegrationOverview.DisabledShown(null, summary)), Is.EqualTo((7, 31)));
        }

        void Health_WhenNeverSaved_ShouldBeOff()
        {
            Assert.That(IntegrationOverview.Health(new IntegrationDto { Type = IntegrationType.Teams }), Is.EqualTo(IntegrationHealth.Off));
        }

        void Health_WhenDisabled_ShouldBeOffEvenIfLastTestFailed()
        {
            Assert.That(IntegrationOverview.Health(Ready(lastTest: false) with { Enabled = false, Configured = false }), Is.EqualTo(IntegrationHealth.Off));
        }

        void Health_WhenLastTestFailed_ShouldBeFailed()
        {
            Assert.That(IntegrationOverview.Health(Ready(lastTest: false)), Is.EqualTo(IntegrationHealth.Failed));
        }

        void Health_WhenSecretUnreadable_ShouldBeFailed()
        {
            Assert.That(IntegrationOverview.Health(Ready() with { SecretUnreadable = true }), Is.EqualTo(IntegrationHealth.Failed));
        }

        void Health_WhenEnabledButIncomplete_ShouldBeWarning()
        {
            Assert.That(IntegrationOverview.Health(Ready() with { Configured = false }), Is.EqualTo(IntegrationHealth.Warning));
        }

        void Health_WhenReadyAndNotFailed_ShouldBeOk(bool? lastTest)
        {
            Assert.That(IntegrationOverview.Health(Ready(lastTest: lastTest)), Is.EqualTo(IntegrationHealth.Ok));
        }

        void Host_WhenAddressOrPlainValue_ShouldKeepTheHostOnly(string? value, string expected)
        {
            Assert.That(IntegrationOverview.Host(value), Is.EqualTo(expected));
        }

        void TestAddress_WhenLocalLoginIsNotAMail_ShouldTakeTheAccountMail()
        {
            Assert.That(IntegrationOverview.TestAddress("v17-c01b-devops", null, " v17c01b@lab.local "), Is.EqualTo("v17c01b@lab.local"));
            Assert.That(IntegrationOverview.TestAddress("am@example.com", "other@example.com"), Is.EqualTo("am@example.com"));
            Assert.That(IntegrationOverview.TestAddress("demo@local", null, ""), Is.Null);
        }

        void SplitList_WhenLinesCommasOrSemicolons_ShouldTrimAndDropEmpty() =>
            Assert.Multiple(() =>
            {
                Assert.That(IntegrationOverview.SplitList(" a@x.test ,b@x.test;\r\n\n c@x.test "), Is.EqualTo(new[] { "a@x.test", "b@x.test", "c@x.test" }));
                Assert.That(IntegrationOverview.SplitList("une page"), Is.EqualTo(new[] { "une page" }), "l'espace ne sépare pas");
                Assert.That(IntegrationOverview.SplitList(null), Is.Empty);
            });

        void ShortDate_WhenSetOrNever_ShouldFormatToTheMinuteOrBeEmpty()
        {
            var at = new DateTimeOffset(2026, 9, 11, 23, 32, 30, TimeSpan.Zero);
            Assert.Multiple(() =>
            {
                Assert.That(IntegrationOverview.ShortDate(at), Is.EqualTo(at.ToLocalTime().ToString("dd/MM/yyyy HH:mm", System.Globalization.CultureInfo.CurrentCulture)));
                Assert.That(IntegrationOverview.ShortDate(null), Is.Empty);
            });
        }

        void DisabledLabel_WhenCounted_ShouldSayNotSentAndAgree(int count, string expected) =>
            Assert.That(IntegrationOverview.DisabledLabel(count), Is.EqualTo(expected));
    }
    [Test]
    public void Health_WhenTheConnectorReadFails_ShouldBeFailedEvenAfterASuccessfulTest()
    {
        var guacamole = Ready(IntegrationType.Guacamole, lastTest: true);
        Assert.Multiple(() =>
        {
            Assert.That(IntegrationOverview.Health(guacamole, readFailed: true), Is.EqualTo(IntegrationHealth.Failed));
            Assert.That(IntegrationOverview.Health(guacamole, readFailed: false), Is.EqualTo(IntegrationHealth.Ok));
            Assert.That(IntegrationOverview.Health(guacamole with { Enabled = false }, readFailed: true), Is.EqualTo(IntegrationHealth.Off));
        });
    }
}
