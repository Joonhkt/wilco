using Entities.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Command proposed by the AI, checked in the screen sources: Copy, ready terminal (command typed without Enter, never a
///     control character) and "Run" only for a read, always after a confirmation that shows the command and the target.
/// </summary>
[TestFixture]
public sealed class AiCommandMarkupTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Terminals_ShouldTypeTheCommandOnceWithoutEnter", Terminals_ShouldTypeTheCommandOnceWithoutEnter),
            ("Terminal_WhenTheShellStaysSilent_ShouldReleaseTheTypedAheadAfterTwoSeconds", Terminal_WhenTheShellStaysSilent_ShouldReleaseTheTypedAheadAfterTwoSeconds),
            ("Card_ShouldOfferCopyThenTheTerminalThenRunOnlyWhenAllowed", Card_ShouldOfferCopyThenTheTerminalThenRunOnlyWhenAllowed),
            ("Runner_ShouldConfirmTheExactCommandAndItsTargetBeforeRunning", Runner_ShouldConfirmTheExactCommandAndItsTargetBeforeRunning),
            ("RetryPrompt_WhenACommandWasRun_ShouldGiveItsOutputToTheAi", RetryPrompt_WhenACommandWasRun_ShouldGiveItsOutputToTheAi));

        void Terminals_ShouldTypeTheCommandOnceWithoutEnter()
        {
            var js = Read("wwwroot", "js", "docker-terminal.js");
            var shell = Read("Pages", "Datacenters", "NodeShellDialog.razor");
            var console = Read("Pages", "Vms", "GuestConsoleTab.razor");
            var session = Read("Services", "TerminalConsoleSession.cs");
            var node = Read("Pages", "Datacenters", "NodeActions.razor");

            Assert.Multiple(() =>
            {
                Assert.That(js, Does.Contain("socket.send(`i${prefill}`)").And.Contain("typable(prefill)"), "écrit tel quel, une fois");
                Assert.That(js, Does.Contain(@"!/[\u0000-\u001f\u007f-\u009f]/.test(text)"), "aucun caractère de contrôle, donc jamais d'Entrée");
                Assert.That(js, Does.Not.Contain("${prefill}\\r").And.Not.Contain("${prefill}\\n"));
                Assert.That(shell, Does.Contain("AiCommandRules.CanType(prefill)").And.Contain("\"node-shell/ws\", _Prefill"));
                Assert.That(session, Does.Contain("AiCommandRules.CanType(prefill) ? prefill : null"));
                Assert.That(console, Does.Contain("_Terminals.TakeGuest(Datacenter.Id, Guest.Summary.VmId)").And.Contain("ConnectAsync(ConsoleMode.Terminal)"));
                Assert.That(node, Does.Contain("_Terminals.TakeShell(Detail.Datacenter.Id, s.Name)").And.Contain("!CanShell"), "mêmes droits que le bouton Shell (datacenter entier)");
                Assert.That(Read("Services", "AiTerminalHandoff.cs"), Does.Contain("if (!AiCommandRules.CanType(command))").And.Contain("_Pending = null;"), "jamais gardée avec un caractère de contrôle, prise une fois");
            });
        }

        void Terminal_WhenTheShellStaysSilent_ShouldReleaseTheTypedAheadAfterTwoSeconds()
        {
            var js = Read("wwwroot", "js", "docker-terminal.js");
            Assert.Multiple(() =>
            {
                Assert.That(js, Does.Contain("const releaseTypedAhead = () =>"), "un seul chemin d'envoi de la saisie retenue");
                Assert.That(js, Does.Contain("setTimeout(releaseTypedAhead, 2000)"), "un shell sans invite ne retient pas la saisie pour toujours");
                Assert.That(js, Does.Contain("releaseTypedAhead();"), "la première sortie du shell la libère aussi");
            });
        }

        void Card_ShouldOfferCopyThenTheTerminalThenRunOnlyWhenAllowed()
        {
            var card = Read("Shared", "Components", "AiExplainCard.razor");
            var copy = card.IndexOf("<CopyButton Text=\"@text\"", StringComparison.Ordinal);

            Assert.Multiple(() =>
            {
                Assert.That(copy, Is.GreaterThan(0), "Copier, toujours");
                Assert.That(card.IndexOf("bi-terminal\" aria-hidden=\"true\"></i> @terminal", StringComparison.Ordinal), Is.GreaterThan(copy), "terminal prêt après Copier");
                Assert.That(card, Does.Contain("options is { TerminalLabel: { } terminal, TerminalHref: { } terminalHref }"), "bouton terminal seulement s'il est possible");
                Assert.That(card, Does.Contain("else if (options.ConsoleHref is { } consoleHref)").And.Contain("@T(\"Ouvrir la console\")"), "sinon l'onglet Console");
                Assert.That(card, Does.Contain("@if (options.CanRun && _Current?.ConversationId is { } conversation)"), "Lancer : une lecture permise, dans une conversation");
                Assert.That(card, Does.Contain("<i class=\"bi bi-play-fill\" aria-hidden=\"true\"></i> @T(\"Lancer\")"));
                Assert.That(card, Does.Contain("_Solutions.RunCommandAsync(target, options, command, conversation)"), "la confirmation est dans le runner");
                Assert.That(card, Does.Contain("_Solutions.OfferTerminalAsync(target, options, command"));
                Assert.That(card, Does.Not.Contain("RunAiCommandAsync("), "jamais d'appel direct sans confirmation");
                Assert.That(card, Does.Contain("<pre class=\"ai-run-output\">@run.Output</pre>"), "sortie sous la solution");
            });
        }

        void Runner_ShouldConfirmTheExactCommandAndItsTargetBeforeRunning()
        {
            var runner = Read("Services", "AiSolutionRunner.cs");
            var method = runner[runner.IndexOf("public async Task<AiCommandRunDto?> RunCommandAsync", StringComparison.Ordinal)..];

            Assert.Multiple(() =>
            {
                Assert.That(method, Does.Contain("runner.RunClientAsync(").And.Contain("new ConfirmDialogRequest(").And.Contain("Target: where"), "confirmation, cible, armement");
                Assert.That(method, Does.Contain("Detail: command"), "la commande exacte sur la cible");
                Assert.That(method.IndexOf("new ConfirmDialogRequest(", StringComparison.Ordinal), Is.LessThan(method.IndexOf("api.RunAiCommandAsync", StringComparison.Ordinal)));
                Assert.That(runner, Does.Contain("var readOnly = AiCommandRules.IsReadOnly(command, where) && guest.Allows(Capabilities.VmCommand);"));
            });
        }

        void RetryPrompt_WhenACommandWasRun_ShouldGiveItsOutputToTheAi()
        {
            var prompt = AiFixRules.RetryPrompt("Vérification : ceph", [], null, null, 1, 3, "GUIDE", "$ ceph -s\nHEALTH_WARN\nwilco-exit=0");

            Assert.That(prompt, Does.Contain("<sortie>\n$ ceph -s\nHEALTH_WARN").And.EndWith("GUIDE"));
        }
    }

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), "Wilco.Web", .. path]));
}
