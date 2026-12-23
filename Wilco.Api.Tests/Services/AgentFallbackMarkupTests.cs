namespace Wilco.Api.Tests.Services;

/// <summary>
///     Without a guest agent, the dialogs for a proxy's write account and for the Docker connection offer the same command to paste as root
///     (the agent's one), copyable, with "Check"; never when the agent can act.
/// </summary>
[TestFixture]
public sealed class AgentFallbackMarkupTests
{
    private static string Source(params string[] parts) => File.ReadAllText(Path.Combine([RepositoryFiles.RepositoryRoot(), "Wilco.Web", .. parts]));

    [Test]
    public void ProxyAccountWindow_WhenTheAgentCannotInstall_ShouldOfferTheCopyableCommandAndVerifyOnlyAfterTheReasonLine()
    {
        var source = Source("Pages", "ReverseProxy", "ReverseProxyAccountInstall.razor").ReplaceLineEndings("\n");
        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("_Probe.Reason").And.Contain("_Probe.ManualCommand is { } manual"), "la raison (cadre rouge), puis la commande seulement si l'API la donne");
            Assert.That(source, Does.Contain("Sans agent invité : collez ce script sur {0} en root").And.Contain("@Script(manual)").And.Contain("@VerifyButton"));
            Assert.That(source, Does.Contain("<CopyButton Text=\"@script\"").And.Contain("@onclick=\"VerifyAsync\"").And.Contain("@T(\"Vérifier\")"));
            Assert.That(source, Does.Contain("apt install qemu-guest-agent"), "comment installer l'agent pour l'automatique");
            Assert.That(source, Does.Contain("@T(\"Automatique\")").And.Contain("@T(\"Manuel\")").And.Contain("<OperationTargetCard"), "l'agent peut : Automatique ou Manuel au choix");
            Assert.That(source, Does.Contain("_Api.GetReverseProxySiteOptionsAsync(Proxy.Id, null)").And.Contain("options.Data?.Writable == true"), "Vérifier relit la connexion existante (écriture)");
            Assert.That(source, Does.Contain("_Api.ReadReverseProxyAsync(Proxy.Id)").And.Contain("ReverseProxyReadState.Read"), "Vérifier relit la connexion existante (lecture seule)");
            Assert.That(source, Does.Contain("_Missing = read.Data?.Error ?? read.Error?.Message").And.Contain("_Missing = Step == ReverseProxyAccountStep.RemoveWrite"), "ce qui manque encore s'affiche");
            Assert.That(source, Does.Not.Contain("…"));
        });
    }

    [Test]
    public void DockerConnectDialog_WhenTheAgentCannotConnect_ShouldGiveTheAgentCommandToPasteWithTheReasonAndVerify()
    {
        var source = Source("Pages", "Docker", "DockerConnectDialog.razor").ReplaceLineEndings("\n");
        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("DockerAgentRules.ManualCommand(Step, _User, _Key, Tag, _Dir)").And.Contain("DockerAgentRules.Command(Step, _User, _Key, Tag, _Dir)"),
                "la commande de l'agent, pas une autre");
            Assert.That(source, Does.Contain("_Agent is { Ready: false } missing").And.Contain("missing.Reason is { Length: > 0 } why"), "la raison reste affichée (cadre rouge)");
            Assert.That(source, Does.Contain("Sans agent invité : collez cette commande sur {0} en root").And.Contain("<CopyButton Text=\"@command\"")
                .And.Contain("@T(\"Vérifier\")"));
            Assert.That(source, Does.Contain("apt install qemu-guest-agent"));
            Assert.That(source, Does.Not.Contain("DockerCommands.KeyCommand"));
        });
    }
}
