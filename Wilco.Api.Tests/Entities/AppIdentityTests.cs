using System.Globalization;
using Entities.Localization;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Application name (white label): the "{app}" token becomes the configured name in Text.T and Messages.resx, in French as in
///     English; an invalid name falls back to the default. The name changed here only applies to the test (<see cref="AppIdentity.Use" />).
/// </summary>
[TestFixture]
public sealed class AppIdentityTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Messages_WhenNameChanged_ShouldShowTheNewNameInBothLanguages", Messages_WhenNameChanged_ShouldShowTheNewNameInBothLanguages),
            ("ProposedTokenId_WhenNameIsSet_ShouldUseItForUserAndToken", ProposedTokenId_WhenNameIsSet_ShouldUseItForUserAndToken),
            ("DefaultName_WhenNothingIsSet_ShouldBeTheOneOfTheSettingsCatalog", DefaultName_WhenNothingIsSet_ShouldBeTheOneOfTheSettingsCatalog),
            ("T_WhenNameChanged_ShouldShowTheNewNameInBothLanguages", T_WhenNameChanged_ShouldShowTheNewNameInBothLanguages),
            ("T_WhenTextHasTheToken_ShouldShowTheDefaultNameInBothLanguages", T_WhenTextHasTheToken_ShouldShowTheDefaultNameInBothLanguages),
            ("Use_WhenDisposed_ShouldGiveBackThePreviousName", Use_WhenDisposed_ShouldGiveBackThePreviousName),
            ("T_WhenTokenAndValues_ShouldReplaceTheTokenBeforeFormatting", T_WhenTokenAndValues_ShouldReplaceTheTokenBeforeFormatting),
            ("Apply_WhenTextHasTheSlugToken_ShouldWriteTheIdentifier", Apply_WhenTextHasTheSlugToken_ShouldWriteTheIdentifier),
            ("PveScript_WhenNameHasAnApostrophe_ShouldQuoteItForTheShell", PveScript_WhenNameHasAnApostrophe_ShouldQuoteItForTheShell),
            ("""Slug_WhenName_ShouldGiveALowercaseIdentifier ("Wilco", "wilco")""", () => Slug_WhenName_ShouldGiveALowercaseIdentifier("Wilco", "wilco")),
            ("""Slug_WhenName_ShouldGiveALowercaseIdentifier ("wilco", "wilco")""", () => Slug_WhenName_ShouldGiveALowercaseIdentifier("wilco", "wilco")),
            ("""Slug_WhenName_ShouldGiveALowercaseIdentifier ("  Ops Été / Hiver  ", "ops-ete-hiver")""", () => Slug_WhenName_ShouldGiveALowercaseIdentifier("  Ops Été / Hiver  ", "ops-ete-hiver")),
            ("""Slug_WhenName_ShouldGiveALowercaseIdentifier ("42 Ops", "app-42-ops")""", () => Slug_WhenName_ShouldGiveALowercaseIdentifier("42 Ops", "app-42-ops")),
            ("""Slug_WhenName_ShouldGiveALowercaseIdentifier ("***", "app")""", () => Slug_WhenName_ShouldGiveALowercaseIdentifier("***", "app")),
            ("Messages_WhenLoaded_ShouldBeReadThroughTheAppNameResourceManager", Messages_WhenLoaded_ShouldBeReadThroughTheAppNameResourceManager),
            ("""Normalize_WhenNameGiven_ShouldKeepAValidNameOrTheDefault ("  Acme Ops  ", "Acme Ops")""", () => Normalize_WhenNameGiven_ShouldKeepAValidNameOrTheDefault("  Acme Ops  ", "Acme Ops")),
            ("""Normalize_WhenNameGiven_ShouldKeepAValidNameOrTheDefault ("", "wilco")""", () => Normalize_WhenNameGiven_ShouldKeepAValidNameOrTheDefault("", "wilco")),
            ("""Normalize_WhenNameGiven_ShouldKeepAValidNameOrTheDefault ("   ", "wilco")""", () => Normalize_WhenNameGiven_ShouldKeepAValidNameOrTheDefault("   ", "wilco")),
            ("""Normalize_WhenNameGiven_ShouldKeepAValidNameOrTheDefault (null, "wilco")""", () => Normalize_WhenNameGiven_ShouldKeepAValidNameOrTheDefault(null, "wilco")),
            ("""Normalize_WhenNameGiven_ShouldKeepAValidNameOrTheDefault ("Acme {0}", "wilco")""", () => Normalize_WhenNameGiven_ShouldKeepAValidNameOrTheDefault("Acme {0}", "wilco")),
            ("""Normalize_WhenNameGiven_ShouldKeepAValidNameOrTheDefault ("Acme\r\nBcc: x@y.z", "wilco")""", () => Normalize_WhenNameGiven_ShouldKeepAValidNameOrTheDefault("Acme\r\nBcc: x@y.z", "wilco")),
            ("Normalize_WhenNameTooLong_ShouldGiveTheDefault", Normalize_WhenNameTooLong_ShouldGiveTheDefault),
            ("""Validate_WhenAppNameSaved_ShouldRefuseAnUnusableName ("Acme Ops", true)""", () => Validate_WhenAppNameSaved_ShouldRefuseAnUnusableName("Acme Ops", true)),
            ("""Validate_WhenAppNameSaved_ShouldRefuseAnUnusableName ("L'outil d'Acme", true)""", () => Validate_WhenAppNameSaved_ShouldRefuseAnUnusableName("L'outil d'Acme", true)),
            ("""Validate_WhenAppNameSaved_ShouldRefuseAnUnusableName ("", false)""", () => Validate_WhenAppNameSaved_ShouldRefuseAnUnusableName("", false)),
            ("""Validate_WhenAppNameSaved_ShouldRefuseAnUnusableName ("Acme {app}", false)""", () => Validate_WhenAppNameSaved_ShouldRefuseAnUnusableName("Acme {app}", false)));

        void Messages_WhenNameChanged_ShouldShowTheNewNameInBothLanguages()
        {
            using (new CultureScope(Languages.FrenchCulture))
                Assert.That(Messages.Integration_Message_Open, Is.EqualTo("Ouvrir dans wilco"));

            using var _ = AppIdentity.Use("Acme Ops");
            Assert.Multiple(() =>
            {
                using (new CultureScope(Languages.FrenchCulture))
                {
                    Assert.That(Messages.Integration_Message_Open, Is.EqualTo("Ouvrir dans Acme Ops"));
                    Assert.That(string.Format(CultureInfo.CurrentCulture, Messages.Integration_Test_TeamsBody, "Julie"), Does.Contain("de Acme Ops").And.EndWith("Julie."));
                }

                using (new CultureScope(Languages.EnglishCulture))
                    Assert.That(Messages.Integration_Message_Open, Is.EqualTo("Open in Acme Ops"));
            });
        }

        void ProposedTokenId_WhenNameIsSet_ShouldUseItForUserAndToken()
        {
            using var _ = AppIdentity.Use("wilco");
            Assert.Multiple(() =>
            {
                Assert.That(AppIdentity.ProposedTokenId(pbs: false), Is.EqualTo("wilco@pve!wilco"));
                Assert.That(AppIdentity.ProposedTokenId(pbs: true), Is.EqualTo("wilco@pbs!wilco"));
                Assert.That(ProxmoxValidator.TokenId(AppIdentity.ProposedTokenId(pbs: false)), Is.Null, "identifiant accepté par le formulaire");
            });
            using var wilco = AppIdentity.Use("Wilco");
            Assert.That(AppIdentity.ProposedTokenId(pbs: false), Is.EqualTo("wilco@pve!wilco"));
        }

        void DefaultName_WhenNothingIsSet_ShouldBeTheOneOfTheSettingsCatalog() =>
            Assert.Multiple(() =>
            {
                Assert.That(AppIdentity.DefaultName, Is.EqualTo(IdentitySettings.AppName.Default));
                Assert.That(IdentitySettings.AppName.Public, Is.True, "l'interface lit le nom avec les paramètres publics");
                Assert.That(SettingsCatalog.Find("identite.configuree"), Is.Null, "premier lancement : pas de réglage avant son assistant");
            });

        void T_WhenNameChanged_ShouldShowTheNewNameInBothLanguages()
        {
            using var _ = AppIdentity.Use("Acme Ops");

            using (new CultureScope(Languages.FrenchCulture))
                Assert.That(Text.T("Rapports - {app}"), Is.EqualTo("Rapports - Acme Ops"));
            using (new CultureScope(Languages.EnglishCulture))
                Assert.That(Text.T("Rapports - {app}"), Is.EqualTo("Reports - Acme Ops"));
        }

        void T_WhenTextHasTheToken_ShouldShowTheDefaultNameInBothLanguages()
        {
            using (new CultureScope(Languages.FrenchCulture))
                Assert.That(Text.T("Rapports - {app}"), Is.EqualTo("Rapports - wilco"));
            using (new CultureScope(Languages.EnglishCulture))
                Assert.That(Text.T("Rapports - {app}"), Is.EqualTo("Reports - wilco"));
        }

        void Use_WhenDisposed_ShouldGiveBackThePreviousName()
        {
            var before = AppIdentity.Name;
            using (AppIdentity.Use("Acme Ops"))
                Assert.That(AppIdentity.Name, Is.EqualTo("Acme Ops"));

            Assert.That(AppIdentity.Name, Is.EqualTo(before));
        }

        void T_WhenTokenAndValues_ShouldReplaceTheTokenBeforeFormatting()
        {
            using var _ = AppIdentity.Use("Acme Ops");
            using var culture = new CultureScope(Languages.EnglishCulture);

            Assert.That(Text.T("{0} - {app}", "vm-web1"), Is.EqualTo("vm-web1 - Acme Ops"));
        }

        void Apply_WhenTextHasTheSlugToken_ShouldWriteTheIdentifier()
        {
            using var _ = AppIdentity.Use("Acme Ops");
            Assert.That(AppIdentity.Apply("pveum user add {app-id}@pve --comment \"{app}\""), Is.EqualTo("pveum user add acme-ops@pve --comment \"Acme Ops\""));
        }

        void PveScript_WhenNameHasAnApostrophe_ShouldQuoteItForTheShell()
        {
            using var _ = AppIdentity.Use("L'outil $HOME");

            Assert.That(TokenCommands.PveScript("wilco@pve!jeton"), Does.Contain("--comment 'L'\\''outil $HOME jeton-auto'"));
        }

        void Slug_WhenName_ShouldGiveALowercaseIdentifier(string name, string expected) =>
            Assert.That(AppIdentity.Slug(name), Is.EqualTo(expected));

        void Messages_WhenLoaded_ShouldBeReadThroughTheAppNameResourceManager() =>
            Assert.That(Messages.ResourceManager, Is.InstanceOf<AppNameResourceManager>());

        void Normalize_WhenNameGiven_ShouldKeepAValidNameOrTheDefault(string? name, string expected) =>
            Assert.That(AppIdentity.Normalize(name), Is.EqualTo(expected));

        void Normalize_WhenNameTooLong_ShouldGiveTheDefault() =>
            Assert.That(AppIdentity.Normalize(new string('a', AppIdentity.MaxLength + 1)), Is.EqualTo(AppIdentity.DefaultName));

        void Validate_WhenAppNameSaved_ShouldRefuseAnUnusableName(string value, bool valid) =>
            Assert.That(SettingRules.Validate(IdentitySettings.AppName, value) is null, Is.EqualTo(valid));
    }
}
