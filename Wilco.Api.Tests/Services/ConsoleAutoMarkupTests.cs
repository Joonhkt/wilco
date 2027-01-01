using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Automatic console: what is checked in the sources of the Console tab (order of modes by the pure core, VNC /
///     Terminal choice with icons, fallback line, scripts loaded before the Proxmox session, attempts abandoned silently).
/// </summary>
[TestFixture]
public sealed class ConsoleAutoMarkupTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ConsoleTab_ShouldOpenModesInTheOrderOfTheCoreAndFallBackWithAQuietLine", ConsoleTab_ShouldOpenModesInTheOrderOfTheCoreAndFallBackWithAQuietLine),
            ("TerminalSession_ShouldUseTheConsoleRelayWithTheTerminalProtocol", TerminalSession_ShouldUseTheConsoleRelayWithTheTerminalProtocol),
            ("TypeButtons_ShouldLetTheScriptReadTheClipboardInTheClick", TypeButtons_ShouldLetTheScriptReadTheClipboardInTheClick));

        void ConsoleTab_ShouldOpenModesInTheOrderOfTheCoreAndFallBackWithAQuietLine()
        {
            var tab = Read("Wilco.Web", "Pages", "Vms", "GuestConsoleTab.razor");

            Assert.Multiple(() =>
            {
                Assert.That(tab, Does.Contain("ConsoleModeRules.Order(Guest.Summary.Type, Guest.HasSerial, Guest.VgaIsSerial, forced)"));
                Assert.That(tab, Does.Contain("ConsoleModeRules.OnDelayElapsed").And.Contain("OpenTimeoutSeconds"), "délai des Paramètres, verdict du cœur");
                Assert.That(tab, Does.Contain("T(\"{0} indisponible, {1} ouvert\"").And.Contain("console-notice"), "ligne discrète du repli");
                Assert.That(tab, Does.Contain("_Api.OpenConsoleAsync(Datacenter.Id, Guest.Summary.VmId, mode, prefill is null ? AiConversationId : _AiConversation)"), "terminal prêt : la conversation notée avec une commande, ou celle du bloc de l'IA");
                Assert.That(tab, Does.Contain("AbandonAsync(mode)"), "un essai raté est coupé avant le suivant");
            });
        }

        void TerminalSession_ShouldUseTheConsoleRelayWithTheTerminalProtocol()
        {
            var session = Read("Wilco.Web", "Services", "TerminalConsoleSession.cs");
            var relay = Read("Wilco.Api", "Hubs", "ConsoleRelay.cs");

            Assert.Multiple(() =>
            {
                Assert.That(session, Does.Contain("\"console/ws\""), "même relais que le VNC, jamais directement vers Proxmox");
                Assert.That(relay, Does.Contain("session.Mode == ConsoleMode.Terminal").And.Contain("NodeShellStartDetector.Started()"));
            });
        }

        void TypeButtons_ShouldLetTheScriptReadTheClipboardInTheClick()
        {
            // The browser only gives the clipboard right after a click: the script reads it there, on the buttons that carry data-console-type.
            var script = Read("Wilco.Web", "wwwroot", "js", "vnc-console.js");

            Assert.Multiple(() =>
            {
                foreach (var page in new[] { "GuestConsoleTab.razor", "ConsoleWindow.razor" })
                {
                    var buttons = Regex.Matches(Read("Wilco.Web", "Pages", "Vms", page), "<button\\b(?:(?!<button\\b).)*?@onclick=\"TypeClipboardAsync\"[^>]*>", RegexOptions.Singleline);
                    Assert.That(buttons, Has.Count.EqualTo(1), page);
                    Assert.That(buttons.Select(b => b.Value), Has.All.Match("\\sdata-console-type\\s"), page);
                }

                Assert.That(script, Does.Contain("closest('[data-console-type]')"), "le même repère dans le script");
            });
        }
    }

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path]));
}
