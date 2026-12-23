using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Validation;
using Entities.Resources;
using System.Globalization;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class PasswordPolicyTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Checklist_WhenCurrentPasswordKnown_ShouldAddTheFourthRule", Checklist_WhenCurrentPasswordKnown_ShouldAddTheFourthRule),
            ("Checklist_WhenDisplayed_ShouldGiveShortLabelsAndKeepTheWholeRule", Checklist_WhenDisplayed_ShouldGiveShortLabelsAndKeepTheWholeRule),
            ("Validate_WhenPasswordContainsLoginInAnyCase_ShouldRefuse", Validate_WhenPasswordContainsLoginInAnyCase_ShouldRefuse),
            ("Validate_WhenSameAsCurrent_ShouldRefuse", Validate_WhenSameAsCurrent_ShouldRefuse),
            ("Validate_WhenElevenChars_ShouldRefuse", () => Validate_WhenPassword_ShouldFollowLengthAndTypes("Court-2026a", false)),
            ("Validate_WhenOnlyLowercaseAndDigits_ShouldRefuse", () => Validate_WhenPassword_ShouldFollowLengthAndTypes("motdepasse2026", false)),
            ("Validate_WhenOnlyUppercaseAndSymbols_ShouldRefuse", () => Validate_WhenPassword_ShouldFollowLengthAndTypes("MOTDEPASSE-ROUGE", false)),
            ("Validate_WhenThreeTypes_ShouldAccept", () => Validate_WhenPassword_ShouldFollowLengthAndTypes("labo-2026-octobre", true)),
            ("Validate_WhenSpaceUsedAsSymbol_ShouldAccept", () => Validate_WhenPassword_ShouldFollowLengthAndTypes("Labo 2026 octobre", true)),
            ("Validate_WhenAccentedLetters_ShouldCountThem", () => Validate_WhenPassword_ShouldFollowLengthAndTypes("Été-indien-2026", true)),
            ("Validate_WhenTooLong_ShouldRefuse", Validate_WhenTooLong_ShouldRefuse),
            ("Validate_WhenLoginHasTwoChars_ShouldOnlyRefuseTheSameValue", Validate_WhenLoginHasTwoChars_ShouldOnlyRefuseTheSameValue),
            ("""ClassCount_WhenCharacters_ShouldCountLowerUpperDigitSymbol ("aA1!", 4)""", () => ClassCount_WhenCharacters_ShouldCountLowerUpperDigitSymbol("aA1!", 4)),
            ("""ClassCount_WhenCharacters_ShouldCountLowerUpperDigitSymbol ("ab cd", 2)""", () => ClassCount_WhenCharacters_ShouldCountLowerUpperDigitSymbol("ab cd", 2)),
            ("""ClassCount_WhenCharacters_ShouldCountLowerUpperDigitSymbol ("ÉTÉ", 1)""", () => ClassCount_WhenCharacters_ShouldCountLowerUpperDigitSymbol("ÉTÉ", 1)),
            ("""ClassCount_WhenCharacters_ShouldCountLowerUpperDigitSymbol ("", 0)""", () => ClassCount_WhenCharacters_ShouldCountLowerUpperDigitSymbol("", 0)),
            ("""Strength_WhenPassword_ShouldGrowWithLengthAndVariety ("motdepasse", PasswordStrength.TooWeak)""", () => Strength_WhenPassword_ShouldGrowWithLengthAndVariety("motdepasse", PasswordStrength.TooWeak)),
            ("""Strength_WhenPassword_ShouldGrowWithLengthAndVariety ("labo-2026-oct", PasswordStrength.Fair)""", () => Strength_WhenPassword_ShouldGrowWithLengthAndVariety("labo-2026-oct", PasswordStrength.Fair)),
            ("""Strength_WhenPassword_ShouldGrowWithLengthAndVariety ("labo-2026-octobre", PasswordStrength.Good)""", () => Strength_WhenPassword_ShouldGrowWithLengthAndVariety("labo-2026-octobre", PasswordStrength.Good)),
            ("""Strength_WhenPassword_ShouldGrowWithLengthAndVariety ("Labo-2026-octobre", PasswordStrength.Strong)""", () => Strength_WhenPassword_ShouldGrowWithLengthAndVariety("Labo-2026-octobre", PasswordStrength.Strong)),
            ("Checklist_WhenNothingTyped_ShouldMeetNoRule", Checklist_WhenNothingTyped_ShouldMeetNoRule),
            ("Label_WhenNoShortLabel_ShouldFallBackToTheRule", Label_WhenNoShortLabel_ShouldFallBackToTheRule));

        void Checklist_WhenCurrentPasswordKnown_ShouldAddTheFourthRule()
        {
            var withoutCurrent = PasswordPolicy.Checklist("labo-2026", "sophie.laurent");
            var withCurrent = PasswordPolicy.Checklist("labo-2026-octobre", "sophie.laurent", "labo-2026-octobre");

            Assert.Multiple(() =>
            {
                Assert.That(withoutCurrent.Select(r => r.Met), Is.EqualTo(new[] { false, true, true }), "9 caractères, 3 types, sans l'identifiant");
                Assert.That(withCurrent, Has.Count.EqualTo(4));
                Assert.That(withCurrent[3].Met, Is.False, "identique à l'actuel");
            });
        }

        void Checklist_WhenDisplayed_ShouldGiveShortLabelsAndKeepTheWholeRule()
        {
            var rules = PasswordPolicy.Checklist("labo-2026-octobre", "sophie.laurent", "ancien");

            Assert.Multiple(() =>
            {
                Assert.That(rules.Select(r => r.Label), Is.EqualTo(new[] { "12 caractères", "3 types", "Sans l'identifiant", "Différent de l'actuel" }));
                Assert.That(rules.Select(r => r.Text), Has.All.Not.EqualTo(rules[0].Label), "la règle entière reste pour le survol");
                Assert.That(rules[1].Text, Does.Contain("minuscules"));
            });
        }

        void Validate_WhenPasswordContainsLoginInAnyCase_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PasswordPolicy.Validate("Julie.Martin-2026", "julie.martin"), Is.Not.Null);
                Assert.That(PasswordPolicy.Validate("Ma-AMA-cle-2026", "ama"), Is.Not.Null, "un identifiant de 3 caractères est cherché partout");
                Assert.That(PasswordPolicy.Validate("Julie-Martin-2026", "julie.martin"), Is.Null, "seul l'identifiant exact est refusé");
            });
        }

        void Validate_WhenSameAsCurrent_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PasswordPolicy.Validate("Labo-2026-octobre", "julie", "Labo-2026-octobre"), Is.Not.Null);
                Assert.That(PasswordPolicy.Validate("Labo-2026-novembre", "julie", "Labo-2026-octobre"), Is.Null);
            });
        }

        void Validate_WhenPassword_ShouldFollowLengthAndTypes(string password, bool valid) =>
            Assert.That(PasswordPolicy.Validate(password, "sophie.laurent") is null, Is.EqualTo(valid));

        void Validate_WhenTooLong_ShouldRefuse() =>
            Assert.That(PasswordPolicy.Validate("Aa1-" + new string('x', PasswordPolicy.MaxLength), "sophie.laurent"), Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Account_Password_TooLong, PasswordPolicy.MaxLength)));

        void Validate_WhenLoginHasTwoChars_ShouldOnlyRefuseTheSameValue() =>
            Assert.That(PasswordPolicy.Validate("Am-sous-la-pluie-26", "am"), Is.Null, "un identifiant de 2 caractères ne peut pas interdire toute combinaison");

        void ClassCount_WhenCharacters_ShouldCountLowerUpperDigitSymbol(string password, int expected) =>
            Assert.That(PasswordPolicy.ClassCount(password), Is.EqualTo(expected));

        void Strength_WhenPassword_ShouldGrowWithLengthAndVariety(string password, PasswordStrength expected) =>
            Assert.That(PasswordPolicy.Strength(password, "sophie.laurent"), Is.EqualTo(expected));

        void Checklist_WhenNothingTyped_ShouldMeetNoRule() =>
            Assert.That(PasswordPolicy.Checklist("", "sophie.laurent", "").Any(r => r.Met), Is.False);

        void Label_WhenNoShortLabel_ShouldFallBackToTheRule() =>
            Assert.That(new PasswordRuleCheck("Au moins 12 caractères", true).Label, Is.EqualTo("Au moins 12 caractères"));
    }
}

[TestFixture]
public sealed class PasswordGeneratorTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Generate_WhenCalled_ShouldGiveSixteenUnambiguousCharsOfEveryType", Generate_WhenCalled_ShouldGiveSixteenUnambiguousCharsOfEveryType),
            ("Generate_WhenCalledTwice_ShouldDiffer", Generate_WhenCalledTwice_ShouldDiffer),
            ("Temporary_WhenShortLogin_ShouldAlwaysPassThePolicy", Temporary_WhenShortLogin_ShouldAlwaysPassThePolicy),
            ("Generate_WhenShorterThanFour_ShouldThrow", Generate_WhenShorterThanFour_ShouldThrow));

        void Generate_WhenCalled_ShouldGiveSixteenUnambiguousCharsOfEveryType()
        {
            for (var i = 0; i < 200; i++)
            {
                var password = PasswordGenerator.Generate();
                Assert.Multiple(() =>
                {
                    Assert.That(password, Has.Length.EqualTo(PasswordGenerator.DefaultLength));
                    Assert.That(PasswordPolicy.ClassCount(password), Is.EqualTo(4), password);
                    Assert.That(password.All(PasswordGenerator.Alphabet.Contains), Is.True, password);
                    Assert.That(password.IndexOfAny(['0', 'O', '1', 'l', 'I']), Is.EqualTo(-1), "aucun caractère ambigu : " + password);
                });
            }
        }

        void Generate_WhenCalledTwice_ShouldDiffer()
        {
            var first = PasswordGenerator.Generate();
            var second = PasswordGenerator.Generate();

            Assert.That(second, Is.Not.EqualTo(first));
        }

        void Temporary_WhenShortLogin_ShouldAlwaysPassThePolicy()
        {
            // With a 3-letter identifier from the alphabet, one draw in a few thousand would contain it: it is then redone.
            for (var i = 0; i < 500; i++)
                Assert.That(PasswordPolicy.Validate(PasswordGenerator.Temporary("abc"), "abc"), Is.Null);
        }

        void Generate_WhenShorterThanFour_ShouldThrow() =>
            Assert.That(() => PasswordGenerator.Generate(3), Throws.InstanceOf<ArgumentOutOfRangeException>());
    }
}

[TestFixture]
public sealed class AccountRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("WithheldUntilPasswordChange_WhenTemporaryPassword_ShouldRemoveEveryRight", WithheldUntilPasswordChange_WhenTemporaryPassword_ShouldRemoveEveryRight),
            ("ParseReservedLogins_WhenList_ShouldTrimAndIgnoreCase", ParseReservedLogins_WhenList_ShouldTrimAndIgnoreCase),
            ("WithheldUntilPasswordChange_WhenPasswordChosen_ShouldKeepTheAccess", WithheldUntilPasswordChange_WhenPasswordChosen_ShouldKeepTheAccess),
            ("""KindOf_WhenPrincipal_ShouldGiveTheAccountOrigin ("user:3f2a", false, AccountKind.Local)""", () => KindOf_WhenPrincipal_ShouldGiveTheAccountOrigin("user:3f2a", false, AccountKind.Local)),
            ("""KindOf_WhenPrincipal_ShouldGiveTheAccountOrigin ("local:admin", false, AccountKind.Configuration)""", () => KindOf_WhenPrincipal_ShouldGiveTheAccountOrigin("local:admin", false, AccountKind.Configuration)),
            ("""KindOf_WhenPrincipal_ShouldGiveTheAccountOrigin ("7c9e6679-7425-40de-944b-e07fc1f90ae7", false, AccountKind.Entra)""", () => KindOf_WhenPrincipal_ShouldGiveTheAccountOrigin("7c9e6679-7425-40de-944b-e07fc1f90ae7", false, AccountKind.Entra)),
            ("""KindOf_WhenPrincipal_ShouldGiveTheAccountOrigin ("dev-demo@local", true, AccountKind.Development)""", () => KindOf_WhenPrincipal_ShouldGiveTheAccountOrigin("dev-demo@local", true, AccountKind.Development)),
            ("""KindOf_WhenPrincipal_ShouldGiveTheAccountOrigin ("user:3f2a", true, AccountKind.Local)""", () => KindOf_WhenPrincipal_ShouldGiveTheAccountOrigin("user:3f2a", true, AccountKind.Local)),
            ("""LocalId_WhenPrincipal_ShouldStripTheLocalPrefixOnly ("user:3f2a", "3f2a")""", () => LocalId_WhenPrincipal_ShouldStripTheLocalPrefixOnly("user:3f2a", "3f2a")),
            ("""LocalId_WhenPrincipal_ShouldStripTheLocalPrefixOnly ("user:", null)""", () => LocalId_WhenPrincipal_ShouldStripTheLocalPrefixOnly("user:", null)),
            ("""LocalId_WhenPrincipal_ShouldStripTheLocalPrefixOnly ("local:admin", null)""", () => LocalId_WhenPrincipal_ShouldStripTheLocalPrefixOnly("local:admin", null)),
            ("""LocalId_WhenPrincipal_ShouldStripTheLocalPrefixOnly ("3f2a", null)""", () => LocalId_WhenPrincipal_ShouldStripTheLocalPrefixOnly("3f2a", null)),
            ("ParseReservedLogins_WhenEmpty_ShouldReserveAdmin (null)", () => ParseReservedLogins_WhenEmpty_ShouldReserveAdmin(null)),
            ("""ParseReservedLogins_WhenEmpty_ShouldReserveAdmin ("")""", () => ParseReservedLogins_WhenEmpty_ShouldReserveAdmin("")),
            ("""ParseReservedLogins_WhenEmpty_ShouldReserveAdmin ("  ")""", () => ParseReservedLogins_WhenEmpty_ShouldReserveAdmin("  ")));

        void WithheldUntilPasswordChange_WhenTemporaryPassword_ShouldRemoveEveryRight()
        {
            var grants = AccessRules.Grants([new AssignmentDto { PrincipalId = "user:1", Profile = Profiles.Developpeur, ScopeType = ScopeType.Labo }]);
            var access = new EffectiveAccessDto
            {
                PrincipalId = "user:1", DisplayName = "Julie", Profiles = [Profiles.Developpeur], Spaces = AccessRules.SpacesOf(grants),
                Roles = AccessRules.RolesOf(grants), Grants = grants, MustChangePassword = true
            };

            var withheld = AccountRules.WithheldUntilPasswordChange(access);

            Assert.Multiple(() =>
            {
                Assert.That(withheld.Grants, Is.Empty);
                Assert.That(withheld.Roles, Is.Empty);
                Assert.That(withheld.Spaces, Is.Empty);
                Assert.That(withheld.Profiles, Is.Empty);
                Assert.That(withheld is { Active: true, MustChangePassword: true, DisplayName: "Julie" }, Is.True, "identité gardée pour « Mon compte »");
            });
        }

        void ParseReservedLogins_WhenList_ShouldTrimAndIgnoreCase()
        {
            var reserved = AccountRules.ParseReservedLogins(" Admin , jdoe ,,");

            Assert.Multiple(() =>
            {
                Assert.That(reserved, Has.Count.EqualTo(2));
                Assert.That(reserved.Contains("admin"), Is.True);
                Assert.That(reserved.Contains("JDOE"), Is.True);
            });
        }

        void WithheldUntilPasswordChange_WhenPasswordChosen_ShouldKeepTheAccess()
        {
            var access = new EffectiveAccessDto { PrincipalId = "user:1", Roles = [UserRoles.WilcoLabo] };

            Assert.That(AccountRules.WithheldUntilPasswordChange(access), Is.SameAs(access));
        }

        void KindOf_WhenPrincipal_ShouldGiveTheAccountOrigin(string principal, bool devMode, AccountKind expected) =>
            Assert.That(AccountRules.KindOf(principal, devMode), Is.EqualTo(expected));

        void LocalId_WhenPrincipal_ShouldStripTheLocalPrefixOnly(string principal, string? expected) =>
            Assert.That(AccountRules.LocalId(principal), Is.EqualTo(expected));

        void ParseReservedLogins_WhenEmpty_ShouldReserveAdmin(string? setting) =>
            Assert.That(AccountRules.ParseReservedLogins(setting), Is.EquivalentTo(new[] { "admin" }));
    }
}
