using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ClientDeployRecoveryTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 4, 9, 0, 0, TimeSpan.Zero);

    private static readonly ClientOperationParameter[] _Parameters =
    [
        new() { Name = "client_code", Label = "Code" },
        new() { Name = "app_version", Label = "Version", Required = true, DefaultValue = "1.3.0" },
        new()
        {
            Name = "taille", Label = "Taille", Type = ClientParameterType.Choice, DefaultValue = "M",
            Choices = [new ClientParameterChoice { Label = "Petite", Value = "S" }, new ClientParameterChoice { Label = "Moyenne", Value = "M" }]
        },
        new() { Name = "jeton", Label = "Jeton", Type = ClientParameterType.Secret }
    ];

    private static ClientDto Client(bool active = false, DateTimeOffset? destroyed = null, int? environment = 12) => new()
    {
        Code = "gamma", Name = "Gamma Conseil", DatacenterId = "metz", Pool = "gamma", Active = active, DestroyedAt = destroyed, SemaphoreEnvironmentId = environment,
        SemaphoreEnvironmentName = environment is null ? null : "gamma"
    };

    private static ClientRunDto Run(long id, SemaphoreTaskStatus status, bool ended = true, ClientRunKind kind = ClientRunKind.Deploy) => new()
    {
        Id = id, ClientCode = "gamma", Kind = kind, Status = status, TaskId = 100 + (int)id, StartedAt = _Now.AddMinutes(id),
        EndedAt = ended ? _Now.AddMinutes(id + 1) : null
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("PreviousValues_ShouldPrefillTheAttemptTurningChoiceLabelsBackIntoValuesAndLeaveSecretsEmpty", PreviousValues_ShouldPrefillTheAttemptTurningChoiceLabelsBackIntoValuesAndLeaveSecretsEmpty),
            ("EnvironmentToDelete_ShouldBeTheAssistantEnvironmentStillNamedAfterTheCode", EnvironmentToDelete_ShouldBeTheAssistantEnvironmentStillNamedAfterTheCode),
            ("State_WhenFicheIsActiveDestroyedOrNeverDeployed_ShouldHaveNothingToRecover", State_WhenFicheIsActiveDestroyedOrNeverDeployed_ShouldHaveNothingToRecover),
            ("AbandonBlocker_WhenPoolExistsOrHasVms_ShouldSendTowardsDestroy", AbandonBlocker_WhenPoolExistsOrHasVms_ShouldSendTowardsDestroy),
            ("RetryBlocker_WhenEnvironmentIsMissingOrGoneOrNotFailed_ShouldSayWhy", RetryBlocker_WhenEnvironmentIsMissingOrGoneOrNotFailed_ShouldSayWhy),
            ("State_WhenTheLastAttemptFailedAfterAnOlderSuccess_ShouldUseTheMostRecentAttempt", State_WhenTheLastAttemptFailedAfterAnOlderSuccess_ShouldUseTheMostRecentAttempt),
            ("State_WhenADeployIsRunning_ShouldBeRunningEvenAfterAFailure", State_WhenADeployIsRunning_ShouldBeRunningEvenAfterAFailure),
            ("State_WhenTheLastAttemptSucceeded_ShouldHaveNothingToRecover", State_WhenTheLastAttemptSucceeded_ShouldHaveNothingToRecover),
            ("PreviousValues_WhenAParameterWasLeftEmpty_ShouldKeepItsDefault", PreviousValues_WhenAParameterWasLeftEmpty_ShouldKeepItsDefault),
            ("RawValues_WhenOperationIsNoLongerInTheCatalog_ShouldKeepTheValuesAsTheyWereKept", RawValues_WhenOperationIsNoLongerInTheCatalog_ShouldKeepTheValuesAsTheyWereKept),
            ("State_WhenLastDeployEndedWithoutSuccess_ShouldBeFailed (SemaphoreTaskStatus.Error)", () => State_WhenLastDeployEndedWithoutSuccess_ShouldBeFailed(SemaphoreTaskStatus.Error)),
            ("State_WhenLastDeployEndedWithoutSuccess_ShouldBeFailed (SemaphoreTaskStatus.Stopped)", () => State_WhenLastDeployEndedWithoutSuccess_ShouldBeFailed(SemaphoreTaskStatus.Stopped)),
            ("State_WhenLastDeployEndedWithoutSuccess_ShouldBeFailed (SemaphoreTaskStatus.Unknown)", () => State_WhenLastDeployEndedWithoutSuccess_ShouldBeFailed(SemaphoreTaskStatus.Unknown)),
            ("RetryBlocker_WhenFailedWithItsEnvironment_ShouldAllowTheRetry", RetryBlocker_WhenFailedWithItsEnvironment_ShouldAllowTheRetry));

        // ------------------------------------------------------------------------------------------- Settings and environment
        void PreviousValues_ShouldPrefillTheAttemptTurningChoiceLabelsBackIntoValuesAndLeaveSecretsEmpty()
        {
            var values = ClientDeployRecovery.PreviousValues(_Parameters,
            [
                new ClientRunValue("app_version", "Version", "1.4.0"), new ClientRunValue("taille", "Taille", "Petite"),
                new ClientRunValue("jeton", "Jeton", ClientOperationRules.Masked), new ClientRunValue("retire", "Retiré", "x")
            ]);

            Assert.Multiple(() =>
            {
                Assert.That(values["app_version"], Is.EqualTo("1.4.0"));
                Assert.That(values["taille"], Is.EqualTo("S"), "le libellé du choix redevient sa valeur");
                Assert.That(values["jeton"], Is.Empty, "un secret n'est jamais gardé : à ressaisir");
                Assert.That(values.ContainsKey("retire"), Is.False, "paramètre que l'opération ne déclare plus");
                Assert.That(values.ContainsKey("client_code"), Is.False, "variable fournie par l'application");
            });
        }

        void EnvironmentToDelete_ShouldBeTheAssistantEnvironmentStillNamedAfterTheCode()
        {
            var environments = new[]
            {
                new SemaphoreEnvironmentDto { Id = 12, Name = "Gamma" }, new SemaphoreEnvironmentDto { Id = 13, Name = "gamma" },
                new SemaphoreEnvironmentDto { Id = 1, Name = ".regles" }
            };

            Assert.Multiple(() =>
            {
                Assert.That(ClientDeployRecovery.EnvironmentToDelete("gamma", [12, 12], environments)?.Id, Is.EqualTo(12), "celui des tâches de déploiement");
                Assert.That(ClientDeployRecovery.EnvironmentToDelete("gamma", [99], environments), Is.Null, "déjà supprimé");
                Assert.That(ClientDeployRecovery.EnvironmentToDelete("gamma", [1], environments), Is.Null, "renommé ou autre environnement : jamais supprimé");
                Assert.That(ClientDeployRecovery.EnvironmentToDelete("gamma", [null], environments), Is.Null);
            });
        }

        void State_WhenFicheIsActiveDestroyedOrNeverDeployed_ShouldHaveNothingToRecover()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientDeployRecovery.State(Client(active: true), [Run(1, SemaphoreTaskStatus.Error)]), Is.EqualTo(ClientDeployState.None), "active");
                Assert.That(ClientDeployRecovery.State(Client(destroyed: _Now), [Run(1, SemaphoreTaskStatus.Error)]), Is.EqualTo(ClientDeployState.None), "détruite");
                Assert.That(ClientDeployRecovery.State(Client(), []), Is.EqualTo(ClientDeployState.None), "importée ou créée à la main, désactivée");
                Assert.That(ClientDeployRecovery.State(Client(), [Run(1, SemaphoreTaskStatus.Error, kind: ClientRunKind.Operation)]), Is.EqualTo(ClientDeployState.None),
                    "une opération en échec n'est pas un déploiement");
            });
        }

        void AbandonBlocker_WhenPoolExistsOrHasVms_ShouldSendTowardsDestroy()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientDeployRecovery.AbandonBlocker(Client(), ClientDeployState.Failed, poolExists: false, poolVms: 0, "Metz"), Is.Null);
                Assert.That(ClientDeployRecovery.AbandonBlocker(Client(), ClientDeployState.Failed, poolExists: true, poolVms: 0, "Metz"),
                    Does.Contain("Pool « gamma » présent sur Metz").And.Contain("Détruire un client"));
                Assert.That(ClientDeployRecovery.AbandonBlocker(Client(), ClientDeployState.Failed, poolExists: false, poolVms: 2, "Metz"), Does.Contain("(2 VM)"));
                Assert.That(ClientDeployRecovery.AbandonBlocker(Client(), ClientDeployState.Running, false, 0, "Metz"), Does.Contain("encore en cours"));
            });
        }

        void RetryBlocker_WhenEnvironmentIsMissingOrGoneOrNotFailed_ShouldSayWhy()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientDeployRecovery.RetryBlocker(Client(environment: null), ClientDeployState.Failed, true), Does.Contain("pas d'environnement Semaphore"));
                Assert.That(ClientDeployRecovery.RetryBlocker(Client(), ClientDeployState.Failed, false), Does.Contain("« gamma » (n° 12) n'existe plus"));
                Assert.That(ClientDeployRecovery.RetryBlocker(Client(), ClientDeployState.Running, true), Does.Contain("encore en cours"));
                Assert.That(ClientDeployRecovery.RetryBlocker(Client(), ClientDeployState.None, true), Does.Contain("pas de déploiement en échec"));
            });
        }

        void State_WhenTheLastAttemptFailedAfterAnOlderSuccess_ShouldUseTheMostRecentAttempt()
        {
            // The order of the tasks is that of their launch (number), not that of the received list.
            Assert.That(ClientDeployRecovery.State(Client(), [Run(3, SemaphoreTaskStatus.Error), Run(2, SemaphoreTaskStatus.Success)]),
                Is.EqualTo(ClientDeployState.Failed));
        }

        void State_WhenADeployIsRunning_ShouldBeRunningEvenAfterAFailure()
        {
            Assert.That(ClientDeployRecovery.State(Client(), [Run(1, SemaphoreTaskStatus.Error), Run(2, SemaphoreTaskStatus.Running, ended: false)]),
                Is.EqualTo(ClientDeployState.Running));
        }

        void State_WhenTheLastAttemptSucceeded_ShouldHaveNothingToRecover()
        {
            Assert.That(ClientDeployRecovery.State(Client(), [Run(1, SemaphoreTaskStatus.Stopped), Run(2, SemaphoreTaskStatus.Success)]),
                Is.EqualTo(ClientDeployState.None));
        }

        void PreviousValues_WhenAParameterWasLeftEmpty_ShouldKeepItsDefault()
        {
            var values = ClientDeployRecovery.PreviousValues(_Parameters, [new ClientRunValue("app_version", "Version", "1.4.0")]);

            Assert.That(values["taille"], Is.EqualTo("M"));
        }

        void RawValues_WhenOperationIsNoLongerInTheCatalog_ShouldKeepTheValuesAsTheyWereKept()
        {
            var raw = ClientOperationRules.RawValues(null, [new ClientRunValue("version_cible", "Version cible", "1.5.0")]);

            Assert.That(raw["version_cible"], Is.EqualTo("1.5.0"));
        }

        // ------------------------------------------------------------------------------------------- State
        void State_WhenLastDeployEndedWithoutSuccess_ShouldBeFailed(SemaphoreTaskStatus status)
        {
            Assert.That(ClientDeployRecovery.State(Client(), [Run(1, status)]), Is.EqualTo(ClientDeployState.Failed));
        }

        // ------------------------------------------------------------------------------------------- Actions permises
        void RetryBlocker_WhenFailedWithItsEnvironment_ShouldAllowTheRetry()
        {
            Assert.That(ClientDeployRecovery.RetryBlocker(Client(), ClientDeployState.Failed, environmentExists: true), Is.Null);
        }
    }
}
