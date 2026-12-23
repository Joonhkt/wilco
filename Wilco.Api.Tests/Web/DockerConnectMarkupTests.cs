using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Web;

/// <summary>"Connect" a Docker host: choice of the level, readable script (shown = run = pasted), write actions greyed out in read-only.</summary>
[TestFixture]
public sealed class DockerConnectMarkupTests
{
    private static string Read(string file) => File.ReadAllText(Path.Combine(DemoCompose.Root, "Wilco.Web", "Pages", "Docker", file)).ReplaceLineEndings("\n");

    [Test]
    public void Dialog_ShouldOfferBothLevelsAndShowTheRunScriptByAgentOrByHand()
    {
        var page = Read("DockerConnectDialog.razor");

        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain("role=\"radiogroup\"").And.Contain("@T(\"Lecture seule\")").And.Contain("@T(\"Lecture et écriture\")"));
            Assert.That(page, Does.Contain("_Saved == DockerAccessLevel.ReadWrite ? DockerAccessStep.RemoveWrite : DockerAccessStep.Read"),
                "lecture seule sur un hôte qui écrit : « Retirer l'écriture »");
            Assert.That(page, Does.Contain("T(\"Retirer l'écriture\")").And.Contain("T(\"Connecter en lecture seule\")"));
            Assert.That(page, Does.Contain("@if (AgentCommand is { } script)").And.Contain("<FoldedCommand Command=\"@script\"/>").And.Contain("<pre class=\"dk-command-text\">@command</pre>"),
                "le script lancé par l'agent, et le même à coller");
            Assert.That(page, Does.Contain("dk-command dk-command-script"));
            Assert.That(page, Does.Contain("new DockerAgentKeyRequest { User = _User.Trim(), Step = Step, StacksDir = _Dir.Trim() }"), "l'API rebâtit le même script");
            Assert.That(page, Does.Contain("Access = _Write ? DockerAccessLevel.ReadWrite : DockerAccessLevel.Read"));
        });
    }

    [Test]
    public void Dialog_ShouldOfferAutomaticOrManualKeyDepositWithTheAccountAndEveryButtonNextToClose()
    {
        var page = Read("DockerConnectDialog.razor");
        var body = page[..page.IndexOf("<Footer>", StringComparison.Ordinal)];
        var footer = page[page.IndexOf("<Footer>", StringComparison.Ordinal)..page.IndexOf("</Footer>", StringComparison.Ordinal)];
        var css = Read("DockerConnectDialog.razor.css");

        Assert.Multiple(() =>
        {
            Assert.That(body, Does.Contain("aria-label=\"@T(\"Déposer la clé\")\"").And.Contain("@T(\"Automatique\")").And.Contain("@T(\"Manuel\")"));
            Assert.That(body, Does.Contain("disabled=\"@(!AgentReady || _Busy)\" @onclick=\"() => ChooseDeposit(false)\"").And.Contain("ChooseDeposit(true)\">@T(\"Manuel\")"),
                "sans agent : Automatique grisé, Manuel toujours possible");
            Assert.That(body, Does.Contain("_Agent is { Ready: false } missing").And.Contain("class=\"dk-alert\"").And.Contain("Pas d'agent QEMU sur {0} : dépôt automatique impossible.")
                .And.Contain("Dépôt automatique impossible.").And.Contain("apt install qemu-guest-agent"), "agent absent : cadre rouge clair, la raison, le conseil");
            Assert.That(body, Does.Contain("@bind=\"_User\"").And.Contain("@T(\"Compte\")"), "le compte se règle dans le bloc");
            Assert.That(page, Does.Contain("_Manual = DockerViewRules.ManualDeposit(AgentReady, _DepositChosen, _Manual);")
                .And.Contain("private void ChooseDeposit(bool manual) => (_Manual, _DepositChosen) = (manual, true);"), "Manuel sans agent, Automatique sinon, choix fait gardé");
            Assert.That(page, Does.Not.Contain("CloseLabel=\"Annuler\""), "à côté de « Fermer », comme le reverse proxy ; « Annuler » seulement quand un code d'armement est demandé (DetailDialog)");
            Assert.That(css, Does.Contain(".dk-alert").And.Contain("var(--danger-bg)").And.Contain("var(--danger-text)"));
            Assert.That(page, Does.Not.Contain("Faire manuellement").And.Not.Contain("dk-link"), "plus de lien de bascule");
            Assert.That(footer, Does.Contain("@onclick=\"TryAsync\"").And.Contain("@T(\"Vérifier\")").And.Contain("@onclick=\"SaveAsync\"").And.Contain("@onclick=\"ConnectByAgentAsync\""),
                "Vérifier, Enregistrer, Connecter : dans le pied");
            Assert.That(body, Does.Not.Contain("@onclick=\"TryAsync\"").And.Not.Contain("@onclick=\"SaveAsync\"").And.Not.Contain("@onclick=\"ConnectByAgentAsync\""),
                "aucun bouton d'action dans le corps");
        });
    }

    /// <summary>A click on "Manual" while the agent was being read was overwritten by "Automatic" when the reading came back.</summary>
    [TestCase(false, false, false, true, TestName = "ManualDeposit_WhenTheAgentIsMissing_ShouldBeManual")]
    [TestCase(false, true, false, true, TestName = "ManualDeposit_WhenTheAgentIsMissingEvenIfAutomaticWasChosen_ShouldBeManual")]
    [TestCase(true, false, true, false, TestName = "ManualDeposit_WhenTheAgentIsReadyAndNothingWasChosen_ShouldBeAutomatic")]
    [TestCase(true, true, true, true, TestName = "ManualDeposit_WhenManualWasChosenWhileTheAgentWasRead_ShouldStayManual")]
    [TestCase(true, true, false, false, TestName = "ManualDeposit_WhenAutomaticWasChosen_ShouldStayAutomatic")]
    public void ManualDeposit_WhenTheAgentProbeReturns_ShouldKeepTheChoiceUnlessTheAgentIsMissing(bool agentReady, bool chosen, bool manual, bool expected) =>
        Assert.That(global::Entities.Services.DockerViewRules.ManualDeposit(agentReady, chosen, manual), Is.EqualTo(expected));

    [Test]
    public void ReadOnlyHost_ShouldGreyEveryWriteGestureAndOfferToSwitchToReadAndWrite()
    {
        var menu = Read("DockerRowMenu.razor");
        var host = Read("DockerHostPage.razor");

        Assert.Multiple(() =>
        {
            Assert.That(menu, Does.Contain("private bool Writes => Host.Access != DockerAccessLevel.Read;"));
            Assert.That(System.Text.RegularExpressions.Regex.Count(menu, @"disabled=""@\(!Writes \|\|"), Is.EqualTo(6),
                "démarrer/arrêter, mettre à jour, terminal, éditer, copier, supprimer");
            Assert.That(menu, Does.Contain("?ecriture=1").And.Contain("@T(\"Passer en lecture et écriture\")"));
            Assert.That(host, Does.Contain("T(\"Lu\") : T(\"Lu et écrit\")"));
            Assert.That(host, Does.Contain("disabled=\"@(host.Access == DockerAccessLevel.Read)\""), "Nettoyer grisé");
            Assert.That(host, Does.Contain("@onclick=\"() => EditAsync(true)\"").And.Contain("[SupplyParameterFromQuery(Name = \"ecriture\")]"));
        });
    }
}
