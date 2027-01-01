using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class LaboRulesTests
{
    /// <summary>A non-ASCII letter ("ø") stayed in the VM prefix, refused by Proxmox.</summary>
    [Test]
    public void OwnerPrefix_WhenTheNameHasNonAsciiLetters_ShouldKeepOnlyAscii() =>
        Assert.That(LaboRules.OwnerPrefix("Søren Øster", [], []).All(char.IsAscii), Is.True);

    private static readonly LaboSettingsDto _Settings = new() { ShutdownHour = 20, NightlyResetHour = 2, GraceDays = 7 };
    private static readonly TimeSpan _Paris = TimeSpan.FromHours(2);

    private static DateTimeOffset At(int day, int hour, int minute = 0) => new(2026, 10, day, hour, minute, 0, _Paris);

    private static LaboScheduleState Env(LaboState state = LaboState.Ready, bool autoShutdown = true, bool nightlyReset = false, DateTimeOffset? expires = null,
        DateTimeOffset? lastShutdown = null, DateTimeOffset? lastReset = null, bool running = true, DateTimeOffset? notice = null) =>
        new(state, autoShutdown, nightlyReset, expires ?? At(30, 12), lastShutdown, lastReset, running, notice);

    /// <summary>The datacenter was silent for days: the days of grace start when the owner is told, not at a date long past.</summary>
    [Test]
    public void Decide_WhenTheOwnerWasToldLate_ShouldStillGiveTheWholeGrace()
    {
        var expires = At(1, 12);
        var notice = At(14, 12);

        Assert.Multiple(() =>
        {
            Assert.That(LaboRules.Decide(notice, _Settings, Env(expires: expires)), Is.EqualTo(LaboScheduledAction.Expire));
            Assert.That(LaboRules.Decide(notice.AddMinutes(1), _Settings, Env(LaboState.Expired, expires: expires, notice: notice)), Is.EqualTo(LaboScheduledAction.None));
            Assert.That(LaboRules.Decide(At(20, 12), _Settings, Env(LaboState.Expired, expires: expires)), Is.EqualTo(LaboScheduledAction.None), "personne n'a été prévenu");
            Assert.That(LaboRules.Decide(At(21, 12, 1), _Settings, Env(LaboState.Expired, expires: expires, notice: notice)), Is.EqualTo(LaboScheduledAction.Delete));
        });
    }

    /// <summary>The return of the night never erases the work of the day: too late, it is noted as passed.</summary>
    [TestCase(2, 10, 30, 3, 2, TestName = "Decide_WhenWilcoWasStoppedAtTheHourOfTheReturn_ShouldNotResetDuringTheDay")]
    [TestCase(5, 10, 0, 4, 2, TestName = "Decide_WhenTheHourOfTheReturnIsChanged_ShouldNotResetDuringTheDay")]
    [TestCase(2, 9, 0, 1, 2, TestName = "Decide_WhenAnExpiredEnvironmentIsExtended_ShouldNotResetDuringTheDay")]
    public void Decide_WhenTheReturnOfTheNightIsLate(int resetHour, int hour, int minute, int lastDay, int lastHour)
    {
        var decision = LaboRules.Decide(At(4, hour, minute), _Settings with { NightlyResetHour = resetHour },
            Env(autoShutdown: false, nightlyReset: true, lastReset: At(lastDay, lastHour, 1)));

        Assert.Multiple(() =>
        {
            Assert.That(decision.HasFlag(LaboScheduledAction.NightlyReset), Is.False);
            Assert.That(decision, Is.EqualTo(LaboScheduledAction.MissNightlyReset), "noté passé");
        });
    }

    [Test]
    public void Decide_WhenTheReturnOfTheNightIsAFewMinutesLate_ShouldStillReset() =>
        Assert.That(LaboRules.Decide(At(4, 2, 45), _Settings, Env(autoShutdown: false, nightlyReset: true, lastReset: At(3, 2, 1))),
            Is.EqualTo(LaboScheduledAction.NightlyReset));

    private static readonly TimeZoneInfo _ParisZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris");

    /// <summary>2 a.m. exists twice on the night of the change to winter time, and not at all on the night of the change to summer time.</summary>
    [Test]
    public void Decide_WhenTheClockChangesDuringTheNight_ShouldResetOnce()
    {
        var env = Env(autoShutdown: false, nightlyReset: true, expires: new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero));
        var winter = new DateTimeOffset(2026, 10, 25, 2, 0, 30, TimeSpan.FromHours(1));
        var summer = new DateTimeOffset(2027, 3, 28, 3, 0, 30, TimeSpan.FromHours(2));

        Assert.Multiple(() =>
        {
            Assert.That(LaboRules.Decide(winter, _Settings, env with { LastNightlyResetAt = new DateTimeOffset(2026, 10, 25, 0, 0, 30, TimeSpan.Zero) }, _ParisZone),
                Is.EqualTo(LaboScheduledAction.None), "déjà fait à la première 2 h");
            Assert.That(LaboRules.Decide(summer, _Settings, env with { LastNightlyResetAt = new DateTimeOffset(2027, 3, 27, 1, 0, 30, TimeSpan.Zero) }, _ParisZone),
                Is.EqualTo(LaboScheduledAction.NightlyReset), "2 h n'existe pas : à 3 h");
        });
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("WithDefaults_WhenALaboRoleHasNoQuota_ShouldGiveItTheDefaultButNeverOverrideASetQuotaEvenAtZero", WithDefaults_WhenALaboRoleHasNoQuota_ShouldGiveItTheDefaultButNeverOverrideASetQuotaEvenAtZero),
            ("NameTaken_WhenTheNameExistsExceptTheReplacedOne_ShouldRefuseAtTypingAndNormalizeCase", NameTaken_WhenTheNameExistsExceptTheReplacedOne_ShouldRefuseAtTypingAndNormalizeCase),
            ("SkipShutdownStamp_WhenAskedBeforeTheHour_ShouldSkipTonightAndResumeTomorrow", SkipShutdownStamp_WhenAskedBeforeTheHour_ShouldSkipTonightAndResumeTomorrow),
            ("EffectiveQuota_WhenSeveralProfiles_ShouldKeepTheMostGenerous", EffectiveQuota_WhenSeveralProfiles_ShouldKeepTheMostGenerous),
            ("Decide_WhenWeekend_ShouldStillShutdownEveryEvening", Decide_WhenWeekend_ShouldStillShutdownEveryEvening),
            ("Decide_WhenEveningAndRunning_ShouldShutdownOnceADay", Decide_WhenEveningAndRunning_ShouldShutdownOnceADay),
            ("Interrupted_WhenNoJobOfThisProcessDrivesTheEnvironment_ShouldBeTrue", Interrupted_WhenNoJobOfThisProcessDrivesTheEnvironment_ShouldBeTrue),
            ("VmNames_WhenManyVariantsAreTaken_ShouldStayUniqueAndShort", VmNames_WhenManyVariantsAreTaken_ShouldStayUniqueAndShort),
            ("Decide_WhenExpiredThenGraceOver_ShouldExpireThenDelete", Decide_WhenExpiredThenGraceOver_ShouldExpireThenDelete),
            ("DeletionDue_WhenTheLastScheduledAttemptIsRecent_ShouldWaitForTheRetryDelay", DeletionDue_WhenTheLastScheduledAttemptIsRecent_ShouldWaitForTheRetryDelay),
            ("TooManyKeys_WhenTheCeilingIsReached_ShouldRefuseOneMore", TooManyKeys_WhenTheCeilingIsReached_ShouldRefuseOneMore),
            ("VmNames_WhenOneNameIsTaken_ShouldNumberTheEnvironment", VmNames_WhenOneNameIsTaken_ShouldNumberTheEnvironment),
            ("OwnerPrefix_WhenAnotherPersonHasTheSameInitials_ShouldAddANumberAndKeepExistingPrefixes", OwnerPrefix_WhenAnotherPersonHasTheSameInitials_ShouldAddANumberAndKeepExistingPrefixes),
            ("ShownSnapshotName_WhenALaboVmHasAPersonalSnapshot_ShouldGiveTheNameOfTheList", ShownSnapshotName_WhenALaboVmHasAPersonalSnapshot_ShouldGiveTheNameOfTheList),
            ("Decide_WhenNightlyResetAsked_ShouldResetOnceAfterTheHour", Decide_WhenNightlyResetAsked_ShouldResetOnceAfterTheHour),
            ("Decide_WhenFailed_ShouldOnlyDeleteOnceExpiryAndGraceArePassed", Decide_WhenFailed_ShouldOnlyDeleteOnceExpiryAndGraceArePassed),
            ("Sizes_ShouldGiveSmallMediumLargeInMegabytesAndTemplateMeansNone", Sizes_ShouldGiveSmallMediumLargeInMegabytesAndTemplateMeansNone),
            ("CheckQuota_WhenMemoryLeftIsTooSmall_ShouldGiveWhatIsLeft", CheckQuota_WhenMemoryLeftIsTooSmall_ShouldGiveWhatIsLeft),
            ("""VmName_WhenOwnerAndEnvironment_ShouldFitWindowsHostname ("Julie Martin", "test-sso-entra", 1, "jm-test-sso-1")""", () => VmName_WhenOwnerAndEnvironment_ShouldFitWindowsHostname("Julie Martin", "test-sso-entra", 1, "jm-test-sso-1")),
            ("""VmName_WhenOwnerAndEnvironment_ShouldFitWindowsHostname ("Claire Lune", "alma9-1", 1, "cl-alma9-1-1")""", () => VmName_WhenOwnerAndEnvironment_ShouldFitWindowsHostname("Claire Lune", "alma9-1", 1, "cl-alma9-1-1")),
            ("""VmName_WhenOwnerAndEnvironment_ShouldFitWindowsHostname ("Élodie Àbel", "combo", 2, "ea-combo-2")""", () => VmName_WhenOwnerAndEnvironment_ShouldFitWindowsHostname("Élodie Àbel", "combo", 2, "ea-combo-2")),
            ("""VmName_WhenOwnerAndEnvironment_ShouldFitWindowsHostname ("admin", "x", 12, "ad-x-12")""", () => VmName_WhenOwnerAndEnvironment_ShouldFitWindowsHostname("admin", "x", 12, "ad-x-12")),
            ("""VmName_WhenOwnerAndEnvironment_ShouldFitWindowsHostname ("Dominique Eloi", "essai-php8", 1, "de-essai-php8-1")""", () => VmName_WhenOwnerAndEnvironment_ShouldFitWindowsHostname("Dominique Eloi", "essai-php8", 1, "de-essai-php8-1")),
            ("""VmName_WhenOwnerAndEnvironment_ShouldFitWindowsHostname ("Jean Marc Martin", "migration-sql", 12, "jm-migration-12")""", () => VmName_WhenOwnerAndEnvironment_ShouldFitWindowsHostname("Jean Marc Martin", "migration-sql", 12, "jm-migration-12")),
            ("""SuggestName_WhenSourceAndTakenNames_ShouldGiveTheFirstFreeValidName ("Combo client / serveur", new string[0], "combo")""", () => SuggestName_WhenSourceAndTakenNames_ShouldGiveTheFirstFreeValidName("Combo client / serveur", Array.Empty<string>(), "combo")),
            ("""SuggestName_WhenSourceAndTakenNames_ShouldGiveTheFirstFreeValidName ("Combo client / serveur", new[] { "combo", "Combo-2" }, "combo-3")""", () => SuggestName_WhenSourceAndTakenNames_ShouldGiveTheFirstFreeValidName("Combo client / serveur", new[] { "combo", "Combo-2" }, "combo-3")),
            ("""SuggestName_WhenSourceAndTakenNames_ShouldGiveTheFirstFreeValidName ("tpl-build-2026-3", new string[0], "build")""", () => SuggestName_WhenSourceAndTakenNames_ShouldGiveTheFirstFreeValidName("tpl-build-2026-3", Array.Empty<string>(), "build")),
            ("""SuggestName_WhenSourceAndTakenNames_ShouldGiveTheFirstFreeValidName ("Évaluation", new string[0], "evaluation")""", () => SuggestName_WhenSourceAndTakenNames_ShouldGiveTheFirstFreeValidName("Évaluation", Array.Empty<string>(), "evaluation")),
            ("""SuggestName_WhenSourceAndTakenNames_ShouldGiveTheFirstFreeValidName ("", new string[0], "env")""", () => SuggestName_WhenSourceAndTakenNames_ShouldGiveTheFirstFreeValidName("", Array.Empty<string>(), "env")),
            ("SshCommand_WhenUserAndAddress_ShouldBeTheCommandToCopyElseNull", SshCommand_WhenUserAndAddress_ShouldBeTheCommandToCopyElseNull),
            ("NameIsCut_WhenEnvironmentNameTooLong_ShouldBeTrue", NameIsCut_WhenEnvironmentNameTooLong_ShouldBeTrue),
            ("CheckQuota_WhenModelIsLargerThanTheWholeQuota_ShouldSaySoRatherThanDeleteAnEnvironment", CheckQuota_WhenModelIsLargerThanTheWholeQuota_ShouldSaySoRatherThanDeleteAnEnvironment),
            ("VmNames_WhenTheEnvironmentEndsWithADigitAndIsTaken_ShouldSeparateTheVariant", VmNames_WhenTheEnvironmentEndsWithADigitAndIsTaken_ShouldSeparateTheVariant),
            ("CanSkipShutdown_WhenAskedAtTheGivenHour_ShouldOfferItOnlyBeforeTheHourAndWithoutNightlyReset (15, true, false, true)", () => CanSkipShutdown_WhenAskedAtTheGivenHour_ShouldOfferItOnlyBeforeTheHourAndWithoutNightlyReset(15, true, false, true)),
            ("CanSkipShutdown_WhenAskedAtTheGivenHour_ShouldOfferItOnlyBeforeTheHourAndWithoutNightlyReset (21, true, false, false)", () => CanSkipShutdown_WhenAskedAtTheGivenHour_ShouldOfferItOnlyBeforeTheHourAndWithoutNightlyReset(21, true, false, false)),
            ("CanSkipShutdown_WhenAskedAtTheGivenHour_ShouldOfferItOnlyBeforeTheHourAndWithoutNightlyReset (15, false, false, false)", () => CanSkipShutdown_WhenAskedAtTheGivenHour_ShouldOfferItOnlyBeforeTheHourAndWithoutNightlyReset(15, false, false, false)),
            ("CanSkipShutdown_WhenAskedAtTheGivenHour_ShouldOfferItOnlyBeforeTheHourAndWithoutNightlyReset (15, true, true, false)", () => CanSkipShutdown_WhenAskedAtTheGivenHour_ShouldOfferItOnlyBeforeTheHourAndWithoutNightlyReset(15, true, true, false)),
            ("AnsibleInventory_WhenLinuxVmsHaveAnAddress_ShouldListNameHostAndUser", AnsibleInventory_WhenLinuxVmsHaveAnAddress_ShouldListNameHostAndUser),
            ("CheckQuota_WhenUsage_ShouldRefuseBeyondLimits (1, 8192, 8192, 30, true)", () => CheckQuota_WhenUsage_ShouldRefuseBeyondLimits(1, 8192, 8192, 30, true)),
            ("CheckQuota_WhenUsage_ShouldRefuseBeyondLimits (2, 8192, 4096, 30, false)", () => CheckQuota_WhenUsage_ShouldRefuseBeyondLimits(2, 8192, 4096, 30, false)),
            ("CheckQuota_WhenUsage_ShouldRefuseBeyondLimits (1, 8192, 12288, 30, false)", () => CheckQuota_WhenUsage_ShouldRefuseBeyondLimits(1, 8192, 12288, 30, false)),
            ("CheckQuota_WhenUsage_ShouldRefuseBeyondLimits (0, 0, 8192, 31, false)", () => CheckQuota_WhenUsage_ShouldRefuseBeyondLimits(0, 0, 8192, 31, false)),
            ("VmNames_WhenFree_ShouldKeepTheUsualNames", VmNames_WhenFree_ShouldKeepTheUsualNames),
            ("AnsibleInventory_WhenNoLinuxVmIsReachable_ShouldGiveNull", AnsibleInventory_WhenNoLinuxVmIsReachable_ShouldGiveNull),
            ("""EnvironmentName_WhenValue_ShouldFollowRule ("test-sso", true)""", () => EnvironmentName_WhenValue_ShouldFollowRule("test-sso", true)),
            ("""EnvironmentName_WhenValue_ShouldFollowRule ("Test", false)""", () => EnvironmentName_WhenValue_ShouldFollowRule("Test", false)),
            ("""EnvironmentName_WhenValue_ShouldFollowRule ("a", false)""", () => EnvironmentName_WhenValue_ShouldFollowRule("a", false)),
            ("""EnvironmentName_WhenValue_ShouldFollowRule ("avec espace", false)""", () => EnvironmentName_WhenValue_ShouldFollowRule("avec espace", false)),
            ("""IsLinux_WhenOsType_ShouldRecognizeOnlyLinuxTypes ("l26", true)""", () => IsLinux_WhenOsType_ShouldRecognizeOnlyLinuxTypes("l26", true)),
            ("""IsLinux_WhenOsType_ShouldRecognizeOnlyLinuxTypes ("l24", true)""", () => IsLinux_WhenOsType_ShouldRecognizeOnlyLinuxTypes("l24", true)),
            ("""IsLinux_WhenOsType_ShouldRecognizeOnlyLinuxTypes ("win11", false)""", () => IsLinux_WhenOsType_ShouldRecognizeOnlyLinuxTypes("win11", false)),
            ("""IsLinux_WhenOsType_ShouldRecognizeOnlyLinuxTypes ("other", false)""", () => IsLinux_WhenOsType_ShouldRecognizeOnlyLinuxTypes("other", false)),
            ("IsLinux_WhenOsType_ShouldRecognizeOnlyLinuxTypes (null, false)", () => IsLinux_WhenOsType_ShouldRecognizeOnlyLinuxTypes(null, false)),
            ("""LinuxUser_WhenTemplateHasOrLacksACloudInitUser_ShouldKeepItsOwnElseTheSetting ("almalinux", "debian", "almalinux")""", () => LinuxUser_WhenTemplateHasOrLacksACloudInitUser_ShouldKeepItsOwnElseTheSetting("almalinux", "debian", "almalinux")),
            ("""LinuxUser_WhenTemplateHasOrLacksACloudInitUser_ShouldKeepItsOwnElseTheSetting (" rocky ", "debian", "rocky")""", () => LinuxUser_WhenTemplateHasOrLacksACloudInitUser_ShouldKeepItsOwnElseTheSetting(" rocky ", "debian", "rocky")),
            ("""LinuxUser_WhenTemplateHasOrLacksACloudInitUser_ShouldKeepItsOwnElseTheSetting (null, "debian", "debian")""", () => LinuxUser_WhenTemplateHasOrLacksACloudInitUser_ShouldKeepItsOwnElseTheSetting(null, "debian", "debian")),
            ("""LinuxUser_WhenTemplateHasOrLacksACloudInitUser_ShouldKeepItsOwnElseTheSetting ("", "debian", "debian")""", () => LinuxUser_WhenTemplateHasOrLacksACloudInitUser_ShouldKeepItsOwnElseTheSetting("", "debian", "debian")),
            ("""LinuxUser_WhenTemplateHasOrLacksACloudInitUser_ShouldKeepItsOwnElseTheSetting ("  ", "debian", "debian")""", () => LinuxUser_WhenTemplateHasOrLacksACloudInitUser_ShouldKeepItsOwnElseTheSetting("  ", "debian", "debian")),
            ("Model_WhenNoVm_ShouldRefuse", Model_WhenNoVm_ShouldRefuse));

        void WithDefaults_WhenALaboRoleHasNoQuota_ShouldGiveItTheDefaultButNeverOverrideASetQuotaEvenAtZero()
        {
            var unset = new LaboQuotaDto { MaxEnvironments = 2, MaxMemoryMb = 16384, MaxDays = 30 };
            var quotas = new[]
            {
                new LaboQuotaDto { Profile = Profiles.SupportClient, MaxEnvironments = 1, MaxMemoryMb = 8192, MaxDays = 14 },
                new LaboQuotaDto { Profile = "stagiaires", MaxEnvironments = 0, MaxMemoryMb = 0, MaxDays = 1 }
            };

            var all = LaboRules.WithDefaults(quotas, [Profiles.SupportClient, "stagiaires", "prolongations", "prolongations"], unset);

            Assert.Multiple(() =>
            {
                Assert.That(all.Select(q => (q.Profile, q.MaxEnvironments, q.IsDefault)),
                    Is.EqualTo(new[] { (Profiles.SupportClient, 1, false), ("stagiaires", 0, false), ("prolongations", 2, true) }));
                Assert.That(all[2] is { MaxMemoryMb: 16384, MaxDays: 30 }, Is.True);
                Assert.That(LaboRules.EffectiveQuota(all, ["prolongations"])!.MaxEnvironments, Is.EqualTo(2),
                    "« Accorder les prolongations » sans quota réglé : le défaut");
                Assert.That(LaboRules.EffectiveQuota(all, ["stagiaires"])!.MaxEnvironments, Is.EqualTo(0), "quota réglé à 0 : rien");
                Assert.That(LaboRules.EffectiveQuota(all, [Profiles.Direction]), Is.Null, "rôle sans le labo : pas de défaut");
            });
        }

        void SkipShutdownStamp_WhenAskedBeforeTheHour_ShouldSkipTonightAndResumeTomorrow()
        {
            var now = new DateTimeOffset(2026, 11, 3, 15, 0, 0, TimeSpan.Zero);
            var settings = new LaboSettingsDto();
            var stamp = LaboRules.SkipShutdownStamp(now, settings.ShutdownHour);
            var env = new LaboScheduleState(LaboState.Ready, true, false, now.AddDays(5), stamp, null, true);
            var tonight = new DateTimeOffset(2026, 11, 3, settings.ShutdownHour, 30, 0, TimeSpan.Zero);
            var tomorrow = new DateTimeOffset(2026, 11, 4, settings.ShutdownHour, 30, 0, TimeSpan.Zero);
            Assert.Multiple(() =>
            {
                Assert.That(LaboRules.Decide(tonight, settings, env), Is.EqualTo(LaboScheduledAction.None));
                Assert.That(LaboRules.Decide(tomorrow, settings, env), Is.EqualTo(LaboScheduledAction.Shutdown));
                Assert.That(LaboRules.ShutdownSkipped(now, settings.ShutdownHour, stamp), Is.True);
                Assert.That(LaboRules.ShutdownSkipped(now, settings.ShutdownHour, now.AddDays(-1)), Is.False);
            });
        }

        void EffectiveQuota_WhenSeveralProfiles_ShouldKeepTheMostGenerous()
        {
            var quotas = new[]
            {
                new LaboQuotaDto { Profile = Profiles.SupportClient, MaxEnvironments = 1, MaxMemoryMb = 8192, MaxDays = 14 },
                new LaboQuotaDto { Profile = Profiles.Developpeur, MaxEnvironments = 2, MaxMemoryMb = 16384, MaxDays = 30 }
            };

            var quota = LaboRules.EffectiveQuota(quotas, [Profiles.SupportClient, Profiles.Developpeur]);

            Assert.Multiple(() =>
            {
                Assert.That(quota!.MaxEnvironments, Is.EqualTo(2));
                Assert.That(quota.MaxMemoryMb, Is.EqualTo(16384));
                Assert.That(LaboRules.EffectiveQuota(quotas, [Profiles.OperateurClient]), Is.Null);
            });
        }

        void NameTaken_WhenTheNameExistsExceptTheReplacedOne_ShouldRefuseAtTypingAndNormalizeCase()
        {
            string[] mine = ["test-sso", "alma9"];

            Assert.Multiple(() =>
            {
                Assert.That(LaboRules.NameTaken(mine, "alma9"), Is.True);
                Assert.That(LaboRules.NameTaken(mine, "alma9", replacedName: "alma9"), Is.False, "Recommencer remplace sa propre création");
                Assert.That(LaboRules.NameTaken(mine, "alma10"), Is.False);
                Assert.That(LaboRules.NameTaken(mine, ""), Is.False);
                Assert.That(LaboRules.NormalizeName("  TEST-UP "), Is.EqualTo("test-up"));
            });
        }

        void Decide_WhenWeekend_ShouldStillShutdownEveryEvening()
        {
            // From Friday 2 to Monday 5 October 2026: a shutdown every evening, Saturday and Sunday included (not a single one for the weekend).
            var lastShutdown = At(2, 20, 1);
            Assert.That(At(3, 20).DayOfWeek, Is.EqualTo(DayOfWeek.Saturday));
            foreach (var day in new[] { 3, 4, 5 })
            {
                Assert.Multiple(() =>
                {
                    Assert.That(LaboRules.Decide(At(day, 12), _Settings, Env(lastShutdown: lastShutdown)), Is.EqualTo(LaboScheduledAction.None), $"le {day} à midi");
                    Assert.That(LaboRules.Decide(At(day, 20, 1), _Settings, Env(lastShutdown: lastShutdown)), Is.EqualTo(LaboScheduledAction.Shutdown), $"le {day} au soir");
                });
                lastShutdown = At(day, 20, 1);
            }
        }

        void Decide_WhenEveningAndRunning_ShouldShutdownOnceADay()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LaboRules.Decide(At(3, 19, 59), _Settings, Env()), Is.EqualTo(LaboScheduledAction.None));
                Assert.That(LaboRules.Decide(At(3, 20, 1), _Settings, Env()), Is.EqualTo(LaboScheduledAction.Shutdown));
                // Started again at 9 pm after the 8 pm shutdown: it is left on until the next evening.
                Assert.That(LaboRules.Decide(At(3, 21), _Settings, Env(lastShutdown: At(3, 20, 1))), Is.EqualTo(LaboScheduledAction.None));
                Assert.That(LaboRules.Decide(At(4, 20, 5), _Settings, Env(lastShutdown: At(3, 20, 1))), Is.EqualTo(LaboScheduledAction.Shutdown));
                Assert.That(LaboRules.Decide(At(3, 20, 1), _Settings, Env(autoShutdown: false)), Is.EqualTo(LaboScheduledAction.None));
                Assert.That(LaboRules.Decide(At(3, 20, 1), _Settings, Env(running: false)), Is.EqualTo(LaboScheduledAction.None));
            });
        }

        void Interrupted_WhenNoJobOfThisProcessDrivesTheEnvironment_ShouldBeTrue()
        {
            var started = At(3, 9);

            Assert.Multiple(() =>
            {
                Assert.That(LaboRules.Interrupted(LaboState.Creating, jobRunning: false, At(3, 8), started), Is.True, "création d'avant le redémarrage");
                Assert.That(LaboRules.Interrupted(LaboState.Deleting, jobRunning: false, At(1, 8), started), Is.True);
                Assert.That(LaboRules.Interrupted(LaboState.Creating, jobRunning: false, At(3, 10), started), Is.False, "création qui démarre à peine");
                Assert.That(LaboRules.Interrupted(LaboState.Deleting, jobRunning: true, At(1, 8), started), Is.False);
                Assert.That(LaboRules.Interrupted(LaboState.Ready, jobRunning: false, At(1, 8), started), Is.False);
                Assert.That(LaboRules.Interrupted(LaboState.Failed, jobRunning: false, At(1, 8), started), Is.False);
            });
        }

        void VmNames_WhenManyVariantsAreTaken_ShouldStayUniqueAndShort()
        {
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "jmm-compil-12" };
            for (var variant = 2; variant <= 12; variant++)
                taken.Add(LaboRules.VmNames("Jean Marc Martin", "compil", 12, taken)[^1]);

            var name = LaboRules.VmNames("Jean Marc Martin", "compil", 12, taken)[^1];

            Assert.Multiple(() =>
            {
                Assert.That(taken, Does.Not.Contain(name));
                Assert.That(name.Length, Is.LessThanOrEqualTo(15));
            });
        }

        void Decide_WhenExpiredThenGraceOver_ShouldExpireThenDelete()
        {
            var expires = At(10, 12);

            Assert.Multiple(() =>
            {
                Assert.That(LaboRules.Decide(At(10, 12, 1), _Settings, Env(expires: expires)), Is.EqualTo(LaboScheduledAction.Expire));
                Assert.That(LaboRules.Decide(At(16, 12), _Settings, Env(LaboState.Expired, expires: expires)), Is.EqualTo(LaboScheduledAction.None));
                Assert.That(LaboRules.Decide(At(17, 12, 1), _Settings, Env(LaboState.Expired, expires: expires, notice: At(10, 12))), Is.EqualTo(LaboScheduledAction.Delete));
                Assert.That(LaboRules.Decide(At(20, 12), _Settings, Env(LaboState.Creating, expires: expires)), Is.EqualTo(LaboScheduledAction.None));
            });
        }

        void OwnerPrefix_WhenAnotherPersonHasTheSameInitials_ShouldAddANumberAndKeepExistingPrefixes()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LaboRules.OwnerPrefix("Julie Martin", [], []), Is.EqualTo("jm"), "personne d'autre : les initiales");
                Assert.That(LaboRules.OwnerPrefix("Julie Martin", [], ["jm"]), Is.EqualTo("jm2"), "un autre a jm");
                Assert.That(LaboRules.OwnerPrefix("Jean Michel", [], ["jm", "JM2"]), Is.EqualTo("jm3"), "jm et jm2 pris");
                Assert.That(LaboRules.OwnerPrefix("Julie Martin", ["jm"], ["jm"]), Is.EqualTo("jm"), "préfixe déjà utilisé : inchangé");
                Assert.That(LaboRules.OwnerPrefix("Julie Martin", ["jm2"], ["jm"]), Is.EqualTo("jm2"), "préfixe numéroté déjà utilisé : inchangé");
                Assert.That(LaboRules.OwnerPrefix("Julie Martin", ["xy"], ["jm"]), Is.EqualTo("jm2"), "préfixe étranger ignoré");
                Assert.That(LaboRules.VmNames("Julie Martin", "combo", 2, new HashSet<string>(), "jm2"), Is.EqualTo(new[] { "jm2-combo-1", "jm2-combo-2" }));
            });
        }

        void ShownSnapshotName_WhenALaboVmHasAPersonalSnapshot_ShouldGiveTheNameOfTheList()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LaboRules.ShownSnapshotName("perso-avant", ["labo", "jm"]), Is.EqualTo("avant"));
                Assert.That(LaboRules.ShownSnapshotName("perso-avant", ["LABO"]), Is.EqualTo("avant"), "casse ignorée");
                Assert.That(LaboRules.ShownSnapshotName("perso-avant", ["prod"]), Is.EqualTo("perso-avant"), "hors labo : nom réel");
                Assert.That(LaboRules.ShownSnapshotName("etat-propre", ["labo"]), Is.EqualTo("etat-propre"));
                Assert.That(LaboRules.ShownSnapshotName("perso-", ["labo"]), Is.EqualTo("perso-"));
            });
        }

        void VmNames_WhenOneNameIsTaken_ShouldNumberTheEnvironment()
        {
            // "combo-sso2-long" truncated gives "combo-sso2", already taken; case does not count (Windows machine name).
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "JM-COMBO-SSO2-2" };

            var names = LaboRules.VmNames("Julie Martin", "combo-sso2-long", 2, taken);

            Assert.Multiple(() =>
            {
                Assert.That(names, Is.EqualTo(new[] { "jm-combo2-1", "jm-combo2-2" }));
                Assert.That(names.All(n => n.Length <= 15), Is.True);
            });
        }

        void Decide_WhenNightlyResetAsked_ShouldResetOnceAfterTheHour()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LaboRules.Decide(At(4, 2, 1), _Settings, Env(nightlyReset: true, running: false)), Is.EqualTo(LaboScheduledAction.NightlyReset));
                Assert.That(LaboRules.Decide(At(4, 9), _Settings, Env(nightlyReset: true, lastReset: At(4, 2, 1), running: false)),
                    Is.EqualTo(LaboScheduledAction.None));
                Assert.That(LaboRules.Decide(At(4, 2, 1), _Settings, Env(running: false)), Is.EqualTo(LaboScheduledAction.None));
            });
        }

        void Decide_WhenFailed_ShouldOnlyDeleteOnceExpiryAndGraceArePassed()
        {
            var expires = At(10, 12);

            Assert.Multiple(() =>
            {
                Assert.That(LaboRules.Decide(At(11, 22), _Settings, Env(LaboState.Failed, expires: expires)), Is.EqualTo(LaboScheduledAction.None), "avant l'expiration : ni arrêt ni reset");
                Assert.That(LaboRules.Decide(At(16, 12), _Settings, Env(LaboState.Failed, expires: expires, notice: expires)), Is.EqualTo(LaboScheduledAction.None), "pendant le délai de grâce");
                Assert.That(LaboRules.Decide(At(17, 12, 1), _Settings, Env(LaboState.Failed, expires: expires, notice: expires)), Is.EqualTo(LaboScheduledAction.Delete));
                Assert.That(LaboRules.Decide(At(28, 12), _Settings, Env(LaboState.Failed, expires: expires)), Is.EqualTo(LaboScheduledAction.None), "its owner was never told");
                Assert.That(LaboRules.Decide(At(28, 12), _Settings, Env(LaboState.Failed, expires: expires, notice: At(25, 12))), Is.EqualTo(LaboScheduledAction.None), "told late: the whole grace from there");
            });
        }

        void Sizes_ShouldGiveSmallMediumLargeInMegabytesAndTemplateMeansNone()
        {
            var sizes = LaboRules.Sizes(2, 2, 2, 4, 4, 8);
            Assert.Multiple(() =>
            {
                Assert.That(sizes.Select(s => (s.Label, s.Cores, s.MemoryMb)), Is.EqualTo(new[] { ("S", 2, 2048L), ("M", 2, 4096L), ("L", 4, 8192L) }));
                Assert.That(LaboRules.Size(sizes, LaboSize.Medium)?.MemoryMb, Is.EqualTo(4096));
                Assert.That(LaboRules.Size(sizes, LaboSize.Template), Is.Null, "celle du template");
            });
        }

        void CheckQuota_WhenMemoryLeftIsTooSmall_ShouldGiveWhatIsLeft()
        {
            var quota = new LaboQuotaDto { Profile = Profiles.Developpeur, MaxEnvironments = 2, MaxMemoryMb = 16384, MaxDays = 30 };

            Assert.Multiple(() =>
            {
                Assert.That(LaboRules.CheckQuota(quota, 1, 6144, 14336, 30),
                    Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Error_Labo_QuotaMemory, 14.0, 10.0)));
                Assert.That(LaboRules.CheckQuota(quota, 1, 6144, 8192, 30), Is.Null);
            });
        }

        void VmName_WhenOwnerAndEnvironment_ShouldFitWindowsHostname(string owner, string environment, int index, string expected)
        {
            var name = LaboRules.VmName(owner, environment, index);

            Assert.Multiple(() =>
            {
                Assert.That(name, Is.EqualTo(expected));
                Assert.That(name.Length, Is.LessThanOrEqualTo(15));
            });
        }

        void SuggestName_WhenSourceAndTakenNames_ShouldGiveTheFirstFreeValidName(string source, string[] taken, string expected)
        {
            var name = LaboRules.SuggestName(source, taken);

            Assert.Multiple(() =>
            {
                Assert.That(name, Is.EqualTo(expected));
                Assert.That(LaboValidator.EnvironmentName(name), Is.Null);
            });
        }

        void SshCommand_WhenUserAndAddress_ShouldBeTheCommandToCopyElseNull() =>
            Assert.Multiple(() =>
            {
                Assert.That(LaboRules.SshCommand("debian", "172.21.140.12"), Is.EqualTo("ssh debian@172.21.140.12"));
                Assert.That(LaboRules.SshCommand("debian", null), Is.Null, "adresse pas encore lue");
                Assert.That(LaboRules.SshCommand(null, "172.21.140.12"), Is.Null, "VM Windows");
            });

        void NameIsCut_WhenEnvironmentNameTooLong_ShouldBeTrue()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LaboRules.NameIsCut("Claude", "t-fable-xhigh"), Is.True);
                Assert.That(LaboRules.NameIsCut("Claude", "test-sso"), Is.False);
            });
        }

        void CheckQuota_WhenModelIsLargerThanTheWholeQuota_ShouldSaySoRatherThanDeleteAnEnvironment()
        {
            var quota = new LaboQuotaDto { Profile = Profiles.SupportClient, MaxEnvironments = 1, MaxMemoryMb = 8192, MaxDays = 14 };

            var error = LaboRules.CheckQuota(quota, 0, 0, 10240, 14);

            Assert.That(error, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Error_Labo_ModelTooLarge, 10.0, 8.0)));
        }

        void VmNames_WhenTheEnvironmentEndsWithADigitAndIsTaken_ShouldSeparateTheVariant()
        {
            // "alma9-1" + variant 2 gave "cl-alma9-12-1" (alma9-12?): the variant is separated.
            var names = LaboRules.VmNames("Claire Lemoine", "alma9-1", 1, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "cl-alma9-1-1" });

            Assert.That(names, Is.EqualTo(new[] { "cl-alma9-1-2-1" }));
        }

        void CanSkipShutdown_WhenAskedAtTheGivenHour_ShouldOfferItOnlyBeforeTheHourAndWithoutNightlyReset(int hour, bool autoShutdown, bool nightlyReset, bool expected)
        {
            var now = new DateTimeOffset(2026, 11, 1, hour, 0, 0, TimeSpan.Zero);
            Assert.That(LaboRules.CanSkipShutdown(now, 20, autoShutdown, nightlyReset), Is.EqualTo(expected));
        }

        void AnsibleInventory_WhenLinuxVmsHaveAnAddress_ShouldListNameHostAndUser()
        {
            var yaml = LaboRules.AnsibleInventory([("web", "10.0.0.5", "debian"), ("win", "10.0.0.6", null), ("db", null, "debian"), ("app", "10.0.0.7", "ubuntu")]);
            Assert.That(yaml, Is.EqualTo("all:\n  hosts:\n    web:\n      ansible_host: 10.0.0.5\n      ansible_user: debian\n    app:\n      ansible_host: 10.0.0.7\n      ansible_user: ubuntu\n"));
        }

        void CheckQuota_WhenUsage_ShouldRefuseBeyondLimits(int used, long usedMb, long newMb, int days, bool allowed)
        {
            var quota = new LaboQuotaDto { MaxEnvironments = 2, MaxMemoryMb = 16384, MaxDays = 30 };

            Assert.That(LaboRules.CheckQuota(quota, used, usedMb, newMb, days) is null, Is.EqualTo(allowed));
        }

        void VmNames_WhenFree_ShouldKeepTheUsualNames()
        {
            var names = LaboRules.VmNames("Julie Martin", "combo-sso", 2, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "vm-build-1" });

            Assert.That(names, Is.EqualTo(new[] { "jm-combo-sso-1", "jm-combo-sso-2" }));
        }

        void AnsibleInventory_WhenNoLinuxVmIsReachable_ShouldGiveNull() =>
            Assert.That(LaboRules.AnsibleInventory([("win", "10.0.0.6", null)]), Is.Null);

        void EnvironmentName_WhenValue_ShouldFollowRule(string name, bool valid) =>
            Assert.That(LaboValidator.EnvironmentName(name) is null, Is.EqualTo(valid));

        void IsLinux_WhenOsType_ShouldRecognizeOnlyLinuxTypes(string? osType, bool linux) =>
            Assert.That(LaboRules.IsLinux(osType), Is.EqualTo(linux));

        void LinuxUser_WhenTemplateHasOrLacksACloudInitUser_ShouldKeepItsOwnElseTheSetting(string? template, string setting, string expected) =>
            Assert.That(LaboRules.LinuxUser(template, setting), Is.EqualTo(expected));

        void DeletionDue_WhenTheLastScheduledAttemptIsRecent_ShouldWaitForTheRetryDelay()
        {
            var now = new DateTimeOffset(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);
            Assert.Multiple(() =>
            {
                Assert.That(LaboRules.DeletionDue(null, now, TimeSpan.FromHours(6)), Is.True, "jamais tentée");
                Assert.That(LaboRules.DeletionDue(now.AddMinutes(-1), now, TimeSpan.FromHours(6)), Is.False, "pas un job par passe");
                Assert.That(LaboRules.DeletionDue(now.AddHours(-6), now, TimeSpan.FromHours(6)), Is.True);
            });
        }

        void TooManyKeys_WhenTheCeilingIsReached_ShouldRefuseOneMore() =>
            Assert.Multiple(() =>
            {
                Assert.That(LaboRules.TooManyKeys(19, 20), Is.False);
                Assert.That(LaboRules.TooManyKeys(20, 20), Is.True);
            });

        void Model_WhenNoVm_ShouldRefuse() =>
            Assert.That(LaboValidator.Model(new LaboModelRequest { Name = "Combo" }), Does.StartWith("Un modèle compte 1 à 6 VM, chacune avec un template et un rôl"));
    }

    /// <summary>Response of an action without an address (VM frozen by a snapshot): the displayed address stays, unless the VM is stopped or moved.</summary>
    [Test]
    public void KeepAddresses_WhenTheNewAnswerHasNoAddress_ShouldKeepItOnlyForARunningVmOnTheSameNode()
    {
        static LaboVmDto Vm(int id, string status, string node, string? ip) => new() { VmId = id, Status = status, Node = node, Ip = ip };
        var before = new LaboEnvironmentDto { Id = "e7", Name = "e7", Vms = [Vm(1, GuestStatuses.Running, "n1", "10.0.0.1"), Vm(2, GuestStatuses.Running, "n1", "10.0.0.2"), Vm(3, GuestStatuses.Running, "n1", "10.0.0.3")] };
        var after = new LaboEnvironmentDto { Id = "e7", Name = "e7", Vms = [Vm(1, GuestStatuses.Running, "n1", null), Vm(2, GuestStatuses.Stopped, "n1", null), Vm(3, GuestStatuses.Running, "n2", null)] };

        var kept = LaboRules.KeepAddresses(before, after);

        Assert.Multiple(() =>
        {
            Assert.That(kept.Vms.Select(v => v.Ip), Is.EqualTo(new[] { "10.0.0.1", null, null }));
            Assert.That(LaboRules.KeepAddresses(before with { Id = "e8" }, after).Vms[0].Ip, Is.Null, "autre environnement");
        });
    }
}
