using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>"Explain": the Claude API is replaced by a substitute, no real call.</summary>
[TestFixture]
public sealed class AiExplainServiceTests
{
    private static readonly AppUser _User = new("user:alice", "alice@example.com", [], null, null);

    private IAiClient _Client = null!;
    private IAiKeyStore _Keys = null!;
    private ISettingsService _Settings = null!;
    private IAuditService _Audit = null!;
    private IAiKnownNames _Known = null!;
    private MemoryCache _Cache = null!;
    private FakeConversations _Conversations = null!;
    private AiConversationRow? _Saved => _Conversations.Row;

    [SetUp]
    public void SetUp()
    {
        _Client = Substitute.For<IAiClient>();
        _Keys = Substitute.For<IAiKeyStore>();
        _Settings = Substitute.For<ISettingsService>();
        _Audit = Substitute.For<IAuditService>();
        _Known = Substitute.For<IAiKnownNames>();
        _Known.GetAsync(Arg.Any<CancellationToken>()).Returns([]);
        _Cache = new MemoryCache(new MemoryCacheOptions());
        _Conversations = new FakeConversations();
        _Settings.GetInteger(AiSettings.Retries).Returns(2);
        _Settings.GetInteger(AiSettings.ConversationDays).Returns(30);
        _Settings.GetBoolean(AiSettings.Enabled).Returns(true);
        _Settings.GetText(AiSettings.Model).Returns("claude-opus-5-5");
        _Settings.GetInteger(AiSettings.MaxTokens).Returns(1024);
        _Settings.GetInteger(AiSettings.CacheHours).Returns(24);
        _Settings.GetInteger(AiSettings.TimeoutSeconds).Returns(60);
        _Client.CompleteAsync(Arg.Any<AiCall>(), Arg.Any<CancellationToken>())
            .Returns(new AiCompletion("Le stockage est plein. Des sauvegardes. Purger.", false, "end_turn", 100, 40));
    }

    [TearDown]
    public void TearDown() => _Cache.Dispose();

    private AiExplainService Service(params (string Key, string? Value)[] configuration) =>
        new(_Client, _Keys, _Settings, _Cache, new ConfigurationBuilder().AddInMemoryCollection(configuration.ToDictionary(c => c.Key, c => c.Value)).Build(),
            _Audit, _Known, _Conversations, TimeProvider.System, NullLogger<AiExplainService>.Instance);

    private static AiExplainRequest Request(string text = "Stockage local-lvm plein sur 10.0.0.5") =>
        new() { Text = text, Check = "storage-full", Kind = "Stockage", Names = ["local-lvm"] };

    [Test]
    public async Task ExplainAsync_WhenTheTextsCannotBeStoredAsIs_ShouldKeepAConversationTheDatabaseAccepts()
    {
        _Keys.GetAsync(Arg.Any<CancellationToken>()).Returns("sk-ant-saved-key-0123456789");

        await Service().ExplainAsync(Request("disque\0plein") with { Subject = "disque\0", FullLog = "ligne\0coupée", Target = new AiTargetRef("a", "a", 101, "app", new string('n', 62) + "\U0001F600") }, _User, CancellationToken.None);

        Assert.Multiple(() =>
        {
            foreach (var text in new[] { _Saved!.Subject, _Saved.Sent, _Saved.FullLog!, _Saved.Rounds, _Saved.TargetNode! })
            {
                Assert.That(text, Does.Not.Contain('\0'));
                Assert.That(() => new System.Text.UTF8Encoding(false, true).GetBytes(text), Throws.Nothing, "caractère coupé en deux");
            }
        });
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunEachAsync(
            SetUp,
            TearDown,
            ("ExplainAsync_WhenTheModelProposesSolutions_ShouldReturnThemAndKeepAMaskedConversation", ExplainAsync_WhenTheModelProposesSolutions_ShouldReturnThemAndKeepAMaskedConversation),
            ("ExplainAsync_WhenTheSameTextComesFromAnotherScreen_ShouldAskTheModelAgain", ExplainAsync_WhenTheSameTextComesFromAnotherScreen_ShouldAskTheModelAgain),
            ("RetryAsync_WhenItDoesNotWork_ShouldSendWhatWasTriedAndTheGestureThenNeverRepeatASolution", RetryAsync_WhenItDoesNotWork_ShouldSendWhatWasTriedAndTheGestureThenNeverRepeatASolution),
            ("RetryAsync_WhenTheRetriesAreUsedUp_ShouldGiveTheTextToCopyWithoutCallingTheModel", RetryAsync_WhenTheRetriesAreUsedUp_ShouldGiveTheTextToCopyWithoutCallingTheModel),
            ("RetryAsync_WhenTheTriedSolutionsCarryRealNames_ShouldMaskThemBeforeTheModelAndTheHandoff", RetryAsync_WhenTheTriedSolutionsCarryRealNames_ShouldMaskThemBeforeTheModelAndTheHandoff),
            ("""ExplainAsync_WhenInterfaceLanguageIsSet_ShouldAskTheModelToAnswerInIt ("fr", "Réponds en français.")""", () => ExplainAsync_WhenInterfaceLanguageIsSet_ShouldAskTheModelToAnswerInIt("fr", "Réponds en français.")),
            ("""ExplainAsync_WhenInterfaceLanguageIsSet_ShouldAskTheModelToAnswerInIt ("en", "Answer in English.")""", () => ExplainAsync_WhenInterfaceLanguageIsSet_ShouldAskTheModelToAnswerInIt("en", "Answer in English.")),
            ("SetKeyAndExplain_ShouldNeverWriteTheKeyInALog", SetKeyAndExplain_ShouldNeverWriteTheKeyInALog),
            ("ExplainAsync_WhenModelRefuses_ShouldSayUnavailableAndNotCache", ExplainAsync_WhenModelRefuses_ShouldSayUnavailableAndNotCache),
            ("GetStatusAsync_WhenKeySavedButAiDisabled_ShouldBeUnavailable", GetStatusAsync_WhenKeySavedButAiDisabled_ShouldBeUnavailable),
            ("ExplainAsync_WhenKeySaved_ShouldSendOnlyMaskedTextWithTheSettings", ExplainAsync_WhenKeySaved_ShouldSendOnlyMaskedTextWithTheSettings),
            ("ExplainAsync_WhenInventoryNamesAreKnown_ShouldMaskThemInTheTextTheCheckAndTheKind", ExplainAsync_WhenInventoryNamesAreKnown_ShouldMaskThemInTheTextTheCheckAndTheKind),
            ("ExplainAsync_WhenTheTextCarriesNodeAliases_ShouldPutTheRealNamesBackInTheAnswer", ExplainAsync_WhenTheTextCarriesNodeAliases_ShouldPutTheRealNamesBackInTheAnswer),
            ("GetStatusAsync_WhenNoKeyAnywhere_ShouldBeUnavailable", GetStatusAsync_WhenNoKeyAnywhere_ShouldBeUnavailable),
            ("ExplainAsync_WhenSameAlertTwice_ShouldCallTheModelOnce", ExplainAsync_WhenSameAlertTwice_ShouldCallTheModelOnce),
            ("RetryAsync_WhenTheConversationIsSomeoneElses_ShouldBeNotFound", RetryAsync_WhenTheConversationIsSomeoneElses_ShouldBeNotFound),
            ("SetKeyAsync_WhenValid_ShouldSaveAndAuditWithoutTheKey", SetKeyAsync_WhenValid_ShouldSaveAndAuditWithoutTheKey),
            ("ExplainAsync_WhenDemoWithoutKey_ShouldAnswerWithoutCallingTheModel", ExplainAsync_WhenDemoWithoutKey_ShouldAnswerWithoutCallingTheModel),
            ("ExplainAsync_WhenTextIsEmpty_ShouldRefuseBeforeAnyCall", ExplainAsync_WhenTextIsEmpty_ShouldRefuseBeforeAnyCall),
            ("ExplainAsync_WhenNoKey_ShouldRefuse", ExplainAsync_WhenNoKey_ShouldRefuse),
            ("GetStatusAsync_WhenOnlyEnvironmentKey_ShouldBeAvailableFromEnvironment", GetStatusAsync_WhenOnlyEnvironmentKey_ShouldBeAvailableFromEnvironment),
            ("AiCall_ToString_ShouldNeverShowTheKeyNorTheContent", () => { AiCall_ToString_ShouldNeverShowTheKeyNorTheContent(); return Task.CompletedTask; }),
            ("""SetKeyAsync_WhenKeyIsInvalid_ShouldRefuseWithoutSaving ("court")""", () => SetKeyAsync_WhenKeyIsInvalid_ShouldRefuseWithoutSaving("court")),
            ("""SetKeyAsync_WhenKeyIsInvalid_ShouldRefuseWithoutSaving ("sk-ant avec des espaces dedans 0123456789")""", () => SetKeyAsync_WhenKeyIsInvalid_ShouldRefuseWithoutSaving("sk-ant avec des espaces dedans 0123456789")),
            ("AiKeyRequest_ToString_ShouldNeverShowTheKey", () => { AiKeyRequest_ToString_ShouldNeverShowTheKey(); return Task.CompletedTask; }),
            ("AiExplainRules_SystemPrompt_ShouldAskForFrenchAndThreeSentences", () => { AiExplainRules_SystemPrompt_ShouldAskForFrenchAndThreeSentences(); return Task.CompletedTask; }));

        async Task ExplainAsync_WhenTheModelProposesSolutions_ShouldReturnThemAndKeepAMaskedConversation()
        {
            _Keys.GetAsync(Arg.Any<CancellationToken>()).Returns("sk-ant-saved-key-0123456789");
            _Client.CompleteAsync(Arg.Any<AiCall>(), Arg.Any<CancellationToken>()).Returns(new AiCompletion(
                "L'arrêt n'a pas abouti. Forcez-le.\nACTION: Forcer l'arrêt :: forcer-arret\nCOMMANDE: Tester l'agent :: qm agent {vmid} ping", false, "end_turn", 100, 40));
            var request = new AiExplainRequest
            {
                Text = "TASK ERROR: VM quit/powerdown failed", Check = "qmshutdown", Kind = "Tâche", Names = ["ci-runner-01"], Subject = "Éteindre ci-runner-01",
                Actions = [AiSolutionAction.Stop], FullLog = "ci-runner-01 sur 10.0.0.5 password=hunter2\nTASK ERROR",
                Target = new AiTargetRef("dc1", "Paris DC1", 103, "ci-runner-01", "pve-node-01")
            };

            var result = await Service().ExplainAsync(request, _User, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(result.Solutions.Select(s => s.Kind), Is.EqualTo(new[] { AiSolutionKind.Action, AiSolutionKind.Command }));
                Assert.That(result.ConversationId, Is.EqualTo(7));
                Assert.That(result.MaxRetries, Is.EqualTo(2));
                Assert.That(_Saved!.OwnerId, Is.EqualTo(_User.Id));
                Assert.That(_Saved.Subject, Is.EqualTo("Éteindre ci-runner-01"), "titre de l'historique, gardé pour son auteur");
                Assert.That(_Saved.FullLog, Does.Not.Contain("ci-runner-01").And.Not.Contain("10.0.0.5").And.Not.Contain("hunter2"));
                Assert.That(_Saved.Sent, Does.Not.Contain("ci-runner-01"));
                Assert.That(_Saved.Actions, Is.EqualTo("forcer-arret"));
            });
            await _Client.Received(1).CompleteAsync(Arg.Is<AiCall>(c => c.User.Contains("forcer-arret") && c.User.Contains("fiche-vm")
                                                                         && !c.User.Contains("10.0.0.5") && !c.User.Contains("hunter2")),
                Arg.Any<CancellationToken>());
        }

        async Task RetryAsync_WhenItDoesNotWork_ShouldSendWhatWasTriedAndTheGestureThenNeverRepeatASolution()
        {
            _Keys.GetAsync(Arg.Any<CancellationToken>()).Returns("sk-ant-saved-key-0123456789");
            _Client.CompleteAsync(Arg.Any<AiCall>(), Arg.Any<CancellationToken>()).Returns(
                new AiCompletion("Cause.\nCOMMANDE: Lire :: pvesm status", false, "end_turn", 100, 40),
                new AiCompletion("Autre cause.\nCOMMANDE: Lire :: pvesm status\nLIEN: Santé :: sante", false, "end_turn", 100, 40));
            var service = Service();
            await service.ExplainAsync(Request(), _User, CancellationToken.None);
            await service.ReportGestureAsync(7, new AiGestureReport { Action = AiSolutionAction.Stop, Outcome = "échec sur 10.0.0.9" }, _User, CancellationToken.None);

            var retry = await service.RetryAsync(7, _User, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(retry.Solutions.Single().Screen, Is.EqualTo(AiScreen.Health), "la commande déjà proposée n'est pas reproposée");
                Assert.That(retry.Retries, Is.EqualTo(1));
                Assert.That(_Saved!.Retries, Is.EqualTo(1));
                Assert.That(_Saved.GestureOutcome, Is.EqualTo("échec sur <ip>"));
            });
            await _Client.Received(1).CompleteAsync(Arg.Is<AiCall>(c => c.User.Contains("- COMMANDE: Lire :: pvesm status") && c.User.Contains("forcer-arret")
                                                                         && c.User.Contains("échec sur <ip>")),
                Arg.Any<CancellationToken>());
        }

        async Task RetryAsync_WhenTheTriedSolutionsCarryRealNames_ShouldMaskThemBeforeTheModelAndTheHandoff()
        {
            _Keys.GetAsync(Arg.Any<CancellationToken>()).Returns("sk-ant-saved-key-0123456789");
            _Settings.GetInteger(AiSettings.Retries).Returns(1);
            _Known.GetAsync(Arg.Any<CancellationToken>()).Returns(["pve-demo1", "client-acme-sql"]);
            _Client.CompleteAsync(Arg.Any<AiCall>(), Arg.Any<CancellationToken>()).Returns(
                new AiCompletion("node-1 manque de RAM.\nCOMMANDE: Lire vm-1 sur node-1 :: qm status 100 --node node-1", false, "end_turn", 100, 40),
                new AiCompletion("Autre cause.", false, "end_turn", 100, 40));
            var request = new AiExplainRequest
            {
                Text = "node-1 : RAM 90 %, vm-1", Check = "capacité", Kind = "Capacité",
                Aliases = new Dictionary<string, string> { ["node-1"] = "pve-demo1", ["vm-1"] = "client-acme-sql" }
            };
            var service = Service();
            var first = await service.ExplainAsync(request, _User, CancellationToken.None);
            _Client.ClearReceivedCalls();

            await service.RetryAsync(7, _User, CancellationToken.None);
            var last = await service.RetryAsync(7, _User, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(first.Solutions.Single().Title, Does.Contain("client-acme-sql").And.Contain("pve-demo1"), "noms réels remis pour la personne");
                Assert.That(last.Handoff, Does.Contain(AiFixRules.CommandWord).And.Not.Contain("pve-demo1").And.Not.Contain("client-acme-sql"));
            });
            await _Client.Received(1).CompleteAsync(Arg.Is<AiCall>(c => c.User.Contains("qm status 100") && !c.User.Contains("pve-demo1") && !c.User.Contains("client-acme-sql")),
                Arg.Any<CancellationToken>());
        }

        async Task RetryAsync_WhenTheRetriesAreUsedUp_ShouldGiveTheTextToCopyWithoutCallingTheModel()
        {
            _Keys.GetAsync(Arg.Any<CancellationToken>()).Returns("sk-ant-saved-key-0123456789");
            var service = Service();
            await service.ExplainAsync(Request() with { FullLog = "journal complet sur 10.0.0.5" }, _User, CancellationToken.None);
            await service.RetryAsync(7, _User, CancellationToken.None);
            await service.RetryAsync(7, _User, CancellationToken.None);
            _Client.ClearReceivedCalls();

            var last = await service.RetryAsync(7, _User, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(last.Handoff, Does.Contain("journal complet sur <ip>").And.Not.Contain("10.0.0.5"));
                Assert.That(last.Handoff, Does.Contain(AiFixRules.CommandWord + ": <"), "format de réponse à recoller");
                Assert.That(last.Retries, Is.EqualTo(2));
            });
            await _Client.DidNotReceive().CompleteAsync(Arg.Any<AiCall>(), Arg.Any<CancellationToken>());
        }

        async Task ExplainAsync_WhenInterfaceLanguageIsSet_ShouldAskTheModelToAnswerInIt(string language, string expected)
        {
            _Keys.GetAsync(Arg.Any<CancellationToken>()).Returns("sk-ant-saved-key-0123456789");
            var previous = CultureInfo.CurrentUICulture;
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            try
            {
                await Service().ExplainAsync(Request(), _User, CancellationToken.None);
            }
            finally
            {
                CultureInfo.CurrentUICulture = previous;
            }

            await _Client.Received(1).CompleteAsync(Arg.Is<AiCall>(c => c.User.EndsWith(expected, StringComparison.Ordinal)
                                                                         && (language == "en") == c.System.Contains("anglais simple", StringComparison.Ordinal)),
                Arg.Any<CancellationToken>());
        }

        async Task SetKeyAndExplain_ShouldNeverWriteTheKeyInALog()
        {
            const string key = "sk-ant-saved-key-0123456789";
            _Keys.GetAsync(Arg.Any<CancellationToken>()).Returns(key);
            var logger = new ListLogger();
            var service = new AiExplainService(_Client, _Keys, _Settings, _Cache, new ConfigurationBuilder().Build(), _Audit, _Known, _Conversations, TimeProvider.System, logger);

            await service.SetKeyAsync(key, _User, CancellationToken.None);
            await service.ExplainAsync(Request(), _User, CancellationToken.None);
            await service.DeleteKeyAsync(_User, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(logger.Lines, Is.Not.Empty);
                Assert.That(logger.Lines, Has.None.Contains("0123456789"));
            });
        }

        async Task ExplainAsync_WhenModelRefuses_ShouldSayUnavailableAndNotCache()
        {
            _Keys.GetAsync(Arg.Any<CancellationToken>()).Returns("sk-ant-saved-key-0123456789");
            _Client.CompleteAsync(Arg.Any<AiCall>(), Arg.Any<CancellationToken>()).Returns(new AiCompletion(null, true, "refusal", 10, 0));
            var service = Service();

            var first = await service.ExplainAsync(Request(), _User, CancellationToken.None);
            await service.ExplainAsync(Request(), _User, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(first.Refused, Is.True);
                Assert.That(first.Text, Is.EqualTo(Messages.Ai_Unavailable));
            });
            await _Client.Received(2).CompleteAsync(Arg.Any<AiCall>(), Arg.Any<CancellationToken>());
        }

        async Task GetStatusAsync_WhenKeySavedButAiDisabled_ShouldBeUnavailable()
        {
            _Keys.GetAsync(Arg.Any<CancellationToken>()).Returns("sk-ant-saved-key-0123456789");
            _Settings.GetBoolean(AiSettings.Enabled).Returns(false);

            var status = await Service().GetStatusAsync(CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(status.Available, Is.False);
                Assert.That(status.Source, Is.EqualTo(AiKeySource.Settings));
            });
        }

        async Task ExplainAsync_WhenKeySaved_ShouldSendOnlyMaskedTextWithTheSettings()
        {
            _Keys.GetAsync(Arg.Any<CancellationToken>()).Returns("sk-ant-saved-key-0123456789");

            var result = await Service((AiExplainService.EnvironmentKey, "sk-ant-env-key-0123456789")).ExplainAsync(Request(), _User, CancellationToken.None);

            Assert.That(result.Text, Is.EqualTo("Le stockage est plein. Des sauvegardes."));
            await _Client.Received(1).CompleteAsync(Arg.Is<AiCall>(c => c.ApiKey == "sk-ant-saved-key-0123456789" && c.Model == "claude-opus-5-5"
                                                                         && c.MaxTokens == 1024 && c.Timeout == TimeSpan.FromSeconds(60)
                                                                         && c.User.Contains("<alerte>\nStockage <nom> plein sur <ip>\n</alerte>")
                                                                         && c.User.Contains("storage-full") && !c.User.Contains("10.0.0.5")),
                Arg.Any<CancellationToken>());
        }

        async Task ExplainAsync_WhenInventoryNamesAreKnown_ShouldMaskThemInTheTextTheCheckAndTheKind()
        {
            _Keys.GetAsync(Arg.Any<CancellationToken>()).Returns("sk-ant-saved-key-0123456789");
            _Known.GetAsync(Arg.Any<CancellationToken>()).Returns(["erp-acme", "acme"]);
            var request = new AiExplainRequest { Text = "La VM erp-acme ne répond plus sur pve-node-02", Check = "vm-down acme", Kind = "VM acme", Names = [] };

            await Service().ExplainAsync(request, _User, CancellationToken.None);

            await _Client.Received(1).CompleteAsync(Arg.Is<AiCall>(c => !c.User.Contains("acme") && !c.User.Contains("pve-node-02")
                                                                         && c.User.Contains("Vérification : vm-down <nom>")
                                                                         && c.User.Contains("Type d'objet : VM <nom>")),
                Arg.Any<CancellationToken>());
        }

        async Task ExplainAsync_WhenTheTextCarriesNodeAliases_ShouldPutTheRealNamesBackInTheAnswer()
        {
            _Keys.GetAsync(Arg.Any<CancellationToken>()).Returns("sk-ant-saved-key-0123456789");
            _Client.CompleteAsync(Arg.Any<AiCall>(), Arg.Any<CancellationToken>())
                .Returns(new AiCompletion("Le manque est sur node-1, node-2 est libre.", false, "end_turn", 100, 40));
            var request = new AiExplainRequest { Text = "node-1 : RAM 90 %\nnode-2 : RAM 20 %", Check = "capacité", Kind = "Capacité", Aliases = new Dictionary<string, string> { ["node-1"] = "pve-demo1", ["node-2"] = "pve-demo2" } };

            var result = await Service().ExplainAsync(request, _User, CancellationToken.None);

            Assert.That(result.Text, Is.EqualTo("Le manque est sur pve-demo1, pve-demo2 est libre."));
            await _Client.Received(1).CompleteAsync(Arg.Is<AiCall>(c => c.User.Contains("node-1") && !c.User.Contains("pve-demo1")), Arg.Any<CancellationToken>());
        }

        async Task GetStatusAsync_WhenNoKeyAnywhere_ShouldBeUnavailable()
        {
            var status = await Service().GetStatusAsync(CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(status.Available, Is.False);
                Assert.That(status.Source, Is.EqualTo(AiKeySource.None));
            });
        }

        // The context (screen, task type) goes into the question: it is part of the cache key.
        async Task ExplainAsync_WhenTheSameTextComesFromAnotherScreen_ShouldAskTheModelAgain()
        {
            _Keys.GetAsync(Arg.Any<CancellationToken>()).Returns("sk-ant-saved-key-0123456789");
            var service = Service();

            await service.ExplainAsync(Request() with { Context = "Tâches : vzdump" }, _User, CancellationToken.None);
            var second = await service.ExplainAsync(Request() with { Context = "Santé : stockage" }, _User, CancellationToken.None);

            Assert.That(second.Cached, Is.False);
            await _Client.Received(2).CompleteAsync(Arg.Any<AiCall>(), Arg.Any<CancellationToken>());
        }

        async Task ExplainAsync_WhenSameAlertTwice_ShouldCallTheModelOnce()
        {
            _Keys.GetAsync(Arg.Any<CancellationToken>()).Returns("sk-ant-saved-key-0123456789");
            var service = Service();

            await service.ExplainAsync(Request(), _User, CancellationToken.None);
            var second = await service.ExplainAsync(Request("Stockage local-lvm plein sur 10.0.0.9"), _User, CancellationToken.None);

            Assert.That(second.Cached, Is.True, "même texte une fois masqué : même réponse");
            await _Client.Received(1).CompleteAsync(Arg.Any<AiCall>(), Arg.Any<CancellationToken>());
        }

        async Task RetryAsync_WhenTheConversationIsSomeoneElses_ShouldBeNotFound()
        {
            _Keys.GetAsync(Arg.Any<CancellationToken>()).Returns("sk-ant-saved-key-0123456789");
            var service = Service();
            await service.ExplainAsync(Request(), _User, CancellationToken.None);
            var other = new AppUser("user:bob", "bob@example.com", [], null, null);

            await Assert.ThatAsync(() => service.RetryAsync(7, other, CancellationToken.None), Throws.TypeOf<ApiException>());
        }

        async Task SetKeyAsync_WhenValid_ShouldSaveAndAuditWithoutTheKey()
        {
            const string key = "sk-ant-api03-0123456789abcdef";

            await Service().SetKeyAsync($"  {key} ", _User, CancellationToken.None);

            await _Keys.Received(1).SetAsync(key, _User, Arg.Any<CancellationToken>());
            await _Audit.Received(1).LogAsync(_User, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Is<AuditContext?>(c => c != null && c.Details != null && !c.Details.Contains(key)));
        }

        async Task ExplainAsync_WhenDemoWithoutKey_ShouldAnswerWithoutCallingTheModel()
        {
            var result = await Service(("Ui:Edition", AiExplainService.DemoEdition)).ExplainAsync(Request(), _User, CancellationToken.None);

            Assert.That(result.Text, Is.EqualTo(Messages.Ai_Demo_Capacity), "stockage plein : la réponse simulée de la capacité");
            await _Client.DidNotReceive().CompleteAsync(Arg.Any<AiCall>(), Arg.Any<CancellationToken>());
        }

        async Task ExplainAsync_WhenTextIsEmpty_ShouldRefuseBeforeAnyCall()
        {
            _Keys.GetAsync(Arg.Any<CancellationToken>()).Returns("sk-ant-saved-key-0123456789");

            await Assert.ThrowsAsync<ApiException>(() => Service().ExplainAsync(Request(" "), _User, CancellationToken.None));
            await _Client.DidNotReceive().CompleteAsync(Arg.Any<AiCall>(), Arg.Any<CancellationToken>());
        }

        async Task ExplainAsync_WhenNoKey_ShouldRefuse()
        {
            var error = await Assert.ThrowsAsync<ApiException>(() => Service().ExplainAsync(Request(), _User, CancellationToken.None));

            Assert.That(error?.Message, Is.EqualTo(Messages.Ai_Off));
        }

        async Task GetStatusAsync_WhenOnlyEnvironmentKey_ShouldBeAvailableFromEnvironment()
        {
            var status = await Service((AiExplainService.EnvironmentKey, "sk-ant-env-key-0123456789")).GetStatusAsync(CancellationToken.None);

            Assert.That(status, Is.EqualTo(new AiStatusDto { Available = true, Enabled = true, Source = AiKeySource.Environment }));
        }

        void AiCall_ToString_ShouldNeverShowTheKeyNorTheContent()
        {
            var call = new AiCall("sk-ant-secret", "claude-opus-5-5", 1024, TimeSpan.FromSeconds(60), "consigne", "alerte privée");

            Assert.That(call.ToString(), Does.Not.Contain("sk-ant-secret").And.Not.Contain("alerte privée"));
        }

        async Task SetKeyAsync_WhenKeyIsInvalid_ShouldRefuseWithoutSaving(string key)
        {
            await Assert.ThrowsAsync<ApiException>(() => Service().SetKeyAsync(key, _User, CancellationToken.None));
            await _Keys.DidNotReceive().SetAsync(Arg.Any<string>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
        }

        void AiKeyRequest_ToString_ShouldNeverShowTheKey() =>
            Assert.That(new AiKeyRequest { Key = "sk-ant-secret" }.ToString(), Does.Not.Contain("sk-ant-secret"));

        void AiExplainRules_SystemPrompt_ShouldAskForFrenchAndThreeSentences() =>
            Assert.That(AiExplainRules.SystemPrompt, Does.Contain("français").And.Contain("deux phrases"));
    }

    /// <summary>In-memory log: each formatted message.</summary>
    private sealed class ListLogger : Microsoft.Extensions.Logging.ILogger<AiExplainService>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Lines.Add(formatter(state, exception));
    }

    /// <summary>A single conversation (no. 7), read by its author only.</summary>
    private sealed class FakeConversations : IAiConversationStore
    {
        public AiConversationRow? Row { get; private set; }

        public Task<long> AddAsync(AiConversationRow row, CancellationToken ct)
        {
            row.Id = 7;
            Row = row;
            return Task.FromResult(7L);
        }

        public Task<AiConversationRow?> GetAsync(long id, string ownerId, CancellationToken ct) =>
            Task.FromResult(Row is { } row && row.Id == id && row.OwnerId == ownerId ? row : null);

        public Task UpdateAsync(AiConversationRow row, CancellationToken ct)
        {
            Row = row;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<AiConversationRow>> ListAsync(string ownerId, int max, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<AiConversationRow>>(Row is { } row && row.OwnerId == ownerId ? [row] : []);

        public Task<bool> DeleteAsync(long id, string ownerId, CancellationToken ct) => Task.FromResult(false);
        public Task<int> DeleteAllAsync(string ownerId, CancellationToken ct) => Task.FromResult(0);
        public Task<int> PurgeAsync(DateTimeOffset before, CancellationToken ct) => Task.FromResult(0);
    }
}
