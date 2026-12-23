using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class EmailVerificationRulesTests
{
    private const string User = "u1";
    private const string Mail = "nina.roux@example.com";
    private static readonly DateTimeOffset _Now = new(2026, 10, 22, 10, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Hash_WhenSameCodeForAnotherAddressOrAccount_ShouldDiffer", Hash_WhenSameCodeForAnotherAddressOrAccount_ShouldDiffer),
            ("Check_WhenRightCode_ShouldAccept", () => Check_WhenCodeTyped_ShouldFollowExpiryAndAttempts("123 456", 0, 0, EmailCodeCheck.Accepted)),
            ("Check_WhenWrongCode_ShouldRefuse", () => Check_WhenCodeTyped_ShouldFollowExpiryAndAttempts("654321", 0, 0, EmailCodeCheck.Wrong)),
            ("Check_WhenMalformedCode_ShouldCountAsWrong", () => Check_WhenCodeTyped_ShouldFollowExpiryAndAttempts("12", 0, 0, EmailCodeCheck.Wrong)),
            ("Check_WhenExpired_ShouldRefuseEvenTheRightCode", () => Check_WhenCodeTyped_ShouldFollowExpiryAndAttempts("123456", 0, 20, EmailCodeCheck.Expired)),
            ("Check_WhenNoAttemptLeft_ShouldRefuseEvenTheRightCode", () => Check_WhenCodeTyped_ShouldFollowExpiryAndAttempts("123456", 5, 0, EmailCodeCheck.NoAttemptsLeft)),
            ("MustVerify_WhenNotLocal_ShouldNotAsk", MustVerify_WhenNotLocal_ShouldNotAsk),
            ("NewCode_WhenDrawn_ShouldBeSixDigits", NewCode_WhenDrawn_ShouldBeSixDigits),
            ("Normalize_WhenSixDigits_ShouldKeepThem", () => Normalize_WhenTyped_ShouldKeepSixDigits("123456", "123456")),
            ("Normalize_WhenSpaced_ShouldKeepDigitsOnly", () => Normalize_WhenTyped_ShouldKeepSixDigits(" 123 456 ", "123456")),
            ("Normalize_WhenTooShort_ShouldRefuse", () => Normalize_WhenTyped_ShouldKeepSixDigits("12345", null)),
            ("Normalize_WhenLetters_ShouldRefuse", () => Normalize_WhenTyped_ShouldKeepSixDigits("abcdef", null)),
            ("Normalize_WhenEmpty_ShouldRefuse", () => Normalize_WhenTyped_ShouldKeepSixDigits(null, null)),
            ("Check_WhenNoPendingCode_ShouldSayNoCode", Check_WhenNoPendingCode_ShouldSayNoCode),
            ("AttemptsLeft_WhenOneWrong_ShouldLeaveFour", () => AttemptsLeft_WhenWrongCodes_ShouldCountDown(1, 5, 4)),
            ("AttemptsLeft_WhenAllUsed_ShouldLeaveNone", () => AttemptsLeft_WhenWrongCodes_ShouldCountDown(5, 5, 0)),
            ("AttemptsLeft_WhenSettingZero_ShouldStillAllowOne", () => AttemptsLeft_WhenWrongCodes_ShouldCountDown(1, 0, 0)),
            ("ResendWaitSeconds_WhenSameAddressJustSent_ShouldWaitTheRest", () => ResendWait_WhenSecondsAgo_ShouldWait(Mail, 5, 30, 25)),
            ("ResendWaitSeconds_WhenSameAddressInOtherCase_ShouldWaitToo", () => ResendWait_WhenSecondsAgo_ShouldWait("Nina.Roux@Example.com", 12, 30, 18)),
            ("ResendWaitSeconds_WhenDelayPassed_ShouldAllowANewCode", () => ResendWait_WhenSecondsAgo_ShouldWait(Mail, 30, 30, 0)),
            ("ResendWaitSeconds_WhenDelaySetToZero_ShouldNeverWait", () => ResendWait_WhenSecondsAgo_ShouldWait(Mail, 1, 0, 0)),
            ("ResendWaitSeconds_WhenAnotherAddress_ShouldNotWait", () => ResendWait_WhenSecondsAgo_ShouldWait("nina.autre@example.com", 1, 30, 0)),
            ("ResendWaitSeconds_WhenNothingPendingOrExpired_ShouldNotWait", ResendWait_WhenNothingPendingOrExpired_ShouldNotWait),
            ("Mask_WhenAddress_ShouldKeepFirstLetterAndDomain", () => Mask_WhenShown_ShouldHideTheLocalPart("jordan@example.net", "j•••@example.net")),
            ("Mask_WhenNoLocalPart_ShouldHideAll", () => Mask_WhenShown_ShouldHideTheLocalPart("@example.net", "•••")),
            ("Mask_WhenNoAt_ShouldHideAll", () => Mask_WhenShown_ShouldHideTheLocalPart("pas-une-adresse", "•••")),
            ("MustVerify_WhenLocalUnverified_ShouldAsk", () => MustVerify_WhenAccount_ShouldOnlyAskLocalAccounts(AccountKind.Local, false, false, true)),
            ("MustVerify_WhenLocalVerified_ShouldNotAsk", () => MustVerify_WhenAccount_ShouldOnlyAskLocalAccounts(AccountKind.Local, false, true, false)),
            ("MustVerify_WhenNoEmail_ShouldInviteToAddOne", () => Assert.That(EmailVerificationRules.MustVerify(AccountKind.Local, false, null, null), Is.True)),
            ("MustVerify_WhenEmailNotVerified_ShouldBeTrue", () => Assert.That(EmailVerificationRules.MustVerify(AccountKind.Local, false, Mail, null), Is.True)),
            ("MustVerify_WhenBreakGlass_ShouldNeverAsk", () => MustVerify_WhenAccount_ShouldOnlyAskLocalAccounts(AccountKind.Local, true, false, false)));

        void Hash_WhenSameCodeForAnotherAddressOrAccount_ShouldDiffer()
        {
            var hash = EmailVerificationRules.Hash(User, Mail, "123456");

            Assert.Multiple(() =>
            {
                Assert.That(hash, Does.Not.Contain("123456"));
                Assert.That(EmailVerificationRules.Hash(User, " Nina.Roux@Example.com ", "123456"), Is.EqualTo(hash), "casse et espaces ignorés");
                Assert.That(EmailVerificationRules.Hash(User, "autre@example.com", "123456"), Is.Not.EqualTo(hash));
                Assert.That(EmailVerificationRules.Hash("u2", Mail, "123456"), Is.Not.EqualTo(hash));
            });
        }

        void Check_WhenCodeTyped_ShouldFollowExpiryAndAttempts(string code, int attempts, int minutesLater, EmailCodeCheck expected)
        {
            var stored = EmailVerificationRules.Hash(User, Mail, "123456");

            var check = EmailVerificationRules.Check(stored, _Now.AddMinutes(15), attempts, 5, User, Mail, code, _Now.AddMinutes(minutesLater));

            Assert.That(check, Is.EqualTo(expected));
        }

        void MustVerify_WhenNotLocal_ShouldNotAsk()
        {
            var others = Enum.GetValues<AccountKind>().Where(k => k != AccountKind.Local);

            Assert.That(others.Select(k => EmailVerificationRules.MustVerify(k, false, Mail, null)), Has.All.False);
        }

        void NewCode_WhenDrawn_ShouldBeSixDigits() =>
            Assert.That(Enumerable.Range(0, 100).Select(_ => EmailVerificationRules.NewCode()), Has.All.Match("^[0-9]{6}$"));

        void Normalize_WhenTyped_ShouldKeepSixDigits(string? typed, string? expected) =>
            Assert.That(EmailVerificationRules.Normalize(typed), Is.EqualTo(expected));

        void ResendWait_WhenSecondsAgo_ShouldWait(string asked, int secondsAgo, int minimum, int expected) =>
            Assert.That(EmailVerificationRules.ResendWaitSeconds(
                new PendingEmailCode(Mail, VerificationChannel.Mail, _Now.AddSeconds(-secondsAgo), _Now.AddMinutes(15)), asked, VerificationChannel.Mail, _Now,
                minimum), Is.EqualTo(expected));

        void ResendWait_WhenNothingPendingOrExpired_ShouldNotWait()
        {
            Assert.That(EmailVerificationRules.ResendWaitSeconds(null, Mail, VerificationChannel.Mail, _Now, 30), Is.Zero);
            // An expired code holds nobody back, even one sent 5 s ago (configured delay longer than the validity).
            Assert.That(EmailVerificationRules.ResendWaitSeconds(
                new PendingEmailCode(Mail, VerificationChannel.Mail, _Now.AddSeconds(-5), _Now.AddSeconds(-1)), Mail, VerificationChannel.Mail, _Now, 300), Is.Zero);
        }

        void Check_WhenNoPendingCode_ShouldSayNoCode() =>
            Assert.That(EmailVerificationRules.Check(null, _Now.AddMinutes(15), 0, 5, User, Mail, "123456", _Now), Is.EqualTo(EmailCodeCheck.NoCode));

        void AttemptsLeft_WhenWrongCodes_ShouldCountDown(int attempts, int max, int expected) =>
            Assert.That(EmailVerificationRules.AttemptsLeft(attempts, max), Is.EqualTo(expected));

        void Mask_WhenShown_ShouldHideTheLocalPart(string email, string expected) =>
            Assert.That(EmailVerificationRules.Mask(email), Is.EqualTo(expected));

        void MustVerify_WhenAccount_ShouldOnlyAskLocalAccounts(AccountKind kind, bool breakGlass, bool verified, bool expected) =>
            Assert.That(EmailVerificationRules.MustVerify(kind, breakGlass, Mail, verified ? _Now : null), Is.EqualTo(expected));
    }
}
