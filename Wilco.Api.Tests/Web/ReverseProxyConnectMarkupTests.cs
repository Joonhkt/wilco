using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Web;

/// <summary>"Connect" window of a reverse proxy: choice locked while the level is read, readable script, "Through the QEMU agent" or "By hand".</summary>
[TestFixture]
public sealed class ReverseProxyConnectMarkupTests
{
    private static string Read(string file) => File.ReadAllText(Path.Combine(DemoCompose.Root, "Wilco.Web", "Pages", "ReverseProxy", file));

    [Test]
    public void Choice_WhenTheLevelIsLoading_ShouldBeDisabledAndNeverOverrideTheViewersClick()
    {
        var page = Read("ReverseProxyConnectDialog.razor");

        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain("private bool Loading => _Writes is null && CanWrite;"));
            Assert.That(page, Does.Contain("disabled=\"@(Loading || !CanWrite)\""));
            Assert.That(page, Does.Contain("disabled=\"@(Loading || (!CanRead && _Writes != true))\""));
            Assert.That(page, Does.Contain("if (!_Chosen)"));
        });
    }

    [Test]
    public void Script_WhenShown_ShouldBeTheRunScriptInAMonospaceBoxThatWrapsOnlyAtLineEnds()
    {
        var page = Read("ReverseProxyAccountInstall.razor");
        var css = File.ReadAllText(Path.Combine(DemoCompose.Root, "Wilco.Web", "wwwroot", "css", "proxmox.css"));

        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain("@Script(_Probe.Command!)").And.Contain("@Script(manual)"), "agent : le script lancé ; manuel : le script collé");
            Assert.That(page, Does.Contain("<pre class=\"dk-command-text\">@script</pre>").And.Contain("<CopyButton Text=\"@script\""), "montré et copié : le même texte");
            Assert.That(css, Does.Match(@"\.dk-command-script \.dk-command-text \{[^}]*max-height:[^}]*overflow: auto;[^}]*white-space: pre;"), "coupé en fin de ligne seulement, défilement dans le cadre");
            Assert.That(css, Does.Match(@"\.dk-command \{[^}]*color: var\(--code-text\)"), "même cadre que la connexion Docker, texte lisible");
        });
    }

    [Test]
    public void DropKey_WhenShown_ShouldOfferAutomaticAndManualAsRadiosWithTheAccountsAndAModifyLink()
    {
        var page = Read("ReverseProxyAccountInstall.razor").ReplaceLineEndings("\n");

        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain("role=\"radiogroup\"").And.Contain("@T(\"Automatique\")").And.Contain("@T(\"Manuel\")").And.Contain("@T(\"Déposer la clé\")"));
            Assert.That(page, Does.Contain("_Manual = !AgentReady;"), "d'office Automatique si l'agent peut, sinon Manuel");
            Assert.That(page, Does.Contain("@T(\"Compte en lecture : {0}\", _Probe.ReadUser)").And.Contain("@T(\"Compte d'écriture : {0}\", _Probe.User)"), "les comptes par leur nom");
            Assert.That(page, Does.Contain("ReverseProxySettings.WriteUser.Key").And.Contain("href=\"/integrations\"").And.Contain("@T(\"Modifier\")"));
            Assert.That(page, Does.Not.Contain("class=\"dk-link\""), "plus de petits liens pour changer de mode");
            Assert.That(System.Text.RegularExpressions.Regex.Count(page, "<a class=\"rpa-link act-blue\" href=[^>]*>@T\\(\"Modifier\"\\)</a>"), Is.EqualTo(2),
                "« Modifier » : couleur de son action (règle ActionButtons_ShouldCarryTheColorOfTheirAction)");
        });
    }

    [Test]
    public void DropKey_WhenTheAgentIsMissing_ShouldDisableAutomaticAndShowALightRedNotice()
    {
        var page = Read("ReverseProxyAccountInstall.razor").ReplaceLineEndings("\n");
        var css = Read("ReverseProxyAccountInstall.razor.css");

        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain("disabled=\"@(!agent || _Busy || _Verifying)\""), "Automatique grisé sans agent");
            Assert.That(page, Does.Contain("class=\"rpa-alert\" role=\"alert\"").And.Contain("Pas d'agent QEMU sur {0} : dépôt automatique impossible.").And.Contain("_Probe.Reason"));
            Assert.That(page, Does.Contain("apt install qemu-guest-agent"));
            Assert.That(css, Does.Match(@"\.rpa-alert \{[^}]*background: var\(--danger-bg\);[^}]*color: var\(--danger-text\)"), "fond rouge clair, jetons du thème");
        });
    }

    [Test]
    public void Buttons_WhenTheDialogIsShown_ShouldBeInTheFooterNextToCloseNotInTheBody()
    {
        var page = Read("ReverseProxyAccountInstall.razor").ReplaceLineEndings("\n");
        var dialog = Read("ReverseProxyConnectDialog.razor").ReplaceLineEndings("\n");
        var site = Read("ReverseProxySiteDialog.razor").ReplaceLineEndings("\n");
        var body = page[page.IndexOf("<div class=\"rpa\">", StringComparison.Ordinal)..page.IndexOf("@code {", StringComparison.Ordinal)];
        var footer = page[page.IndexOf("public RenderFragment FooterButtons", StringComparison.Ordinal)..page.IndexOf("protected override async Task OnAfterRenderAsync", StringComparison.Ordinal)];

        Assert.Multiple(() =>
        {
            Assert.That(body, Does.Not.Contain("<ArmedSubmit").And.Not.Contain("@VerifyButton"), "rien d'actionnable dans le corps");
            Assert.That(body, Does.Contain("<OperationTargetCard").And.Contain("@FooterButtons"), "cible dans le corps ; boutons seulement si la fenêtre n'a pas de pied partagé");
            Assert.That(footer, Does.Contain("<ArmedSubmit").And.Contain("@VerifyButton").And.Contain("@Action"), "installer / retirer l'écriture avec son armement, et Vérifier");
            Assert.That(dialog, Does.Contain("<Footer>").And.Contain("@_Install.FooterButtons").And.Contain("OnFooterChanged"));
            Assert.That(site, Does.Contain("@_Install.FooterButtons").And.Contain("OnFooterChanged"));
            // The @ref keeps the previous block (other level, other proxy) until the next render: its armed button must neither show nor act.
            Assert.That(page, Does.Contain("@implements IDisposable").And.Contain("public void Dispose() => Live = false;").And.Contain("!Live || _Probe is null || _Done is not null ? FooterKind.None"));
            Assert.That(page, Does.Contain("if (_Busy || !Live)").And.Contain("if (_Verifying || !Live)"), "bloc retiré : ni installation ni vérification");
            Assert.That(dialog, Does.Contain("_Install is { Live: true } && _Reading is not null && !Loading && Step is not null"));
            Assert.That(site, Does.Contain("_Install is { Live: true })"));
        });
    }

    [Test]
    public void Manual_WhenChosen_ShouldShowTheScriptThenVerifyWithoutArming()
    {
        var page = Read("ReverseProxyAccountInstall.razor").ReplaceLineEndings("\n");
        var manual = page[page.IndexOf("else if (_Manual && _Probe.ManualCommand", StringComparison.Ordinal)..page.IndexOf("@code {", StringComparison.Ordinal)];
        var footer = page[page.IndexOf("private FooterKind Footer", StringComparison.Ordinal)..page.IndexOf("public RenderFragment FooterButtons", StringComparison.Ordinal)];

        Assert.Multiple(() =>
        {
            Assert.That(manual, Does.Contain("@Script(manual)").And.Not.Contain("<OperationTargetCard").And.Not.Contain("<ArmedSubmit"), "à la main : pas d'armement");
            Assert.That(footer, Does.Contain("_Manual ? (_Probe.ManualCommand is not null ? FooterKind.Verify"), "Vérifier en mode manuel");
        });
    }
}
