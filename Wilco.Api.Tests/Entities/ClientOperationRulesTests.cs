using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ClientOperationRulesTests
{
    [Test]
    public void SplitSecrets_WhenAParameterIsSecret_ShouldTakeItOutOfTheExtraVariables()
    {
        ClientOperationParameter[] parameters = [Parameter("login"), Parameter("Mot_De_Passe", ClientParameterType.Secret)];
        var variables = ClientOperationRules.Variables(parameters, "acme", "Acme", new Dictionary<string, string?> { ["login"] = "jdoe", ["mot_de_passe"] = "chut" });

        var (extra, secrets) = ClientOperationRules.SplitSecrets(parameters, variables);
        var (plain, none) = ClientOperationRules.SplitSecrets([Parameter("login")], variables);

        Assert.Multiple(() =>
        {
            Assert.That(extra, Does.Not.Contain("chut"));
            Assert.That(extra, Does.Contain("\"login\":\"jdoe\""));
            Assert.That(secrets, Is.EqualTo("{\"Mot_De_Passe\":\"chut\"}"));
            Assert.That((plain, none), Is.EqualTo((variables, (string?)null)), "sans paramètre secret : rien ne change");
        });
    }

    [Test]
    public void MaskSecrets_WhenAnOldTaskCarriesASecret_ShouldMaskItsValue()
    {
        var names = ClientOperationRules.SecretNames([Parameter("mot_de_passe", ClientParameterType.Secret), Parameter("login")]);

        Assert.Multiple(() =>
        {
            Assert.That(ClientOperationRules.MaskSecrets("{\"login\":\"jdoe\",\"MOT_DE_PASSE\":\"chut\"}", names), Does.Not.Contain("chut").And.Contain("jdoe"));
            Assert.That(ClientOperationRules.MaskSecrets("{\"login\":\"jdoe\"}", names), Is.EqualTo("{\"login\":\"jdoe\"}"));
            Assert.That(ClientOperationRules.MaskSecrets("pas du json", names), Is.EqualTo("pas du json"));
            Assert.That(ClientOperationRules.MaskSecrets(null, names), Is.Null);
        });
    }

    private static SemaphoreTemplateDto Template(int id, string name, string playbook, params SemaphoreSurveyVar[] survey) =>
        new() { Id = id, ProjectId = 1, Name = name, Playbook = playbook, Description = $"Description de {name}", SurveyVars = survey };

    private static ClientOperationParameter Parameter(string name, ClientParameterType type = ClientParameterType.Text, bool required = false,
        string? defaultValue = null, params (string Label, string Value)[] choices) =>
        new()
        {
            Name = name, Label = name, Type = type, Required = required, DefaultValue = defaultValue,
            Choices = [.. choices.Select(c => new ClientParameterChoice { Label = c.Label, Value = c.Value })]
        };

    private static ClientOperationDto Operation(int id, ClientOperationCategory category, string capability = Capabilities.ClientsOperate,
        bool active = true, int sort = 100, string? label = null) =>
        new() { Id = id, ProjectId = 1, TemplateId = id, Label = label ?? $"Opération {id}", Category = category, Capability = capability, Active = active, SortOrder = sort };

    // ------------------------------------------------------------------------------------------- Propositions

    private static readonly (string name, string playbook, ClientOperationCategory category)[] Classify_WhenTemplateIsNamed_ShouldGuessCategoryCases =
    [
        ("Redémarrer l'application", "restart-app.yml", ClientOperationCategory.Maintenance),
        ("Mettre à jour l'application", "update-app.yml", ClientOperationCategory.Update),
        ("Mise à jour du serveur web", "web.yml", ClientOperationCategory.Update),
        ("Déployer un client", "deploy-client.yml", ClientOperationCategory.Deploy),
        ("Détruire un environnement", "destroy-env.yml", ClientOperationCategory.Destroy),
        ("Purger les journaux", "purge-logs.yml", ClientOperationCategory.Maintenance),
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Variables_WhenOperationDeclaresProvidedVariables_ShouldFillThemAndPassOnlyDeclaredParameters", Variables_WhenOperationDeclaresProvidedVariables_ShouldFillThemAndPassOnlyDeclaredParameters),
            ("ForFiche_WhenCatalogMixesCategoriesAndFunctions_ShouldKeepActiveAllowedOnesInOrder", ForFiche_WhenCatalogMixesCategoriesAndFunctions_ShouldKeepActiveAllowedOnesInOrder),
            ("Propose_WhenTemplateHasASurvey_ShouldTakeItsParametersAndSafeDefaults", Propose_WhenTemplateHasASurvey_ShouldTakeItsParametersAndSafeDefaults),
            ("Display_WhenValuesAreGiven_ShouldMaskSecretsAndShowChoiceLabels", Display_WhenValuesAreGiven_ShouldMaskSecretsAndShowChoiceLabels),
            ("Classify_WhenTemplateIsNamed_ShouldGuessCategory", Classify_WhenTemplateIsNamed_ShouldGuessCategory),
            ("Proposals_WhenTemplateIsAlreadyInTheCatalog_ShouldMarkItKnown", Proposals_WhenTemplateIsAlreadyInTheCatalog_ShouldMarkItKnown),
            ("StopRequiresArming_ShouldBeTrueForADestructionOrADeploymentOnly", StopRequiresArming_ShouldBeTrueForADestructionOrADeploymentOnly),
            ("ParseChoices_WhenTypedInTheCatalog_ShouldReadValuesAndLabelsBothWays", ParseChoices_WhenTypedInTheCatalog_ShouldReadValuesAndLabelsBothWays),
            ("Confirmation_WhenLevelIsSet_ShouldAskRetypeAndArming (ClientOperationConfirmation.Simple, false, false)", () => Confirmation_WhenLevelIsSet_ShouldAskRetypeAndArming(ClientOperationConfirmation.Simple, false, false)),
            ("Confirmation_WhenLevelIsSet_ShouldAskRetypeAndArming (ClientOperationConfirmation.Retype, true, false)", () => Confirmation_WhenLevelIsSet_ShouldAskRetypeAndArming(ClientOperationConfirmation.Retype, true, false)),
            ("Confirmation_WhenLevelIsSet_ShouldAskRetypeAndArming (ClientOperationConfirmation.RetypeArmed, true, true)", () => Confirmation_WhenLevelIsSet_ShouldAskRetypeAndArming(ClientOperationConfirmation.RetypeArmed, true, true)),
            ("Variables_WhenProvidedVariablesAreNotDeclared_ShouldOnlyPassCodeAndName", Variables_WhenProvidedVariablesAreNotDeclared_ShouldOnlyPassCodeAndName),
            ("Defaults_WhenParametersHaveDefaults_ShouldPrefillAskedOnes", Defaults_WhenParametersHaveDefaults_ShouldPrefillAskedOnes));

        // ------------------------------------------------------------------------------------------- Variables
        void Variables_WhenOperationDeclaresProvidedVariables_ShouldFillThemAndPassOnlyDeclaredParameters()
        {
            var parameters = new[]
            {
                Parameter("client_code", required: true), Parameter("confirmation", required: true), Parameter("motif"), Parameter("delai", ClientParameterType.Integer, true),
                Parameter("note"), Parameter("jeton", ClientParameterType.Secret)
            };
            var values = new Dictionary<string, string?>
            {
                ["DELAI"] = " 4012 ", ["note"] = "", ["jeton"] = "s3cret", ["inconnu"] = "rm -rf", ["client_code"] = "autre"
            };

            using var json = JsonDocument.Parse(ClientOperationRules.Variables(parameters, "acme", "ACME Industrie", values, "acme", "Fin de contrat"));
            var root = json.RootElement;

            Assert.Multiple(() =>
            {
                Assert.That(root.GetProperty("client_code").GetString(), Is.EqualTo("acme"), "fourni par l'application, jamais saisi");
                Assert.That(root.GetProperty("client_name").GetString(), Is.EqualTo("ACME Industrie"));
                Assert.That(root.GetProperty("confirmation").GetString(), Is.EqualTo("acme"));
                Assert.That(root.GetProperty("motif").GetString(), Is.EqualTo("Fin de contrat"));
                Assert.That(root.GetProperty("delai").GetInt64(), Is.EqualTo(4012), "entier en nombre, clé sans tenir compte de la casse");
                Assert.That(root.TryGetProperty("note", out _), Is.False, "facultatif vide : pas transmis");
                Assert.That(root.TryGetProperty("inconnu", out _), Is.False, "clé non déclarée : jamais transmise");
                Assert.That(root.GetProperty("jeton").GetString(), Is.EqualTo("s3cret"), "le secret part dans la tâche");
            });
        }

        // ------------------------------------------------------------------------------------------- Fiche
        void ForFiche_WhenCatalogMixesCategoriesAndFunctions_ShouldKeepActiveAllowedOnesInOrder()
        {
            var catalog = new[]
            {
                Operation(1, ClientOperationCategory.Maintenance, sort: 5), Operation(2, ClientOperationCategory.Update, Capabilities.ClientsUpdate),
                Operation(3, ClientOperationCategory.Maintenance, sort: 20), Operation(5, ClientOperationCategory.Deploy, Capabilities.ClientsDeploy),
                Operation(6, ClientOperationCategory.Destroy, Capabilities.ClientsDestroy), Operation(7, ClientOperationCategory.Maintenance, active: false)
            };

            var support = ClientOperationRules.ForFiche(catalog, f => f == Capabilities.ClientsOperate);
            var operatorMetz = ClientOperationRules.ForFiche(catalog, _ => true);

            Assert.Multiple(() =>
            {
                Assert.That(support.Select(o => o.Id), Is.EqualTo(new[] { 1, 3 }), "par rang ; pas la mise à jour sans la fonction");
                Assert.That(operatorMetz.Select(o => o.Id), Is.EqualTo(new[] { 2, 1, 3 }), "mise à jour d'abord ; ni le déploiement, ni la destruction, ni l'inactive");
                Assert.That(ClientOperationRules.First(catalog, ClientOperationCategory.Destroy)?.Id, Is.EqualTo(6));
            });
        }

        void Propose_WhenTemplateHasASurvey_ShouldTakeItsParametersAndSafeDefaults()
        {
            var proposal = ClientOperationRules.Propose(Template(7, "Vider le cache", "clear-cache.yml",
                new SemaphoreSurveyVar { Name = "delai", Title = "Délai", Description = "En secondes", Type = "int", Required = true },
                new SemaphoreSurveyVar { Name = "mode", Title = "Mode", Type = "enum", DefaultValue = "hors-liste", Values = [new SemaphoreSurveyValue { Name = "Complet", Value = "full" }] },
                new SemaphoreSurveyVar { Name = "jeton", Title = "Jeton", Type = "secret", DefaultValue = "ne-pas-garder" }), "Mettre à jour");

            Assert.Multiple(() =>
            {
                Assert.That(proposal is { Label: "Vider le cache", Category: ClientOperationCategory.Maintenance,
                    Capability: Capabilities.ClientsOperate, Confirmation: ClientOperationConfirmation.Retype, TemplateId: 7, ProjectId: 1, SortOrder: 100 }, Is.True);
                Assert.That(proposal.Parameters[0] is { Name: "delai", Type: ClientParameterType.Integer, Required: true, Help: "En secondes" }, Is.True);
                Assert.That(proposal.Parameters[1] is { Type: ClientParameterType.Choice, DefaultValue: null }, Is.True, "défaut hors de la liste écarté");
                Assert.That(proposal.Parameters[2] is { Type: ClientParameterType.Secret, DefaultValue: null }, Is.True, "un secret n'a jamais de défaut");
                Assert.That(ClientOperationValidator.Upsert(proposal), Is.Null, "une proposition est toujours valide");
            });
        }

        void Display_WhenValuesAreGiven_ShouldMaskSecretsAndShowChoiceLabels()
        {
            var parameters = new[]
            {
                Parameter("redemarrer", ClientParameterType.Choice, choices: [("Oui", "oui"), ("Non", "non")]), Parameter("jeton", ClientParameterType.Secret),
                Parameter("client_code"), Parameter("vide")
            };
            var display = ClientOperationRules.Display(parameters,
                new Dictionary<string, string?> { ["redemarrer"] = "non", ["jeton"] = "s3cret", ["client_code"] = "acme", ["vide"] = " " });

            Assert.Multiple(() =>
            {
                Assert.That(display.Select(v => (v.Name, v.Value)), Is.EqualTo(new[] { ("redemarrer", "Non"), ("jeton", ClientOperationRules.Masked) }));
                Assert.That(ClientOperationRules.DisplayLine(display), Does.Not.Contain("s3cret"));
            });
        }

        void Classify_WhenTemplateIsNamed_ShouldGuessCategory()
        {
            var fautes = new List<string>();
            foreach (var (name, playbook, category) in Classify_WhenTemplateIsNamed_ShouldGuessCategoryCases)
            {
                try { Check(name, playbook, category); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({name}, {playbook}, {category}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string name, string playbook, ClientOperationCategory category)
            {
                Assert.That(ClientOperationRules.Classify(name, playbook, "Mettre à jour"), Is.EqualTo(category));
            }
        }

        void Proposals_WhenTemplateIsAlreadyInTheCatalog_ShouldMarkItKnown()
        {
            var proposals = ClientOperationRules.Proposals([Template(2, "Détruire un environnement", "destroy.yml"), Template(1, "Déployer un client", "deploy.yml")],
                [Operation(9, ClientOperationCategory.Destroy) with { TemplateId = 2 }], "Mettre à jour");

            Assert.Multiple(() =>
            {
                Assert.That(proposals.Select(p => p.Operation.TemplateId), Is.EqualTo(new[] { 1, 2 }), "dans l'ordre des templates");
                Assert.That(proposals.Select(p => p.Known), Is.EqualTo(new[] { false, true }));
                Assert.That(proposals[1].Operation is { Capability: Capabilities.ClientsDestroy, Confirmation: ClientOperationConfirmation.RetypeArmed }, Is.True);
            });
        }

        void StopRequiresArming_ShouldBeTrueForADestructionOrADeploymentOnly()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientOperationRules.StopRequiresArming(ClientRunKind.Destroy), Is.True);
                Assert.That(ClientOperationRules.StopRequiresArming(ClientRunKind.Deploy), Is.True);
                Assert.That(ClientOperationRules.StopRequiresArming(ClientRunKind.Operation), Is.False);
                Assert.That(ClientOperationRules.StopRequiresArming(ClientRunKind.Action), Is.False);
            });
        }

        void ParseChoices_WhenTypedInTheCatalog_ShouldReadValuesAndLabelsBothWays()
        {
            var choices = ClientOperationRules.ParseChoices(" oui=Oui ; non = Non\nM ;; =vide");

            Assert.Multiple(() =>
            {
                Assert.That(choices.Select(c => (c.Value, c.Label)), Is.EqualTo(new[] { ("oui", "Oui"), ("non", "Non"), ("M", "M") }));
                Assert.That(ClientOperationRules.FormatChoices(choices), Is.EqualTo("oui=Oui ; non=Non ; M"));
                Assert.That(ClientOperationRules.ParseChoices(ClientOperationRules.FormatChoices(choices)), Is.EqualTo(choices));
            });
        }

        void Confirmation_WhenLevelIsSet_ShouldAskRetypeAndArming(ClientOperationConfirmation level, bool retype, bool arming)
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientOperationRules.RequiresRetype(level), Is.EqualTo(retype));
                Assert.That(ClientOperationRules.RequiresArming(level), Is.EqualTo(arming));
            });
        }

        void Variables_WhenProvidedVariablesAreNotDeclared_ShouldOnlyPassCodeAndName()
        {
            using var json = JsonDocument.Parse(ClientOperationRules.Variables([], "acme", "ACME", new Dictionary<string, string?>(), "acme", "motif"));

            Assert.That(json.RootElement.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "client_code", "client_name" }));
        }

        void Defaults_WhenParametersHaveDefaults_ShouldPrefillAskedOnes()
        {
            var defaults = ClientOperationRules.Defaults([Parameter("duree_min", ClientParameterType.Integer, defaultValue: "30"), Parameter("client_code"), Parameter("x")]);

            Assert.That(defaults, Is.EquivalentTo(new Dictionary<string, string?> { ["duree_min"] = "30", ["x"] = "" }));
        }

    }
}
