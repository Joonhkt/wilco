using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Screens of keys and tokens: the reason for a new mandate code stays displayed, the links to the audit follow the right to
///     read it and target the key, the command of the token guide is escaped, a privilege that was not read is neither checked nor counted.
/// </summary>
[TestFixture]
public sealed class KeyScreensMarkupTests
{
    private static string Read(string path) => RepositoryFiles.ReadSource(Path.Combine([DemoCompose.Root, .. path.Split('/')]));

    [Test]
    public void MandateDialog_WhenTheCodeIsExpired_ShouldKeepTheReasonOfTheNewCode()
    {
        var dialog = Read("Wilco.Web/Pages/Account/ApiTokenMandateDialog.razor");

        Assert.Multiple(() =>
        {
            Assert.That(dialog, Does.Contain("await ContinueAsync(response.Error?.Message);"), "la relance garde la raison");
            Assert.That(dialog, Does.Contain("(_Challenge, _Step, _Code, _Error) = (response.Data, 2, null, why);"));
        });
    }

    [Test]
    public void MandatesBlock_WhenThePersonCannotReadTheAudit_ShouldNotLinkToIt()
    {
        var block = Read("Wilco.Web/Pages/Account/ApiTokenMandatesBlock.razor");

        Assert.Multiple(() =>
        {
            Assert.That(block, Does.Contain("<AuthorizeView Roles=\"@UserRoles.ReadAudit\">"));
            Assert.That(block, Does.Not.Contain("AppLinks.Audit(action: AuditActions.ApiTokenMandateUse)"), "tous les mandats : viser la clé");
            Assert.That(block, Does.Contain("AppLinks.AuditTarget("));
        });
    }

    [Test]
    public void TokenGuide_WhenTheTokenIdComesFromTheAddress_ShouldEscapeItInTheCommand()
    {
        var guide = Read("Wilco.Web/Pages/Infrastructure/TokenGuide.razor");

        Assert.Multiple(() =>
        {
            Assert.That(guide, Does.Not.Contain("-token '@Pve'"));
            Assert.That(guide, Does.Contain("TokenCommands.PveTokenAclCommand(Pve, "));
        });
    }

    [Test]
    public void TokenGuide_WhenTheLevelIsChosen_ShouldShowAndCopyTheSameScript()
    {
        var guide = Read("Wilco.Web/Pages/Infrastructure/TokenGuide.razor");

        Assert.Multiple(() =>
        {
            Assert.That(guide, Does.Contain("role=\"radiogroup\"").And.Contain("@T(\"Lecture seule\")").And.Contain("@T(\"Lecture et écriture\")"));
            Assert.That(guide, Does.Contain("TokenCommands.PveScript(Pve, _Write ? PveTokenAccess.Manage : PveTokenAccess.ReadOnly)"));
            Assert.That(guide, Does.Contain("TokenCommands.PbsScript(Pbs, _Write)"));
            Assert.That(guide, Does.Contain("<pre class=\"dk-command-text\">@script</pre>").And.Contain("<CopyButton Text=\"@script\""), "même texte affiché et copié");
            Assert.That(guide, Does.Not.Contain("<pre class=\"detail-content\">@"), "aucun script hors du bloc commun");
        });
    }

    [Test]
    public void TokenRightsDialog_WhenAPrivilegeIsUnread_ShouldNeitherTickNorCountIt()
    {
        var dialog = Read("Wilco.Web/Pages/Infrastructure/TokenRightsDialog.razor");

        Assert.Multiple(() =>
        {
            Assert.That(dialog, Does.Contain("privilege.Unverified"));
            Assert.That(dialog, Does.Contain("bi-question-lg"));
        });
    }
}
