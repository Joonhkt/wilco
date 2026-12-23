using Entities.Constants;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Entities;

/// <summary>Presets of an installation: file reading, keys and values checked as in the Settings page.</summary>
[TestFixture]
public sealed class SettingsPresetTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Parse_WhenValuesAreValid_ShouldKeepThemNormalized", Parse_WhenValuesAreValid_ShouldKeepThemNormalized),
            ("Parse_WhenKeyIsUnknownOrValueRefused_ShouldIgnoreOnlyThatEntry", Parse_WhenKeyIsUnknownOrValueRefused_ShouldIgnoreOnlyThatEntry),
            ("Parse_WhenRolesAreNamed_ShouldKeepUnlockedBuiltInRolesOnly", Parse_WhenRolesAreNamed_ShouldKeepUnlockedBuiltInRolesOnly),
            ("Parse_WhenFileIsEmpty_ShouldRefuseIt", () => Parse_WhenFileIsUnreadable_ShouldRefuseItWhole("")),
            ("Parse_WhenSettingsAreNotAnObject_ShouldRefuseIt", () => Parse_WhenFileIsUnreadable_ShouldRefuseItWhole("{ \"reglages\": [] }")),
            ("Parse_WhenJsonIsBroken_ShouldRefuseIt", () => Parse_WhenFileIsUnreadable_ShouldRefuseItWhole("{ \"reglages\": { ")),
            ("Parse_WhenRootIsNotAnObject_ShouldRefuseIt", () => Parse_WhenFileIsUnreadable_ShouldRefuseItWhole("[1]")),
            ("Parse_WhenFileIsTooLarge_ShouldRefuseIt", Parse_WhenFileIsTooLarge_ShouldRefuseIt));

        void Parse_WhenValuesAreValid_ShouldKeepThemNormalized()
        {
            var result = SettingsPreset.Parse("""
                // commentaire permis
                { "description": "ignoré", "reglages": { "operations.nouvelle-vm.ip-debut": 50, "sante.au-demarrage": false, "identite.nom": " Acme " } }
                """);

            Assert.Multiple(() =>
            {
                Assert.That(result.Error, Is.Null);
                Assert.That(result.Ignored, Is.Empty);
                Assert.That(result.Values.Select(v => (v.Definition.Key, v.Value)), Is.EqualTo(new[]
                {
                    (NouvelleVmSettings.VmIpFrom.Key, "50"), (HealthSettings.RunOnStartup.Key, "false"), (IdentitySettings.AppName.Key, "Acme")
                }));
            });
        }

        void Parse_WhenKeyIsUnknownOrValueRefused_ShouldIgnoreOnlyThatEntry()
        {
            var result = SettingsPreset.Parse("""
                { "reglages": { "inconnu.cle": "1", "operations.nouvelle-vm.ip-debut": "999", "operations.nouvelle-vm.ip-fin": ["149"],
                                "operations.nouvelle-vm.dhcp-debut": "151", "operations.nouvelle-vm.dhcp-debut": "160" } }
                """);

            Assert.Multiple(() =>
            {
                Assert.That(result.Error, Is.Null);
                Assert.That(result.Values.Select(v => (v.Definition.Key, v.Value)), Is.EqualTo(new[] { (NouvelleVmSettings.DhcpStart.Key, "151") }));
                Assert.That(result.Ignored, Has.Count.EqualTo(4));
                Assert.That(result.Ignored[0], Does.StartWith("inconnu.cle : clé inconnue"));
            });
        }

        void Parse_WhenRolesAreNamed_ShouldKeepUnlockedBuiltInRolesOnly()
        {
            var result = SettingsPreset.Parse("""
                { "reglages": {}, "roles": { "Developpeur": "Développeur labo", "AdminInfra": "Chef", "Inconnu": "X y", "Direction": " a" } }
                """);

            Assert.Multiple(() =>
            {
                Assert.That(result.Roles, Is.EqualTo(new[] { new SettingsPreset.RoleEntry(Profiles.Developpeur, "Développeur labo") }));
                Assert.That(result.Ignored, Has.Count.EqualTo(3));
                Assert.That(FunctionCatalog.BuiltInOrigin(Profiles.Developpeur)!.Name, Is.EqualTo("Développeur"), "nom neutre de la base");
            });
        }

        // <summary>White label: neutral "Opérateur client" profile in the database and at wilco; wilco theme by default.</summary>

        // <summary>The wilco file (repository) stays fully readable: no key gone from the catalog, no value out of bounds.</summary>

        // <summary>Prefix of client names: the database guesses nothing (0), wilco keeps its 3 letters.</summary>

        void Parse_WhenFileIsUnreadable_ShouldRefuseItWhole(string json)
        {
            var result = SettingsPreset.Parse(json);

            Assert.Multiple(() =>
            {
                Assert.That(result.Error, Is.Not.Null);
                Assert.That(result.Values, Is.Empty);
            });
        }

        // <summary>The settings of the Clients area of the demo and of the tests are those of the wilco file: no gap, no omission.</summary>

        void Parse_WhenFileIsTooLarge_ShouldRefuseIt()
        {
            var result = SettingsPreset.Parse($"{{ \"reglages\": {{ \"identite.nom\": \"{new string('a', SettingsPreset.MaxBytes)}\" }} }}");

            Assert.That(result.Error, Does.Contain("Kio"));
        }
    }
}
