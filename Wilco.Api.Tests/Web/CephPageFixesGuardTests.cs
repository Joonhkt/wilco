namespace Wilco.Api.Tests.Web;

/// <summary>Ceph page: wiring of the pure cores and order of the calls in the sources of the page and its windows (no bUnit).</summary>
[TestFixture]
public sealed class CephPageFixesGuardTests
{
    private static string Web(params string[] path) => RepositoryFiles.ReadSource(Path.Combine([RepositoryFiles.RepositoryRoot(), "Wilco.Web", .. path])).ReplaceLineEndings("\n");

    private static string Ceph(string file) => Web("Pages", "Ceph", file);

    private static string Method(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.That(start, Is.GreaterThanOrEqualTo(0), signature);
        var next = source.IndexOf("\n    private ", start + signature.Length, StringComparison.Ordinal);
        return next < 0 ? source[start..] : source[start..next];
    }

    [Test]
    public void Pools_ColonneQuota_RestantAccessibleEnEtroit()
    {
        var page = Ceph("CephPage.razor");
        var css = Ceph("CephPage.razor.css");
        var tools = page[page.IndexOf("class=\"ceph-pool-tools\"", StringComparison.Ordinal)..];
        tools = tools[..tools.IndexOf("</span>", StringComparison.Ordinal)];

        Assert.Multiple(() =>
        {
            Assert.That(css, Does.Contain(":nth-child(6) { display: none; }"), "la colonne Quota se cache sous 965 px");
            Assert.That(tools, Does.Contain("ShowQuotaAsync(pool)").And.Contain("ceph-pool-quota-narrow"), "le bouton Quota reste dans les outils du nom");
            Assert.That(css, Does.Contain(".ceph-pool-quota-narrow { display: none; }").And.Contain(".ceph-pool-quota-narrow { display: inline-flex; }"),
                "visible seulement quand la colonne Quota est cachée");
        });
    }

    [Test]
    public void Pools_ColonneAutoscaler_NeCoupeJamaisLeChoixLettreParLettre()
    {
        var css = Ceph("CephPage.razor.css");

        Assert.That(css, Does.Contain(".ceph-pools ::deep .select-field .select-btn { white-space: nowrap; overflow-wrap: normal; }"),
            "le champ de l'autoscaler (retour à la ligne partout) garde son texte sur une ligne");
    }

    [Test]
    public void FlagTask_WhenLaunched_ShouldBeRegisteredBeforeCephIsReread()
    {
        var dialog = Ceph("CephPauseDialog.razor");
        var run = Method(dialog, "private async Task RunAsync(");

        Assert.That(run.IndexOf("OnTaskLaunched.InvokeAsync(", StringComparison.Ordinal), Is.GreaterThan(-1).And.LessThan(run.IndexOf("OnDone.InvokeAsync(", StringComparison.Ordinal)),
            "la tâche de flags est suivie avant la relecture : sa fin pendant la relecture n'est plus perdue");
    }

    [Test]
    public void OsdBatchDialog_WhenShown_ShouldReadThePlanOnceEvenIfThePageRerendersMeanwhile()
    {
        var dialog = Ceph("CephOsdBatchDialog.razor");
        var show = Method(dialog, "public async Task ShowAsync()");

        Assert.Multiple(() =>
        {
            Assert.That(show, Does.Contain("_Reading = Refusals.Count == 0;"), "la lecture est déjà annoncée pendant l'ouverture : un rendu de la page n'en lance pas une seconde");
            Assert.That(show.IndexOf("_Reading = false;", StringComparison.Ordinal), Is.GreaterThan(show.IndexOf("await _Dialog.ShowAsync()", StringComparison.Ordinal)),
                "sans lecture à faire, l'annonce est retirée après l'ouverture seulement");
            Assert.That(show.IndexOf("_Reading = Refusals.Count == 0;", StringComparison.Ordinal), Is.LessThan(show.IndexOf("await _Dialog.ShowAsync()", StringComparison.Ordinal)));
        });
    }

    [Test]
    public void Page_WhenCephIsReadTwiceAtOnce_ShouldIgnoreTheOlderAnswer()
    {
        var code = Web("Pages", "Ceph", "CephPage.razor.cs");
        var load = Method(code, "private async Task LoadAsync(bool refresh, int retry = 0)");

        Assert.Multiple(() =>
        {
            Assert.That(load, Does.Contain("var request = _LoadSequence.Next();"));
            Assert.That(load, Does.Contain("!_LoadSequence.IsCurrent(request)"), "une réponse plus ancienne ne remplace jamais une plus récente");
            Assert.That(load.IndexOf("_LoadSequence.Next()", StringComparison.Ordinal), Is.LessThan(load.IndexOf("GetCephOverviewAsync(", StringComparison.Ordinal)));
        });
    }

    [Test]
    public void Page_WhenCephIsRead_ShouldKeepTheTabAndTheFlagChoiceValid()
    {
        var code = Web("Pages", "Ceph", "CephPage.razor.cs");
        var load = Method(code, "private async Task LoadAsync(bool refresh, int retry = 0)");
        var launched = Method(code, "private void OnFlagsTaskLaunched(TaskDto task)");

        Assert.Multiple(() =>
        {
            Assert.That(load, Does.Contain("CephPageRules.KeptChoice(_Detail,").And.Contain("CephPageRules.KeptChoice(_FlagToSet,"));
            Assert.That(launched, Does.Contain("_FlagToSet = "), "le menu est vidé dès le lancement");
        });
    }

    [Test]
    public void OsdBatchDialog_WhenCephBecomesHealthy_ShouldLoadThePlan()
    {
        var dialog = Ceph("CephOsdBatchDialog.razor");

        Assert.That(dialog, Does.Contain("OnParametersSetAsync").And.Contain("CephOsdBatchRules.ShouldLoadPlan("));
    }

    [Test]
    public void PoolDialogs_WhenThePoolIsReplicated_ShouldAnnounceTheNetDataLikeTheTab()
    {
        var edit = Ceph("CephPoolEditDialog.razor");
        var destroy = RepositoryFiles.ReadSource(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Api", "Services", "CephManageService.cs"));

        Assert.Multiple(() =>
        {
            Assert.That(edit, Does.Contain("CephPoolRules.NetUsed(pool)").And.Not.Contain("DisplayFormat.Bytes(pool.BytesUsed)"));
            Assert.That(destroy, Does.Contain("CephPoolRules.NetUsed").And.Not.Contain("pool?.BytesUsed").And.Not.Contain("Sum(p => p.BytesUsed)"));
        });
    }

    [Test]
    public void SetupPanel_WhenTheDatacenterIsRead_ShouldResetTheIgnoreConsistencyChoice()
    {
        var panel = RepositoryFiles.ReadSource(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Web", "Pages", "Tools", "CephSetupPanel.razor")).ReplaceLineEndings("\n");
        var load = Method(panel, "private async Task LoadAsync()");

        Assert.That(load, Does.Contain("_Ignore = false"), "« Partir quand même » ne passe pas d'un datacenter à l'autre");
    }
}
