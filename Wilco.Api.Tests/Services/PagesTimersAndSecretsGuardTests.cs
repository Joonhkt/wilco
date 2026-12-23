namespace Wilco.Api.Tests.Services;

/// <summary>Code-reading guards of the pages and of the native window.</summary>
[TestFixture]
public sealed class PagesTimersAndSecretsGuardTests
{
    [Test]
    public void ServicesReport_WhenNoReadRuns_ShouldPollAtTheSettingNotEveryTwoSeconds()
    {
        var code = Read("Wilco.Web", "Pages", "Reports", "ServicesReport.razor.cs");

        Assert.Multiple(() =>
        {
            Assert.That(code, Does.Contain("ServicesSettings.IdlePollSeconds"));
            Assert.That(code, Does.Contain("ServicesReportRules.PollDelay("));
            Assert.That(code, Does.Not.Contain("TimeSpan.Zero, TimeSpan.FromSeconds(2)"), "plus de sondage fixe à 2 s");
        });
    }

    [Test]
    public void ConversationsView_WhenOneGroupDeleted_ShouldConfirmLikeDeleteAll()
    {
        var markup = Read("Wilco.Web", "Pages", "Tasks", "ConversationsView.razor");
        var start = markup.IndexOf("private async Task DeleteAsync(ConversationGroup group)", StringComparison.Ordinal);

        Assert.That(markup.Substring(start, 400), Does.Contain("_Dialogs.ConfirmAsync("));
    }

    [Test]
    public void ClientDirectoryCard_WhenOnlyReadingTheState_ShouldNotSayItNotifiesThePortal()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Read("Wilco.Web", "Pages", "Settings", "ClientDirectoryCard.razor"), Does.Not.Contain("Prévenir le portail"));
            Assert.That(Read("docs", "integrations.md"), Does.Not.Contain("Prévenir le portail"));
            Assert.That(Read("docs", "en", "integrations.md"), Does.Not.Contain("Tell the portal"));
        });
    }

    [Test]
    public void Infrastructure_WhenEditLinkNamesAPbsServer_ShouldOpenThePbsForm()
    {
        Assert.That(Read("Wilco.Web", "Pages", "Infrastructure", "Infrastructure.razor"), Does.Contain("_PbsServers.FirstOrDefault(d => d.Id == EditId)"));
    }

    [Test]
    public void ActionPages_WhenViewingAs_ShouldGreyTheirButtons()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Read("Wilco.Web", "Pages", "Integrations", "IntegrationsPage.razor"), Does.Contain("_CanRegistry = !_Access.IsViewingAs"));
            Assert.That(Read("Wilco.Web", "Pages", "ReverseProxy", "ReverseProxyPage.razor"), Does.Contain("_CanManage = !_AccessState.IsViewingAs"));
            Assert.That(Read("Wilco.Web", "Pages", "Clients", "ProbesPanel.razor"), Does.Contain("_CanManage = !_Access.IsViewingAs"));
            Assert.That(Read("Wilco.Web", "Pages", "Tasks", "OperationPage.razor"), Does.Contain("_Access.IsViewingAs || !UserRoles.PowerVm"));
            Assert.That(Read("Wilco.Web", "Pages", "Tasks", "TaskList.razor"), Does.Contain("!_Access.IsViewingAs && UserRoles.ExplainAlerts"));
        });
    }

    [Test]
    public void DialogHelper_WhenEscapeClosesAForm_ShouldClearTheTypedSecrets()
    {
        var script = Read("Wilco.Web", "wwwroot", "js", "dialog-helper.js");

        Assert.Multiple(() =>
        {
            Assert.That(script, Does.Contain("input[type=password], input[data-secret]"));
            Assert.That(script, Does.Contain("addEventListener('close'"));
            Assert.That(Read("Wilco.Web", "Pages", "Infrastructure", "DatacenterFormDialog.razor"), Does.Contain("data-secret @bind=\"_TokenSecret\""));
        });
    }

    [Test]
    public void Pages_WhenTheyStartATimer_ShouldDisposeIt()
    {
        var offenders = new List<string>();
        foreach (var file in WebSources())
        {
            var source = File.ReadAllText(file);
            // Each timer created is stopped by a Dispose of the page (the field or the list that holds it).
            var created = System.Text.RegularExpressions.Regex.Count(source, @"new Timer\(");
            var stopped = System.Text.RegularExpressions.Regex.Count(source, @"\.Dispose(Async)?\(|\?\.Dispose");
            if (created > 0 && stopped == 0)
                offenders.Add(Path.GetFileName(file));
        }

        Assert.That(offenders, Is.Empty, "un minuteur jamais arrêté à la fermeture de la page");
    }

    [Test]
    public void Pages_WhenTheyDoComfortJsCalls_ShouldGoThroughSafeJs()
    {
        var offenders = new List<string>();
        var pattern = new System.Text.RegularExpressions.Regex(
            "InvokeVoidAsync\\(\"(uiPrefs\\.set|scrollHelper\\.|selectMenu\\.|tableFit\\.|tabFit\\.|docsHelper\\.|codeBoxes\\.|placeFixedMenu|placeOpenMenu|inventoryScroll\\.|formHelper\\.)");
        foreach (var file in WebSources())
        {
            if (pattern.IsMatch(File.ReadAllText(file)))
                offenders.Add(Path.GetFileName(file));
        }

        Assert.That(offenders, Is.Empty, "appel de confort au navigateur sans SafeJs (TryVoidAsync)");
    }

    private static IEnumerable<string> WebSources()
    {
        var obj = $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}";
        var bin = $"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}";
        return Directory.EnumerateFiles(Path.Combine(Root(), "Wilco.Web"), "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
                        && !f.Contains(obj, StringComparison.Ordinal) && !f.Contains(bin, StringComparison.Ordinal));
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Wilco.slnx")))
            dir = dir.Parent;
        return dir!.FullName;
    }

    private static string Read(params string[] path) => ReadSource(Path.Combine([Root(), .. path]));
}
