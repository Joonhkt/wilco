using Entities.Constants;
using Entities.Models;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ClientOperationValidatorTests
{
    /// <summary>"{{", "{%" and "{#" would be read by Ansible as a template ("{{ 7*7 }}" → 49).</summary>
    [TestCase("{{ lookup('env','HOME') }}")]
    [TestCase("{% for x in y %}")]
    [TestCase("a {# b")]
    public void Validators_WhenATextCarriesAJinjaMarker_ShouldRefuseIt(string text)
    {
        var parameter = new ClientOperationParameter { Name = "message", Label = "Message", Type = ClientParameterType.Text };

        Assert.Multiple(() =>
        {
            Assert.That(ClientOperationValidator.Values([parameter], new Dictionary<string, string?> { ["message"] = text }), Is.Not.Null, "valeur");
            Assert.That(ClientOperationValidator.Reason("Fin de contrat " + text), Is.Not.Null, "motif");
            Assert.That(ClientValidator.Name("ACME " + text), Is.Not.Null, "raison sociale");
            Assert.That(() => global::Entities.Services.ClientOperationRules.Variables([parameter], "acme", "ACME " + text, new Dictionary<string, string?>()),
                Throws.ArgumentException, "dernière barrière");
            Assert.That(global::Entities.Services.ClientEnvironmentSync.Merge("""{"client_name":"ACME"}""", "ACME " + text, null).Json, Does.Not.Contain(text), "synchro");
        });
    }

    private static ClientOperationUpsertRequest Valid() => new()
    {
        ProjectId = 1, TemplateId = 3, TemplateName = "Vider le cache", Label = "Vider le cache", Category = ClientOperationCategory.Maintenance,
        Capability = Capabilities.ClientsOperate, Confirmation = ClientOperationConfirmation.Retype,
        Parameters = [new ClientOperationParameter { Name = "delai", Label = "Délai", Type = ClientParameterType.Integer, Required = true }]
    };

    private static readonly ClientOperationParameter[] _Parameters =
    [
        new() { Name = "query_id", Label = "Identifiant", Type = ClientParameterType.Integer, Required = true },
        new() { Name = "mode", Label = "Mode", Type = ClientParameterType.Choice, Choices = [new ClientParameterChoice { Label = "Requête", Value = "query" }] },
        new() { Name = "client_code", Label = "Code", Required = true }, new() { Name = "note", Label = "Note" }
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Upsert_WhenCapabilityOrConfirmationDoesNotFitTheCategory_ShouldRefuse", Upsert_WhenCapabilityOrConfirmationDoesNotFitTheCategory_ShouldRefuse),
            ("Parameters_WhenDeclarationsAreWrong_ShouldSayWhich", Parameters_WhenDeclarationsAreWrong_ShouldSayWhich),
            ("Values_WhenLaunched_ShouldCheckAskedParametersOnly", Values_WhenLaunched_ShouldCheckAskedParametersOnly),
            ("Deploy_WhenCodeIsReservedOrNameMissing_ShouldRefuse", Deploy_WhenCodeIsReservedOrNameMissing_ShouldRefuse),
            ("""Upsert_WhenLabelIsTooShortOrPadded_ShouldRefuse ("x")""", () => Upsert_WhenLabelIsTooShortOrPadded_ShouldRefuse("x")),
            ("""Upsert_WhenLabelIsTooShortOrPadded_ShouldRefuse (" Tuer")""", () => Upsert_WhenLabelIsTooShortOrPadded_ShouldRefuse(" Tuer")),
            ("Reason_WhenDestroying_ShouldBeFiveToFiveHundredCharacters (null, false)", () => Reason_WhenDestroying_ShouldBeFiveToFiveHundredCharacters(null, false)),
            ("""Reason_WhenDestroying_ShouldBeFiveToFiveHundredCharacters ("abc", false)""", () => Reason_WhenDestroying_ShouldBeFiveToFiveHundredCharacters("abc", false)),
            ("""Reason_WhenDestroying_ShouldBeFiveToFiveHundredCharacters ("Fin de contrat", true)""", () => Reason_WhenDestroying_ShouldBeFiveToFiveHundredCharacters("Fin de contrat", true)),
            ("Upsert_WhenOperationIsValid_ShouldAcceptIt", Upsert_WhenOperationIsValid_ShouldAcceptIt));

        void Upsert_WhenCapabilityOrConfirmationDoesNotFitTheCategory_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientOperationValidator.Upsert(Valid() with { Capability = Capabilities.ClientsDestroy }), Does.Contain("ne peut pas être exigée"));
                Assert.That(ClientOperationValidator.Upsert(Valid() with
                {
                    Category = ClientOperationCategory.Destroy, Capability = Capabilities.ClientsDestroy,
                    Confirmation = ClientOperationConfirmation.Retype
                }), Does.Contain("armement"), "une destruction exige ressaisie et armement");
                Assert.That(ClientOperationValidator.Upsert(Valid() with
                {
                    Category = ClientOperationCategory.Deploy, Capability = Capabilities.ClientsDeploy,
                    Confirmation = ClientOperationConfirmation.RetypeArmed
                }), Does.Contain("sans armement"));
                Assert.That(ClientOperationValidator.Upsert(Valid() with { TemplateId = 0 }), Does.Contain("template"));
            });
        }

        void Parameters_WhenDeclarationsAreWrong_ShouldSayWhich()
        {
            ClientOperationParameter P(string name, ClientParameterType type = ClientParameterType.Text, string? value = null, params string[] choices) => new()
            {
                Name = name, Label = name, Type = type, DefaultValue = value, Choices = [.. choices.Select(c => new ClientParameterChoice { Label = c, Value = c })]
            };

            Assert.Multiple(() =>
            {
                Assert.That(ClientOperationValidator.Parameters([P("1abc")]), Does.Contain("Nom de variable invalide"));
                Assert.That(ClientOperationValidator.Parameters([P("a"), P("A")]), Does.Contain("deux fois"));
                Assert.That(ClientOperationValidator.Parameters([P("liste", ClientParameterType.Choice)]), Does.Contain("liste"));
                Assert.That(ClientOperationValidator.Parameters([P("texte", ClientParameterType.Text, null, "a")]), Does.Contain("un autre type n'en a pas"));
                Assert.That(ClientOperationValidator.Parameters([P("jeton", ClientParameterType.Secret, "x")]), Does.Contain("secret"));
                Assert.That(ClientOperationValidator.Parameters([P("n", ClientParameterType.Integer, "dix")]), Does.Contain("nombre entier"));
                Assert.That(ClientOperationValidator.Parameters([P("c", ClientParameterType.Choice, "z", "a", "b")]), Does.Contain("valeur de la liste"));
                Assert.That(ClientOperationValidator.Parameters([.. Enumerable.Range(0, 21).Select(i => P($"p{i}"))]), Does.Contain("20 paramètres au plus"));
            });
        }

        void Values_WhenLaunched_ShouldCheckAskedParametersOnly()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientOperationValidator.Values(_Parameters, new Dictionary<string, string?> { ["query_id"] = "4012" }), Is.Null,
                    "client_code est fourni par l'application, la note est facultative");
                Assert.That(ClientOperationValidator.Values(_Parameters, new Dictionary<string, string?>()), Does.Contain("« Identifiant » est obligatoire"));
                Assert.That(ClientOperationValidator.Values(_Parameters, new Dictionary<string, string?> { ["query_id"] = "12; DROP" }), Does.Contain("nombre entier"));
                Assert.That(ClientOperationValidator.Values(_Parameters, new Dictionary<string, string?> { ["query_id"] = "1", ["mode"] = "all" }),
                    Does.Contain("valeur de la liste"));
                Assert.That(ClientOperationValidator.Values(_Parameters, new Dictionary<string, string?> { ["query_id"] = "1", ["note"] = "a\nb" }),
                    Does.Contain("une seule ligne"));
                Assert.That(ClientOperationValidator.Values(_Parameters, new Dictionary<string, string?> { ["query_id"] = "1", ["note"] = new string('x', 501) }),
                    Does.Contain("500 caractères"));
            });
        }

        void Deploy_WhenCodeIsReservedOrNameMissing_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientOperationValidator.Deploy(new ClientDeployRequest { Code = "catalogue", Name = "Catalogue" }, []), Does.Contain("réservé"));
                Assert.That(ClientOperationValidator.Deploy(new ClientDeployRequest { Code = "gamma", Name = "" }, []), Is.Not.Null);
                Assert.That(ClientOperationValidator.Deploy(new ClientDeployRequest { Code = "gamma", Name = "Gamma Conseil" }, []), Is.Null);
            });
        }

        void Upsert_WhenLabelIsTooShortOrPadded_ShouldRefuse(string label) =>
            Assert.That(ClientOperationValidator.Upsert(Valid() with { Label = label }), Does.Contain("libellé"));

        void Reason_WhenDestroying_ShouldBeFiveToFiveHundredCharacters(string? reason, bool valid) =>
            Assert.That(ClientOperationValidator.Reason(reason) is null, Is.EqualTo(valid));

        void Upsert_WhenOperationIsValid_ShouldAcceptIt() => Assert.That(ClientOperationValidator.Upsert(Valid()), Is.Null);
    }
}
