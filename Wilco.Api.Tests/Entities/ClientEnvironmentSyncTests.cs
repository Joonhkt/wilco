using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ClientEnvironmentSyncTests
{
    private const string Acme = """{"client_code":"acme","client_name":"ACME Industrie","app_version":"1.3.0","pool":"acme","vlan":200,"vms":[{"vmid":5000}]}""";

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Merge_WhenNameAndVersionChange_ShouldReplaceThemInPlaceAndKeepEveryOtherVariable", Merge_WhenNameAndVersionChange_ShouldReplaceThemInPlaceAndKeepEveryOtherVariable),
            ("NewEnvironmentVariables_ShouldDescribeTheClientLikeTheDeployAssistant", NewEnvironmentVariables_ShouldDescribeTheClientLikeTheDeployAssistant),
            ("RoleOf_ShouldReadTheWordAfterTheCodeOrTheTag", RoleOf_ShouldReadTheWordAfterTheCodeOrTheTag),
            ("Concerns_ShouldBeTrueOnlyWhenTheNameOrANewVersionChanges", Concerns_ShouldBeTrueOnlyWhenTheNameOrANewVersionChanges),
            ("Vlan_ShouldBeTheMostCommonTagThenTheSmallest", Vlan_ShouldBeTheMostCommonTagThenTheSmallest),
            ("TargetVersion_ShouldReadTheVersionParameterOfTheLaunch", TargetVersion_ShouldReadTheVersionParameterOfTheLaunch),
            ("TargetVersion_WhenAbsentInvalidOrNotSet_ShouldBeNull", TargetVersion_WhenAbsentInvalidOrNotSet_ShouldBeNull),
            ("Merge_WhenVariablesAreAbsent_ShouldAddThemAtTheEnd", Merge_WhenVariablesAreAbsent_ShouldAddThemAtTheEnd),
            ("Merge_WhenNothingChangesOrVersionIsEmpty_ShouldHaveNothingToWrite", Merge_WhenNothingChangesOrVersionIsEmpty_ShouldHaveNothingToWrite),
            ("Merge_WhenVariablesAreNotAnObject_ShouldThrow", Merge_WhenVariablesAreNotAnObject_ShouldThrow),
            ("NewEnvironmentVariables_WithoutVersionOrVlan_ShouldLeaveThemOut", NewEnvironmentVariables_WithoutVersionOrVlan_ShouldLeaveThemOut));

        // ------------------------------------------------------------------------------------------- Fusion
        void Merge_WhenNameAndVersionChange_ShouldReplaceThemInPlaceAndKeepEveryOtherVariable()
        {
            var merge = ClientEnvironmentSync.Merge(Acme, "ACME Industrie SA", "1.4.1");
            var json = JsonNode.Parse(merge.Json)!.AsObject();

            Assert.Multiple(() =>
            {
                Assert.That(json.Select(p => p.Key), Is.EqualTo(new[] { "client_code", "client_name", "app_version", "pool", "vlan", "vms" }), "ordre gardé");
                Assert.That(json["client_name"]!.GetValue<string>(), Is.EqualTo("ACME Industrie SA"));
                Assert.That(json["app_version"]!.GetValue<string>(), Is.EqualTo("1.4.1"));
                Assert.That(json["vlan"]!.GetValue<int>(), Is.EqualTo(200));
                Assert.That(json["vms"]!.ToJsonString(), Is.EqualTo("""[{"vmid":5000}]"""));
                Assert.That(merge.Changes, Is.EqualTo(new[]
                {
                    "client_name : « ACME Industrie » → « ACME Industrie SA »", "app_version : « 1.3.0 » → « 1.4.1 »"
                }));
            });
        }

        // ------------------------------------------------------------------------------------------- Nouvel environnement
        void NewEnvironmentVariables_ShouldDescribeTheClientLikeTheDeployAssistant()
        {
            var client = new ClientDto { Code = "kilo", Name = "Kilo Distribution", DatacenterId = "metz", Pool = "kilo", AppVersion = "1.2.0" };
            var json = JsonNode.Parse(ClientEnvironmentSync.NewEnvironmentVariables(client,
            [
                new ClientEnvironmentVm(5071, "kilo-db-01", ["client", "mariadb"], 207), new ClientEnvironmentVm(5070, "srv-kilo", ["app"], 207)
            ], "Metz"))!.AsObject();

            Assert.Multiple(() =>
            {
                Assert.That(json.Select(p => p.Key), Is.EqualTo(new[] { "client_code", "client_name", "pool", "app_version", "vlan", "vms", "datacenter" }));
                Assert.That(json["vlan"]!.GetValue<int>(), Is.EqualTo(207));
                Assert.That(json["vms"]!.ToJsonString(), Is.EqualTo("""[{"vmid":5070,"name":"srv-kilo","role":"app"},{"vmid":5071,"name":"kilo-db-01","role":"db"}]"""));
                Assert.That(json["datacenter"]!.GetValue<string>(), Is.EqualTo("Metz"));
            });
        }

        void RoleOf_ShouldReadTheWordAfterTheCodeOrTheTag()
        {
            var fautes = new List<string>();
            foreach (var (name, code, tags, expected) in RoleOf_ShouldReadTheWordAfterTheCodeOrTheTagCases)
            {
                try { Check(name, code, tags, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({name}, {code}, {tags}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string name, string code, string[] tags, string? expected)
            {
                Assert.That(ClientEnvironmentSync.RoleOf(name, code, tags), Is.EqualTo(expected));
            }
        }

        void Concerns_ShouldBeTrueOnlyWhenTheNameOrANewVersionChanges()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientEnvironmentSync.Concerns("ACME", "1", "ACME SA", "1"), Is.True);
                Assert.That(ClientEnvironmentSync.Concerns("ACME", "1", "ACME", "2"), Is.True);
                Assert.That(ClientEnvironmentSync.Concerns("ACME", "1", "ACME", "1"), Is.False);
                Assert.That(ClientEnvironmentSync.Concerns("ACME", "1", "ACME", null), Is.False, "version effacée : rien à écrire");
            });
        }

        void Vlan_ShouldBeTheMostCommonTagThenTheSmallest()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientEnvironmentSync.Vlan([205, 205, 20]), Is.EqualTo(205));
                Assert.That(ClientEnvironmentSync.Vlan([30, 20]), Is.EqualTo(20));
                Assert.That(ClientEnvironmentSync.Vlan([null, 40]), Is.EqualTo(40));
                Assert.That(ClientEnvironmentSync.Vlan([null, null]), Is.Null);
            });
        }

        void TargetVersion_ShouldReadTheVersionParameterOfTheLaunch()
        {
            IReadOnlyList<ClientRunValue> values = [new("version_cible", "Version cible", "1.5.0"), new("redemarrer", "Redémarrer", "Non")];

            Assert.Multiple(() =>
            {
                Assert.That(ClientEnvironmentSync.TargetVersion(values, _Update, "version_cible"), Is.EqualTo("1.5.0"));
                Assert.That(ClientEnvironmentSync.TargetVersion(values, _Update, "VERSION_CIBLE"), Is.EqualTo("1.5.0"), "sans tenir compte de la casse");
                Assert.That(ClientEnvironmentSync.TargetVersion(values, null, "version_cible"), Is.EqualTo("1.5.0"), "opération retirée du catalogue");
            });
        }

        void TargetVersion_WhenAbsentInvalidOrNotSet_ShouldBeNull()
        {
            IReadOnlyList<ClientRunValue> values = [new("version_cible", "Version cible", "la dernière")];

            Assert.Multiple(() =>
            {
                Assert.That(ClientEnvironmentSync.TargetVersion(values, _Update, "version_cible"), Is.Null, "pas une version de fiche (espace)");
                Assert.That(ClientEnvironmentSync.TargetVersion([], _Update, "version_cible"), Is.Null);
                Assert.That(ClientEnvironmentSync.TargetVersion([new("version_cible", "V", "1.5.0")], _Update, " "), Is.Null, "paramètre vide : jamais reprise");
            });
        }

        void Merge_WhenVariablesAreAbsent_ShouldAddThemAtTheEnd()
        {
            var merge = ClientEnvironmentSync.Merge("""{"client_code":"eole","pool":"eole"}""", "Éole Énergie", "1.1.2");

            Assert.Multiple(() =>
            {
                Assert.That(merge.Json, Is.EqualTo("""{"client_code":"eole","pool":"eole","client_name":"Éole Énergie","app_version":"1.1.2"}"""),
                    "accents tels quels");
                Assert.That(merge.Changes, Has.Count.EqualTo(2));
            });
        }

        void Merge_WhenNothingChangesOrVersionIsEmpty_ShouldHaveNothingToWrite()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientEnvironmentSync.Merge(Acme, "ACME Industrie", "1.3.0").HasChanges, Is.False);
                Assert.That(ClientEnvironmentSync.Merge(Acme, "ACME Industrie", null).HasChanges, Is.False, "une version effacée n'efface pas celle de l'environnement");
                Assert.That(ClientEnvironmentSync.Merge(null, "Gamma", null).Json, Is.EqualTo("""{"client_name":"Gamma"}"""));
            });
        }

        void Merge_WhenVariablesAreNotAnObject_ShouldThrow()
        {
            Assert.Multiple(() =>
            {
                Assert.Throws<InvalidOperationException>(() => ClientEnvironmentSync.Merge("[1,2]", "A", null));
                Assert.That(() => ClientEnvironmentSync.Merge("{pas du json", "A", null), Throws.InstanceOf<JsonException>());
            });
        }

        void NewEnvironmentVariables_WithoutVersionOrVlan_ShouldLeaveThemOut()
        {
            var client = new ClientDto { Code = "kilo", Name = "Kilo", DatacenterId = "metz", Pool = "kilo" };

            Assert.That(ClientEnvironmentSync.NewEnvironmentVariables(client, [], null),
                Is.EqualTo("""{"client_code":"kilo","client_name":"Kilo","pool":"kilo","vms":[]}"""));
        }
    }

    private static readonly (string name, string code, string[] tags, string? expected)[] RoleOf_ShouldReadTheWordAfterTheCodeOrTheTagCases =
    [
        ("acme-app-01", "acme", [], "app"),
        ("ACME-db-02", "acme", [], "db"),
        ("acme-01", "acme", new[] { "mariadb" }, "db"),
        ("srv-acme", "acme", new[] { "client", "web" }, "web"),
        ("srv-acme", "acme", new[] { "postgresql" }, "db"),
        ("srv-acme", "acme", [], null),
    ];

    // ------------------------------------------------------------------------------------------- Version cible

    private static readonly ClientOperationParameter[] _Update =
    [
        new() { Name = "version_cible", Label = "Version cible", Required = true },
        new()
        {
            Name = "redemarrer", Label = "Redémarrer", Type = ClientParameterType.Choice,
            Choices = [new ClientParameterChoice { Label = "Oui", Value = "oui" }, new ClientParameterChoice { Label = "Non", Value = "non" }]
        }
    ];
}
