using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class LaboLifetimeTests
{
    private static readonly TimeSpan _Paris = TimeSpan.FromHours(2);
    private static readonly LaboSettingsDto _Settings = new() { LifetimeDays = 30, ExtensionDays = 30, MaxExtensions = 2, GraceDays = 7, ReminderDays = 3 };

    private static DateTimeOffset At(int month, int day, int hour = 12) => new(2026, month, day, hour, 0, 0, _Paris);

    private static LaboReminderState Env(LaboState state, DateTimeOffset expires, DateTimeOffset? created = null, DateTimeOffset? reminded = null,
        DateTimeOffset? expiredNotice = null, DateTimeOffset? deletionNotice = null) =>
        new(state, created ?? At(9, 1), expires, reminded, expiredNotice, deletionNotice);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Due_WhenExpired_ShouldAnnounceItOnceThenTheDeletionTheDayBefore", Due_WhenExpired_ShouldAnnounceItOnceThenTheDeletionTheDayBefore),
            ("CheckExtension_WhenMaximumReached_ShouldSendToTheItUnlessAdmin", CheckExtension_WhenMaximumReached_ShouldSendToTheItUnlessAdmin),
            ("CanAskIt_WhenTheSelfServiceIsUsedUpOrTheProfileCapIsReached_ShouldOpenTheRequest", CanAskIt_WhenTheSelfServiceIsUsedUpOrTheProfileCapIsReached_ShouldOpenTheRequest),
            ("ExtendedWithinCap_WhenTwoExtensionsPassTheProfileMaximum_ShouldStopAtTheCap", ExtendedWithinCap_WhenTwoExtensionsPassTheProfileMaximum_ShouldStopAtTheCap),
            ("Promised_WhenTheCapIsReachedOrNot_ShouldEqualTheDateTheApiSets", Promised_WhenTheCapIsReachedOrNot_ShouldEqualTheDateTheApiSets),
            ("Due_WhenExpiryIsNear_ShouldRemindOnce", Due_WhenExpiryIsNear_ShouldRemindOnce),
            ("NoteWithDates_WhenTheEnvironmentExpired_ShouldSayExpiredSinceAndComeBackOnExtension", NoteWithDates_WhenTheEnvironmentExpired_ShouldSayExpiredSinceAndComeBackOnExtension),
            ("DatesPhrase_WhenTheEnvironmentIsExpired_ShouldSayItExpiredSinceTheDateNotUntil", DatesPhrase_WhenTheEnvironmentIsExpired_ShouldSayItExpiredSinceTheDateNotUntil),
            ("NoteWithDates_WhenTheEnvironmentWasExtended_ShouldFollowTheRealDatesAndKeepTheRestOfTheNote", NoteWithDates_WhenTheEnvironmentWasExtended_ShouldFollowTheRealDatesAndKeepTheRestOfTheNote),
            ("Due_WhenGraceIsShorterThanTwoDays_ShouldNotSendADeletionNotice", Due_WhenGraceIsShorterThanTwoDays_ShouldNotSendADeletionNotice),
            ("ReminderSettled_ShouldRetryOnlyWhenAConfiguredChannelFailedAndNothingWasDelivered (NotificationStatus.Sent, true, null, true)", () => ReminderSettled_ShouldRetryOnlyWhenAConfiguredChannelFailedAndNothingWasDelivered(NotificationStatus.Sent, true, null, true)),
            ("ReminderSettled_ShouldRetryOnlyWhenAConfiguredChannelFailedAndNothingWasDelivered (NotificationStatus.Failed, true, NotificationStatus.Sent, true)", () => ReminderSettled_ShouldRetryOnlyWhenAConfiguredChannelFailedAndNothingWasDelivered(NotificationStatus.Failed, true, NotificationStatus.Sent, true)),
            ("ReminderSettled_ShouldRetryOnlyWhenAConfiguredChannelFailedAndNothingWasDelivered (NotificationStatus.Disabled, true, null, true)", () => ReminderSettled_ShouldRetryOnlyWhenAConfiguredChannelFailedAndNothingWasDelivered(NotificationStatus.Disabled, true, null, true)),
            ("ReminderSettled_ShouldRetryOnlyWhenAConfiguredChannelFailedAndNothingWasDelivered (NotificationStatus.Failed, false, null, true)", () => ReminderSettled_ShouldRetryOnlyWhenAConfiguredChannelFailedAndNothingWasDelivered(NotificationStatus.Failed, false, null, true)),
            ("ReminderSettled_ShouldRetryOnlyWhenAConfiguredChannelFailedAndNothingWasDelivered (NotificationStatus.Failed, true, null, false)", () => ReminderSettled_ShouldRetryOnlyWhenAConfiguredChannelFailedAndNothingWasDelivered(NotificationStatus.Failed, true, null, false)),
            ("ReminderSettled_ShouldRetryOnlyWhenAConfiguredChannelFailedAndNothingWasDelivered (NotificationStatus.Disabled, false, NotificationStatus.Failed, false)", () => ReminderSettled_ShouldRetryOnlyWhenAConfiguredChannelFailedAndNothingWasDelivered(NotificationStatus.Disabled, false, NotificationStatus.Failed, false)),
            ("ReminderSettled_ShouldRetryOnlyWhenAConfiguredChannelFailedAndNothingWasDelivered (NotificationStatus.Sent, true, NotificationStatus.Failed, true)", () => ReminderSettled_ShouldRetryOnlyWhenAConfiguredChannelFailedAndNothingWasDelivered(NotificationStatus.Sent, true, NotificationStatus.Failed, true)),
            ("DeleteAt_ShouldAddTheGracePeriodToTheExpiry", DeleteAt_ShouldAddTheGracePeriodToTheExpiry),
            ("MaxInitialDays_ShouldBeTheLifetimeCappedByTheProfile (30, 60, 30)", () => MaxInitialDays_ShouldBeTheLifetimeCappedByTheProfile(30, 60, 30)),
            ("MaxInitialDays_ShouldBeTheLifetimeCappedByTheProfile (30, 14, 14)", () => MaxInitialDays_ShouldBeTheLifetimeCappedByTheProfile(30, 14, 14)),
            ("MaxInitialDays_ShouldBeTheLifetimeCappedByTheProfile (90, 60, 60)", () => MaxInitialDays_ShouldBeTheLifetimeCappedByTheProfile(90, 60, 60)),
            ("CheckInitialDays_WhenBeyondTheLifetime_ShouldRefuse (30, true)", () => CheckInitialDays_WhenBeyondTheLifetime_ShouldRefuse(30, true)),
            ("CheckInitialDays_WhenBeyondTheLifetime_ShouldRefuse (31, false)", () => CheckInitialDays_WhenBeyondTheLifetime_ShouldRefuse(31, false)),
            ("CheckInitialDays_WhenBeyondTheLifetime_ShouldRefuse (0, false)", () => CheckInitialDays_WhenBeyondTheLifetime_ShouldRefuse(0, false)),
            ("Extended_WhenNotExpired_ShouldStartFromTheCurrentExpiry", Extended_WhenNotExpired_ShouldStartFromTheCurrentExpiry),
            ("Extended_WhenAlreadyExpired_ShouldStartFromNow", Extended_WhenAlreadyExpired_ShouldStartFromNow),
            ("ExtensionChoices_WhenTheLabExtendsByN_ShouldOfferShortStepsThenN (30, new[] { 1, 3, 7, 30 })", () => ExtensionChoices_WhenTheLabExtendsByN_ShouldOfferShortStepsThenN(30, new[] { 1, 3, 7, 30 })),
            ("ExtensionChoices_WhenTheLabExtendsByN_ShouldOfferShortStepsThenN (5, new[] { 1, 3, 5 })", () => ExtensionChoices_WhenTheLabExtendsByN_ShouldOfferShortStepsThenN(5, new[] { 1, 3, 5 })),
            ("ExtensionChoices_WhenTheLabExtendsByN_ShouldOfferShortStepsThenN (7, new[] { 1, 3, 7 })", () => ExtensionChoices_WhenTheLabExtendsByN_ShouldOfferShortStepsThenN(7, new[] { 1, 3, 7 })),
            ("ExtensionChoices_WhenTheLabExtendsByN_ShouldOfferShortStepsThenN (1, new[] { 1 })", () => ExtensionChoices_WhenTheLabExtendsByN_ShouldOfferShortStepsThenN(1, new[] { 1 })),
            ("ExtensionChoices_WhenTheLabExtendsByN_ShouldOfferShortStepsThenN (0, new int[0])", () => ExtensionChoices_WhenTheLabExtendsByN_ShouldOfferShortStepsThenN(0, Array.Empty<int>())),
            ("ExtensionDays_WhenAChoiceIsSent_ShouldAcceptOnlyTheOfferedOnes (null, 30, 30)", () => ExtensionDays_WhenAChoiceIsSent_ShouldAcceptOnlyTheOfferedOnes(null, 30, 30)),
            ("ExtensionDays_WhenAChoiceIsSent_ShouldAcceptOnlyTheOfferedOnes (3, 30, 3)", () => ExtensionDays_WhenAChoiceIsSent_ShouldAcceptOnlyTheOfferedOnes(3, 30, 3)),
            ("ExtensionDays_WhenAChoiceIsSent_ShouldAcceptOnlyTheOfferedOnes (30, 30, 30)", () => ExtensionDays_WhenAChoiceIsSent_ShouldAcceptOnlyTheOfferedOnes(30, 30, 30)),
            ("ExtensionDays_WhenAChoiceIsSent_ShouldAcceptOnlyTheOfferedOnes (5, 30, null)", () => ExtensionDays_WhenAChoiceIsSent_ShouldAcceptOnlyTheOfferedOnes(5, 30, null)),
            ("ExtensionDays_WhenAChoiceIsSent_ShouldAcceptOnlyTheOfferedOnes (7, 5, null)", () => ExtensionDays_WhenAChoiceIsSent_ShouldAcceptOnlyTheOfferedOnes(7, 5, null)),
            ("ExtensionDays_WhenAChoiceIsSent_ShouldAcceptOnlyTheOfferedOnes (-1, 30, null)", () => ExtensionDays_WhenAChoiceIsSent_ShouldAcceptOnlyTheOfferedOnes(-1, 30, null)),
            ("ExtensionsLeft_ShouldNeverBeNegative (0, 2, 2)", () => ExtensionsLeft_ShouldNeverBeNegative(0, 2, 2)),
            ("ExtensionsLeft_ShouldNeverBeNegative (1, 2, 1)", () => ExtensionsLeft_ShouldNeverBeNegative(1, 2, 1)),
            ("ExtensionsLeft_ShouldNeverBeNegative (2, 2, 0)", () => ExtensionsLeft_ShouldNeverBeNegative(2, 2, 0)),
            ("ExtensionsLeft_ShouldNeverBeNegative (3, 2, 0)", () => ExtensionsLeft_ShouldNeverBeNegative(3, 2, 0)),
            ("Due_WhenCreatedForLessThanTheReminderDelay_ShouldNotRemindRightAway", Due_WhenCreatedForLessThanTheReminderDelay_ShouldNotRemindRightAway),
            ("Due_WhenReminderDaysIsZero_ShouldNotRemindBeforeExpiry", Due_WhenReminderDaysIsZero_ShouldNotRemindBeforeExpiry),
            ("Due_WhenSchedulerMissedTheExpiryMail_ShouldSendOnlyTheDeletionNotice", Due_WhenSchedulerMissedTheExpiryMail_ShouldSendOnlyTheDeletionNotice),
            ("Due_WhenAFailedEnvironmentIsPastItsDate_ShouldTellItsOwnerLikeAnExpiredOne", Due_WhenAFailedEnvironmentIsPastItsDate_ShouldTellItsOwnerLikeAnExpiredOne),
            ("Due_WhenNotUsable_ShouldNeverRemind (LaboState.Creating)", () => Due_WhenNotUsable_ShouldNeverRemind(LaboState.Creating)),
            ("Due_WhenNotUsable_ShouldNeverRemind (LaboState.Deleting)", () => Due_WhenNotUsable_ShouldNeverRemind(LaboState.Deleting)),
            ("Due_WhenNotUsable_ShouldNeverRemind (LaboState.Failed)", () => Due_WhenNotUsable_ShouldNeverRemind(LaboState.Failed)),
            ("NoteDates_ShouldGiveTheExpiryAndTheDeletionDate", NoteDates_ShouldGiveTheExpiryAndTheDeletionDate),
            ("DatesPhrase_WhenTheEnvironmentIsReady_ShouldSayItExpiresOnTheDate", DatesPhrase_WhenTheEnvironmentIsReady_ShouldSayItExpiresOnTheDate),
            ("AllowsConnection_WhenTheStateIsGiven_ShouldRefuseOnlyAnExpiredEnvironment (LaboState.Ready, true)", () => AllowsConnection_WhenTheStateIsGiven_ShouldRefuseOnlyAnExpiredEnvironment(LaboState.Ready, true)),
            ("AllowsConnection_WhenTheStateIsGiven_ShouldRefuseOnlyAnExpiredEnvironment (LaboState.Expired, false)", () => AllowsConnection_WhenTheStateIsGiven_ShouldRefuseOnlyAnExpiredEnvironment(LaboState.Expired, false)),
            ("NoteWithDates_WhenThereIsNothingToChange_ShouldReturnNull (null)", () => NoteWithDates_WhenThereIsNothingToChange_ShouldReturnNull(null)),
            ("""NoteWithDates_WhenThereIsNothingToChange_ShouldReturnNull ("")""", () => NoteWithDates_WhenThereIsNothingToChange_ShouldReturnNull("")),
            ("""NoteWithDates_WhenThereIsNothingToChange_ShouldReturnNull ("Note écrite à la main, sans dates.")""", () => NoteWithDates_WhenThereIsNothingToChange_ShouldReturnNull("Note écrite à la main, sans dates.")),
            ("""NoteWithDates_WhenThereIsNothingToChange_ShouldReturnNull ("Expire le 25/10/2026, supprimé automatiquement le 01/11/2026 sauf prolongation.")""", () => NoteWithDates_WhenThereIsNothingToChange_ShouldReturnNull("Expire le 25/10/2026, supprimé automatiquement le 01/11/2026 sauf prolongation.")));

        // Created on 06/11/2026 for 30 d with a cap of 30 d: "+1 d" promised 07/12/2026, the VM expires on 06/12/2026.
        void Promised_WhenTheCapIsReachedOrNot_ShouldEqualTheDateTheApiSets()
        {
            var created = At(11, 6);
            var expires = created.AddDays(25);
            var now = At(11, 20);
            Assert.Multiple(() =>
            {
                foreach (var days in new[] { 7, 30 })
                {
                    var api = LaboLifetime.ExtendedWithinCap(now, expires, days, created, 30);
                    Assert.That(LaboLifetime.Promised(now, expires, days, created, 30), Is.EqualTo(api), $"+{days} j, plafond atteint");
                    Assert.That(api, Is.EqualTo(created.AddDays(30)), $"+{days} j : arrêt au plafond");
                    Assert.That(LaboLifetime.CapBites(now, expires, days, created, 30), Is.True, $"+{days} j : plafond dit");
                    var free = LaboLifetime.ExtendedWithinCap(now, expires, days, created, 90);
                    Assert.That(LaboLifetime.Promised(now, expires, days, created, 90), Is.EqualTo(free), $"+{days} j, plafond loin");
                    Assert.That(free, Is.EqualTo(expires.AddDays(days)));
                    Assert.That(LaboLifetime.CapBites(now, expires, days, created, 90), Is.False);
                }

                Assert.That(LaboLifetime.Promised(now, expires, 30, created, null), Is.EqualTo(expires.AddDays(30)), "admin : sans plafond");
                Assert.That(LaboLifetime.Promised(now, created.AddDays(30), 7, created, 30), Is.Null, "plafond déjà atteint");
            });
        }

        // Created for 1 day, then "+30 d" twice = 61 days, while the infra admin has 60 days at most (docs/labo.md).
        void ExtendedWithinCap_WhenTwoExtensionsPassTheProfileMaximum_ShouldStopAtTheCap()
        {
            var created = At(9, 1);
            var first = LaboLifetime.ExtendedWithinCap(At(9, 1, 13), created.AddDays(1), 30, created, 60);
            var second = LaboLifetime.ExtendedWithinCap(At(9, 1, 14), first!.Value, 30, created, 60);
            var third = LaboLifetime.ExtendedWithinCap(At(9, 1, 15), second!.Value, 30, created, 60);

            Assert.Multiple(() =>
            {
                Assert.That(first, Is.EqualTo(created.AddDays(31)));
                Assert.That(second, Is.EqualTo(created.AddDays(60)), "plafond de 60 jours depuis la création");
                Assert.That(third, Is.Null, "plafond atteint : demande aux administrateurs");
            });
        }

        void Due_WhenExpired_ShouldAnnounceItOnceThenTheDeletionTheDayBefore()
        {
            var expires = At(10, 20);

            Assert.Multiple(() =>
            {
                Assert.That(LaboLifetime.Due(At(10, 20, 13), _Settings, Env(LaboState.Expired, expires)), Is.EqualTo(LaboReminder.Expired));
                Assert.That(LaboLifetime.Due(At(10, 22), _Settings, Env(LaboState.Expired, expires, expiredNotice: At(10, 20, 13))), Is.EqualTo(LaboReminder.None));
                Assert.That(LaboLifetime.Due(At(10, 26, 13), _Settings, Env(LaboState.Expired, expires, expiredNotice: At(10, 20, 13))),
                    Is.EqualTo(LaboReminder.BeforeDeletion), "veille de la suppression du 27");
                Assert.That(LaboLifetime.Due(At(10, 26, 14), _Settings,
                    Env(LaboState.Expired, expires, expiredNotice: At(10, 20, 13), deletionNotice: At(10, 26, 13))), Is.EqualTo(LaboReminder.None));
            });
        }

        void CheckExtension_WhenMaximumReached_ShouldSendToTheItUnlessAdmin()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LaboLifetime.CheckExtension(LaboState.Ready, 1, 2, admin: false), Is.Null);
                Assert.That(LaboLifetime.CheckExtension(LaboState.Expired, 1, 2, admin: false), Is.Null, "un environnement expiré se prolonge");
                Assert.That(LaboLifetime.CheckExtension(LaboState.Ready, 2, 2, admin: false), Does.Contain("administrat"));
                Assert.That(LaboLifetime.CheckExtension(LaboState.Ready, 2, 2, admin: true), Is.Null, "un admin prolonge au-delà");
                Assert.That(LaboLifetime.CheckExtension(LaboState.Deleting, 0, 2, admin: true), Is.Not.Null);
            });
        }

        void Due_WhenExpiryIsNear_ShouldRemindOnce()
        {
            var expires = At(10, 20);

            Assert.Multiple(() =>
            {
                Assert.That(LaboLifetime.Due(At(10, 16), _Settings, Env(LaboState.Ready, expires)), Is.EqualTo(LaboReminder.None), "4 jours avant");
                Assert.That(LaboLifetime.Due(At(10, 17, 13), _Settings, Env(LaboState.Ready, expires)), Is.EqualTo(LaboReminder.BeforeExpiry));
                Assert.That(LaboLifetime.Due(At(10, 18), _Settings, Env(LaboState.Ready, expires, reminded: At(10, 17, 13))), Is.EqualTo(LaboReminder.None));
            });
        }

        void NoteWithDates_WhenTheEnvironmentExpired_ShouldSayExpiredSinceAndComeBackOnExtension()
        {
            var note = "Labo. Expire le 25/10/2026, supprimé automatiquement le 01/11/2026 sauf prolongation.";

            var expired = LaboLifetime.NoteWithDates(note, At(10, 25), 7, expired: true);

            Assert.That(expired, Is.EqualTo("Labo. Expiré depuis le 25/10/2026, supprimé automatiquement le 01/11/2026 sauf prolongation."));
            Assert.That(LaboLifetime.NoteWithDates(expired, At(10, 30), 7), Is.EqualTo("Labo. Expire le 30/10/2026, supprimé automatiquement le 06/11/2026 sauf prolongation."));
        }

        void DatesPhrase_WhenTheEnvironmentIsExpired_ShouldSayItExpiredSinceTheDateNotUntil()
        {
            var phrase = LaboLifetime.DatesPhrase(LaboState.Expired, "26/10/2026", "02/11/2026");
            Assert.That(phrase, Is.EqualTo("expiré depuis le 26/10/2026, supprimé le 02/11/2026"));
            Assert.That(phrase, Does.Not.Contain("jusqu"));
        }

        void NoteWithDates_WhenTheEnvironmentWasExtended_ShouldFollowTheRealDatesAndKeepTheRestOfTheNote()
        {
            var note = "Labo Wilco — environnement « test » de Jean, Windows. Expire le 25/10/2026, supprimé automatiquement le 01/11/2026 sauf prolongation.\nÀ garder.";

            var updated = LaboLifetime.NoteWithDates(note, At(10, 26), 7);

            Assert.That(updated, Is.EqualTo("Labo Wilco — environnement « test » de Jean, Windows. Expire le 26/10/2026, supprimé automatiquement le 02/11/2026 sauf prolongation.\nÀ garder."));
        }

        void Due_WhenGraceIsShorterThanTwoDays_ShouldNotSendADeletionNotice() =>
            Assert.That(LaboLifetime.Due(At(10, 20, 13), _Settings with { GraceDays = 1 },
                Env(LaboState.Expired, At(10, 20), expiredNotice: At(10, 20, 12))), Is.EqualTo(LaboReminder.None));

        void ReminderSettled_ShouldRetryOnlyWhenAConfiguredChannelFailedAndNothingWasDelivered(NotificationStatus mail, bool addressKnown,
        NotificationStatus? teams, bool settled) =>
            // Delivered through one channel: settled. Channel down with an address: retried. No address, or nothing set up: a new try would change nothing.
            Assert.That(LaboLifetime.ReminderSettled(mail, addressKnown, teams), Is.EqualTo(settled));

        void DeleteAt_ShouldAddTheGracePeriodToTheExpiry() =>
            Assert.That(LaboLifetime.DeleteAt(At(10, 10), 7), Is.EqualTo(At(10, 17)));

        void MaxInitialDays_ShouldBeTheLifetimeCappedByTheProfile(int lifetime, int profileMax, int expected) =>
            Assert.That(LaboLifetime.MaxInitialDays(_Settings with { LifetimeDays = lifetime }, new LaboQuotaDto { MaxDays = profileMax }), Is.EqualTo(expected));

        void CheckInitialDays_WhenBeyondTheLifetime_ShouldRefuse(int days, bool allowed) =>
            Assert.That(LaboLifetime.CheckInitialDays(_Settings, new LaboQuotaDto { MaxDays = 60 }, days) is null, Is.EqualTo(allowed));

        void Extended_WhenNotExpired_ShouldStartFromTheCurrentExpiry() =>
            Assert.That(LaboLifetime.Extended(At(10, 1), At(10, 20), 30), Is.EqualTo(At(11, 19)));

        void Extended_WhenAlreadyExpired_ShouldStartFromNow() =>
            Assert.That(LaboLifetime.Extended(At(10, 25), At(10, 20), 30), Is.EqualTo(At(11, 24)));

        void ExtensionChoices_WhenTheLabExtendsByN_ShouldOfferShortStepsThenN(int extensionDays, int[] expected) =>
            Assert.That(LaboLifetime.ExtensionChoices(extensionDays), Is.EqualTo(expected));

        void ExtensionDays_WhenAChoiceIsSent_ShouldAcceptOnlyTheOfferedOnes(int? requested, int extensionDays, int? expected) =>
            Assert.That(LaboLifetime.ExtensionDays(requested, extensionDays), Is.EqualTo(expected));

        void ExtensionsLeft_ShouldNeverBeNegative(int done, int max, int expected) =>
            Assert.That(LaboLifetime.ExtensionsLeft(done, max), Is.EqualTo(expected));

        void Due_WhenCreatedForLessThanTheReminderDelay_ShouldNotRemindRightAway() =>
            Assert.That(LaboLifetime.Due(At(10, 1, 13), _Settings, Env(LaboState.Ready, At(10, 3), created: At(10, 1))), Is.EqualTo(LaboReminder.None));

        void Due_WhenReminderDaysIsZero_ShouldNotRemindBeforeExpiry() =>
            Assert.That(LaboLifetime.Due(At(10, 19), _Settings with { ReminderDays = 0 }, Env(LaboState.Ready, At(10, 20))), Is.EqualTo(LaboReminder.None));

        void Due_WhenAFailedEnvironmentIsPastItsDate_ShouldTellItsOwnerLikeAnExpiredOne()
        {
            Assert.That(LaboLifetime.Due(At(10, 26, 13), _Settings, Env(LaboState.Failed, At(10, 20))), Is.EqualTo(LaboReminder.Expired));
            Assert.That(LaboLifetime.Due(At(10, 26, 13), _Settings, Env(LaboState.Failed, At(10, 20), expiredNotice: At(10, 26, 12))), Is.EqualTo(LaboReminder.None));
        }

        void Due_WhenSchedulerMissedTheExpiryMail_ShouldSendOnlyTheDeletionNotice() =>
            Assert.That(LaboLifetime.Due(At(10, 26, 13), _Settings, Env(LaboState.Expired, At(10, 20))), Is.EqualTo(LaboReminder.Expired),
                "jamais prévenu : les jours de grâce commencent à cet avis");

        void Due_WhenNotUsable_ShouldNeverRemind(LaboState state) =>
            Assert.That(LaboLifetime.Due(At(10, 19), _Settings, Env(state, At(10, 20))), Is.EqualTo(LaboReminder.None));

        void NoteDates_ShouldGiveTheExpiryAndTheDeletionDate() =>
            Assert.That(LaboLifetime.NoteDates(At(10, 25), 7), Is.EqualTo("Expire le 25/10/2026, supprimé automatiquement le 01/11/2026 sauf prolongation."));

        void DatesPhrase_WhenTheEnvironmentIsReady_ShouldSayItExpiresOnTheDate() =>
            Assert.That(LaboLifetime.DatesPhrase(LaboState.Ready, "26/10/2026", "02/11/2026"), Is.EqualTo("expire le 26/10/2026, supprimé le 02/11/2026"));

        void AllowsConnection_WhenTheStateIsGiven_ShouldRefuseOnlyAnExpiredEnvironment(LaboState state, bool expected) =>
            Assert.That(LaboLifetime.AllowsConnection(state), Is.EqualTo(expected));

        void NoteWithDates_WhenThereIsNothingToChange_ShouldReturnNull(string? note) =>
            Assert.That(LaboLifetime.NoteWithDates(note, At(10, 25), 7), Is.Null);

        // At the profile cap with a free extension, the owner is no longer stuck (neither self-service nor request).
        void CanAskIt_WhenTheSelfServiceIsUsedUpOrTheProfileCapIsReached_ShouldOpenTheRequest()
        {
            Assert.That(LaboLifetime.CanAskIt(1, false), Is.False);
            Assert.That(LaboLifetime.CanAskIt(0, false), Is.True);
            Assert.That(LaboLifetime.CanAskIt(1, true), Is.True);
        }
    }
}
