using Entities.Models;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class LaboValidatorTests
{
    private static readonly LaboSettingsDto _Valid = new() { DatacenterId = "dc", Pool = "labo" };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Vlan_WhenRange_ShouldRequireAValidOneWhenTheOptionIsOn", Vlan_WhenRange_ShouldRequireAValidOneWhenTheOptionIsOn),
            ("Guacamole_WhenTheOptionIsOn_ShouldRequireAGroupOtherThanTheRoot", Guacamole_WhenTheOptionIsOn_ShouldRequireAGroupOtherThanTheRoot),
            ("AppVersion_WhenGiven_ShouldNeedAReadableMajor", AppVersion_WhenGiven_ShouldNeedAReadableMajor),
            ("TemplateAccess_WhenIncomplete_ShouldRefuse", TemplateAccess_WhenIncomplete_ShouldRefuse),
            ("TemplateAccess_WhenPrincipalMatchesItsType_ShouldBeValid", TemplateAccess_WhenPrincipalMatchesItsType_ShouldBeValid),
            ("ExtensionResponse_ShouldBeRequiredForARefusalOnly", ExtensionResponse_ShouldBeRequiredForARefusalOnly),
            ("""Model_WhenReservedToARole_ShouldAcceptBuiltInAndCustomRoles ("Developpeur", true)""", () => Model_WhenReservedToARole_ShouldAcceptBuiltInAndCustomRoles("Developpeur", true)),
            ("""Model_WhenReservedToARole_ShouldAcceptBuiltInAndCustomRoles ("role-testeurs-labo-3f2a", true)""", () => Model_WhenReservedToARole_ShouldAcceptBuiltInAndCustomRoles("role-testeurs-labo-3f2a", true)),
            ("""Model_WhenReservedToARole_ShouldAcceptBuiltInAndCustomRoles ("", false)""", () => Model_WhenReservedToARole_ShouldAcceptBuiltInAndCustomRoles("", false)),
            ("""Model_WhenReservedToARole_ShouldAcceptBuiltInAndCustomRoles (" ", false)""", () => Model_WhenReservedToARole_ShouldAcceptBuiltInAndCustomRoles(" ", false)),
            ("Settings_WhenCapacityOutOfRange_ShouldRefuse (9, 90, 0)", () => Settings_WhenCapacityOutOfRange_ShouldRefuse(9, 90, 0)),
            ("Settings_WhenCapacityOutOfRange_ShouldRefuse (101, 90, 0)", () => Settings_WhenCapacityOutOfRange_ShouldRefuse(101, 90, 0)),
            ("Settings_WhenCapacityOutOfRange_ShouldRefuse (85, 5, 0)", () => Settings_WhenCapacityOutOfRange_ShouldRefuse(85, 5, 0)),
            ("Settings_WhenCapacityOutOfRange_ShouldRefuse (85, 90, -1)", () => Settings_WhenCapacityOutOfRange_ShouldRefuse(85, 90, -1)),
            ("Settings_WhenLifetimeOutOfRange_ShouldRefuse (0, 30, 2)", () => Settings_WhenLifetimeOutOfRange_ShouldRefuse(0, 30, 2)),
            ("Settings_WhenLifetimeOutOfRange_ShouldRefuse (30, 0, 2)", () => Settings_WhenLifetimeOutOfRange_ShouldRefuse(30, 0, 2)),
            ("Settings_WhenLifetimeOutOfRange_ShouldRefuse (30, 30, -1)", () => Settings_WhenLifetimeOutOfRange_ShouldRefuse(30, 30, -1)),
            ("Settings_WhenLifetimeOutOfRange_ShouldRefuse (30, 30, 13)", () => Settings_WhenLifetimeOutOfRange_ShouldRefuse(30, 30, 13)),
            ("Settings_WhenLifetimeOutOfRange_ShouldRefuse (366, 30, 2)", () => Settings_WhenLifetimeOutOfRange_ShouldRefuse(366, 30, 2)),
            ("Settings_WhenNoExtensionAllowed_ShouldAcceptZero", Settings_WhenNoExtensionAllowed_ShouldAcceptZero),
            ("Guacamole_WhenTheGroupIsTooLong_ShouldRefuse", Guacamole_WhenTheGroupIsTooLong_ShouldRefuse),
            ("ExtensionReason_ShouldBeRequired (null, false)", () => ExtensionReason_ShouldBeRequired(null, false)),
            ("""ExtensionReason_ShouldBeRequired ("   ", false)""", () => ExtensionReason_ShouldBeRequired("   ", false)),
            ("""ExtensionReason_ShouldBeRequired ("test", false)""", () => ExtensionReason_ShouldBeRequired("test", false)),
            ("""ExtensionReason_ShouldBeRequired ("Recette client jusqu'au 15", true)""", () => ExtensionReason_ShouldBeRequired("Recette client jusqu'au 15", true)),
            ("Model_WhenTheNameIsOnlySpaces_ShouldRefuseIt", Model_WhenTheNameIsOnlySpaces_ShouldRefuseIt),
            ("Settings_WhenDefaults_ShouldBeValid", Settings_WhenDefaults_ShouldBeValid));

        void Vlan_WhenRange_ShouldRequireAValidOneWhenTheOptionIsOn()
        {
            (bool perEnvironment, int? start, int? end, bool valid)[] table =
            [
                (true, null, null, false),
                (true, 100, 199, true),
                (true, 100, 100, true),
                (true, 200, 100, false),
                (true, 1, 10, false),
                (true, 100, 4095, false),
                (false, null, null, true),
                (false, 100, null, false),
            ];
            var fautes = new List<string>();
            foreach (var (perEnvironment, start, end, valid) in table)
                try { Vlan_WhenRange_ShouldRequireAValidOneWhenTheOptionIsOnCas(perEnvironment, start, end, valid); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({perEnvironment}, {start}, {end}, {valid}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Guacamole_WhenTheOptionIsOn_ShouldRequireAGroupOtherThanTheRoot()
        {
            (bool enabled, string? group, bool valid)[] table =
            [
                (true, "9", true),
                (true, null, false),
                (true, " ", false),
                (true, "ROOT", false),
                (true, " 9", false),
                (false, null, true),
                (false, "9", true),
                (false, "ROOT", false),
            ];
            var fautes = new List<string>();
            foreach (var (enabled, group, valid) in table)
                try { Guacamole_WhenTheOptionIsOn_ShouldRequireAGroupOtherThanTheRootCas(enabled, group, valid); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({enabled}, {group}, {valid}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void AppVersion_WhenGiven_ShouldNeedAReadableMajor()
        {
            (string? version, bool valid)[] table =
            [
                (null, true),
                ("", true),
                ("2.3.0", true),
                ("v9.0", true),
                ("abc", false),
                ("8 0", false),
            ];
            var fautes = new List<string>();
            foreach (var (version, valid) in table)
                try { AppVersion_WhenGiven_ShouldNeedAReadableMajorCas(version, valid); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({version}, {valid}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void TemplateAccess_WhenIncomplete_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LaboValidator.TemplateAccess(new LaboTemplateAccessRequest { TemplateVmId = 0, PrincipalType = LaboPrincipalType.Everyone }), Is.EqualTo("Choisissez un template du datacenter du labo."));
                Assert.That(LaboValidator.TemplateAccess(new LaboTemplateAccessRequest { TemplateVmId = 9001, PrincipalType = LaboPrincipalType.Group }), Is.EqualTo("Choisissez une personne, un groupe, ou « Tout le monde »."));
                Assert.That(LaboValidator.TemplateAccess(new LaboTemplateAccessRequest
                {
                    TemplateVmId = 9001, PrincipalType = LaboPrincipalType.Everyone, PrincipalId = "abc"
                }), Is.EqualTo("Choisissez une personne, un groupe, ou « Tout le monde »."));
                Assert.That(LaboValidator.TemplateAccess(new LaboTemplateAccessRequest
                {
                    TemplateVmId = 9001, PrincipalType = (LaboPrincipalType)42, PrincipalId = "abc"
                }), Is.EqualTo("Choisissez une personne, un groupe, ou « Tout le monde »."));
            });
        }

        void TemplateAccess_WhenPrincipalMatchesItsType_ShouldBeValid()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LaboValidator.TemplateAccess(new LaboTemplateAccessRequest { TemplateVmId = 9001, PrincipalType = LaboPrincipalType.Everyone }), Is.Null);
                Assert.That(LaboValidator.TemplateAccess(new LaboTemplateAccessRequest
                {
                    TemplateVmId = 9001, PrincipalType = LaboPrincipalType.Group, PrincipalId = "abc"
                }), Is.Null);
                Assert.That(LaboValidator.TemplateAccess(new LaboTemplateAccessRequest
                {
                    TemplateVmId = 9001, PrincipalType = LaboPrincipalType.User, PrincipalId = "user:julie"
                }), Is.Null);
            });
        }

        void ExtensionResponse_ShouldBeRequiredForARefusalOnly()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LaboValidator.ExtensionResponse("", refusal: false), Is.Null);
                Assert.That(LaboValidator.ExtensionResponse("", refusal: true), Is.Not.Null);
                Assert.That(LaboValidator.ExtensionResponse("Plus de RAM disponible ce mois-ci", refusal: true), Is.Null);
                Assert.That(LaboValidator.ExtensionResponse(new string('x', 1001), refusal: false), Is.Not.Null);
            });
        }

        void Model_WhenReservedToARole_ShouldAcceptBuiltInAndCustomRoles(string profile, bool valid)
        {
            // Custom role included: the API then checks that it exists, as for a quota.
            var request = new LaboModelRequest { Name = "Combo", Vms = [new LaboModelVm { TemplateVmId = 9002, Role = "Serveur" }], Profiles = [profile] };

            Assert.That(LaboValidator.Model(request) is null, Is.EqualTo(valid));
        }

        void Settings_WhenCapacityOutOfRange_ShouldRefuse(int cluster, int node, int laboGb) =>
            Assert.That(LaboValidator.Settings(_Valid with { ClusterRamMaxPercent = cluster, NodeRamMaxPercent = node, LaboRamMaxGb = laboGb }), Does.StartWith("Garde-fous : RAM du cluster et d'un nœud de 10 à 100 %, RAM d"));

        void Settings_WhenLifetimeOutOfRange_ShouldRefuse(int lifetime, int extension, int max) =>
            Assert.That(LaboValidator.Settings(_Valid with { LifetimeDays = lifetime, ExtensionDays = extension, MaxExtensions = max }), Does.StartWith("Durée de vie et durée d'une prolongation : 1 à 365 jours ; pr"));

        void Settings_WhenNoExtensionAllowed_ShouldAcceptZero() =>
            Assert.That(LaboValidator.Settings(_Valid with { MaxExtensions = 0 }), Is.Null);

        void Guacamole_WhenTheGroupIsTooLong_ShouldRefuse() =>
            Assert.That(LaboValidator.Guacamole(_Valid with { GuacamoleEnabled = true, GuacamoleGroup = new string('1', 65) }), Does.StartWith("RDP dans le navigateur : choisissez le groupe de connexions G"));

        void ExtensionReason_ShouldBeRequired(string? reason, bool valid) =>
            Assert.That(LaboValidator.ExtensionReason(reason) is null, Is.EqualTo(valid));

        void Model_WhenTheNameIsOnlySpaces_ShouldRefuseIt() =>
            Assert.That(LaboValidator.Model(new LaboModelRequest { Name = "  ", Vms = [new LaboModelVm { TemplateVmId = 9002, Role = "Serveur" }] }), Is.EqualTo("Nom du modèle : 2 à 80 caractères."));

        void Settings_WhenDefaults_ShouldBeValid() => Assert.That(LaboValidator.Settings(_Valid), Is.Null);
    }

    private static void AppVersion_WhenGiven_ShouldNeedAReadableMajorCas(string? version, bool valid) =>
        Assert.That(LaboValidator.AppVersion(version) is null, Is.EqualTo(valid));

    private static void Vlan_WhenRange_ShouldRequireAValidOneWhenTheOptionIsOnCas(bool perEnvironment, int? start, int? end, bool valid) =>
        Assert.That(LaboValidator.Settings(_Valid with { VlanPerEnvironment = perEnvironment, VlanRangeStart = start, VlanRangeEnd = end }) is null,
            Is.EqualTo(valid));

    private static void Guacamole_WhenTheOptionIsOn_ShouldRequireAGroupOtherThanTheRootCas(bool enabled, string? group, bool valid) =>
        Assert.That(LaboValidator.Settings(_Valid with { GuacamoleEnabled = enabled, GuacamoleGroup = group }) is null, Is.EqualTo(valid));
}
