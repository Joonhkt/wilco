using System.Text.RegularExpressions;
using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     "Shared interface" area (Shared, Services, wwwroot): guards on the code of the fixes that have no
///     pure core (components and scripts); each test names the defect it prevents from coming back.
/// </summary>
[TestFixture]
public sealed partial class SharedInterfaceGuardTests
{
    private static string Read(params string[] parts) => ReadSource(Path.Combine([DemoCompose.Root, .. parts]));

    private static string Method(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.That(start, Is.GreaterThanOrEqualTo(0), signature);
        var next = source.IndexOf("\n    private ", start + signature.Length, StringComparison.Ordinal);
        var next2 = source.IndexOf("\n    public ", start + signature.Length, StringComparison.Ordinal);
        var end = new[] { next, next2, source.Length }.Where(i => i > 0).Min();
        return source[start..end];
    }

    // From operation A to operation B on the same page, the tree and the question kept the open outputs and the datacenter protection of
    // A.
    [Test]
    public void JobPage_WhenTheRouteGoesToAnotherJob_ShouldRebuildTheTreeAndTheAnswer()
    {
        var page = Read("Wilco.Web", "Pages", "Jobs", "JobPage.razor");

        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain("<JobTree @key=\"job.Id\""));
            Assert.That(page, Does.Contain("<JobAnswer @key=\"job.Id\""));
        });
    }

    // Whole cluster, an older preview or plan (other datacenter, other action) arriving last replaced the most recent one.
    [Test]
    public void ClusterWizard_WhenAnOlderPreviewOrPlanLandsLast_ShouldDropIt()
    {
        var wizard = Read("Wilco.Web", "Shared", "Components", "Proxmox", "NodeMaintenanceWizard.razor.cs");
        var load = Method(wizard, "private async Task LoadClusterAsync()");
        var plan = Method(wizard, "private async Task RecalculatePlanAsync()");

        Assert.Multiple(() =>
        {
            Assert.That(load, Does.Contain("_ClusterPending.Renew()").And.Contain("PreviewClusterUpdateAsync(Datacenter.Id, _ClusterMode, _ClusterAction, token)"));
            Assert.That(Regex.IsMatch(load, @"PreviewClusterUpdateAsync[^;]*;\s*if \(token\.IsCancellationRequested\)\s*return;"), Is.True, "aperçu périmé écarté");
            Assert.That(plan, Does.Contain("_PlanPending.Renew()").And.Contain("PlanClusterUpdateAsync(Datacenter.Id, ClusterRequest(), token)"));
            Assert.That(Regex.IsMatch(plan, @"PlanClusterUpdateAsync[^;]*;\s*if \(token\.IsCancellationRequested\)\s*return;"), Is.True, "plan périmé écarté");
            Assert.That(wizard, Does.Contain("_ClusterPending.Dispose();").And.Contain("_PlanPending.Dispose();"));
        });
    }

    private static string Proxmox(string file) => Read("Wilco.Web", "Shared", "Components", "Proxmox", file);

    private static string Shared(params string[] parts) => Read(["Wilco.Web", "Shared", "Components", .. parts]);

    private static string Script(string file) => Read("Wilco.Web", "wwwroot", "js", file);

    // Response of a superseded opening or reading discarded (including BackupJobOffer).
    [Test]
    public void Dialogs_WhenReopenedDuringASlowRead_ShouldDropTheOlderAnswer()
    {
        var packages = Proxmox("GuestPackagesDialog.razor");
        var offer = Proxmox("BackupJobOffer.razor");
        var vulnerabilities = Shared("VulnerabilityTableDialog.razor");
        var detail = Shared("Charts", "LiveDetailHost.razor");

        Assert.Multiple(() =>
        {
            Assert.That(Regex.Count(packages, @"if \(opening != _Opened\)\s*return;"), Is.GreaterThanOrEqualTo(3), "paquets : après chaque attente");
            Assert.That(offer, Does.Contain("(_Offer, _Candidates, _Datacenter) = ([], [], null);"), "le datacenter d'avant est oublié");
            Assert.That(Regex.Count(offer, @"reload != _Reload"), Is.GreaterThanOrEqualTo(2));
            Assert.That(vulnerabilities, Does.Contain("if (load != _Loads)").And.Contain("GetGuestVulnerabilitiesAsync(datacenterId, vmId, query)"),
                "l'export garde la VM de son départ");
            Assert.That(detail, Does.Contain("await watch.DisposeAsync();"), "l'abonnement d'une ouverture dépassée est rendu");
        });
    }

    // One re-read at a time (including JobTree), at the pace of the parameter, and never finished before the real end.
    [Test]
    public void JobFollowers_WhenTheApiIsSlow_ShouldNeverOverlapNorStopEarly()
    {
        var bulk = Proxmox("BulkJobProgress.razor");
        var tree = Proxmox("JobTree.razor");
        var helper = Proxmox("HelperScriptConsoleDialog.razor");
        var summary = Proxmox("GuestPackagesJobSummary.razor");
        var read = Method(bulk, "private async Task ReadProgressAsync()");

        Assert.Multiple(() =>
        {
            Assert.That(read.IndexOf("_ReadingProgress = true;", StringComparison.Ordinal), Is.LessThan(read.IndexOf("LoadOutputAsync", StringComparison.Ordinal)),
                "garde posée avant la relecture des sorties");
            Assert.That(tree, Does.Contain("if (_RefreshingOutputs)").And.Not.Contain("TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3)"));
            Assert.That(helper, Does.Contain("TasksSettings.LogRefreshSeconds").And.Contain("ApiErrorCodes.NotFound").And.Not.Contain("FromSeconds(2)"));
            Assert.That(summary, Does.Not.Contain("i < 90").And.Contain("read.Data is { IsFinished: true }"));
        });
    }

    // Nothing is created after closing (timer, subscription, render).
    [Test]
    public void Components_WhenClosedDuringTheirFirstLoad_ShouldNotLeaveTimersBehind()
    {
        var answer = Proxmox("JobAnswer.razor");
        var semaphore = Shared("Connectors", "SemaphoreTaskDialog.razor");
        var card = Shared("Dialog", "OperationTargetCard.razor");
        var bell = Shared("Layout", "NotificationBell.razor");
        var toasts = Shared("ToastContainer.razor");
        var wall = Shared("Walls", "WallBoard.razor");

        Assert.Multiple(() =>
        {
            Assert.That(answer, Does.Contain("_Tick is null && !_Disposed"));
            Assert.That(semaphore, Does.Contain("if (opening != _Opened || _Disposed)").And.Not.Contain("GetPublicSettingsAsync"));
            Assert.That(card, Does.Contain("if (_ReadFor != key || _Disposed)").And.Contain("private void OnArmingChanged(string datacenterId) => _ = InvokeAsync("));
            Assert.That(bell, Does.Contain("private void OnNotificationsChanged() => _ = InvokeAsync("));
            Assert.That(toasts, Does.Match(@"await Task\.Delay\(300\);\s*// [^\n]*\n\s*if \(_Disposed\)"));
            Assert.That(Regex.Count(wall, @"if \(_Disposed\)\s*return;"), Is.GreaterThanOrEqualTo(3));
        });
    }

    // Small shared screen defects.
    [Test]
    public void SharedScreens_WhenRendered_ShouldKeepTheirSmallGuards()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Shared("Layout", "CommandPalette.razor"), Does.Contain("private void OnAccessChanged() => _ = InvokeAsync("));
            Assert.That(Shared("Layout", "ConnectionPills.razor"), Does.Not.Contain("GetPublicSettingsAsync"));
            Assert.That(Shared("SortableTable", "SortableTable.razor"), Does.Contain("@{ var groups = _Groups; }").And.Contain("@foreach (var group in groups)"));
            Assert.That(Shared("Layout", "Breadcrumb.razor"), Does.Not.Contain("int.TryParse(segment, out _)"));
            Assert.That(Shared("Walls", "WallView.razor"), Does.Contain("width:@CssLength.Percent(bar.Value ?? 0, 0)"), "largeur bornée, en InvariantCulture");
            Assert.That(Shared("Layout", "Sidebar.razor"), Does.Not.Contain("_Js.InvokeAsync<bool>(\"sidebarState.isCollapsed\")"), "sur chaque page : un échec ne casse pas la mise en page");
            Assert.That(Shared("Layout", "ThemeToggle.razor"), Does.Not.Contain("_Js.InvokeAsync<"));
            foreach (var sync in new[] { Shared("Layout", "LanguageSync.razor"), Shared("Layout", "PrefetchSync.razor"), Shared("Theme", "ThemeSync.razor") })
                Assert.That(sync, Does.Not.Contain("catch (JSDisconnectedException)"));
        });
    }

    // Scripts.
    [Test]
    public void Scripts_WhenRead_ShouldKeepTheReviewFixes()
    {
        var download = Script("download.js");
        Assert.Multiple(() =>
        {
            Assert.That(Script("count-up.js"), Does.Contain("new WeakSet()").And.Contain("node.nodeValue !== written"), "comptage arrêté si Blazor a écrit entre-temps");
            Assert.That(Script("public-wall.js"), Does.Contain("next = REFUSED_RETRY;").And.Not.Match(@"refuse\(\);\s*return;"), "un refus ne coupe pas la télé pour de bon");
            Assert.That(Script("theme.js"), Does.Match(@"function themeStored\(\) \{\s*try"));
            Assert.That(Script("vnc-console.js"), Does.Contain("const sessions = new Map();").And.Not.Contain("let rfb = null;"), "une session par console");
            Assert.That(Script("docker-terminal.js"), Does.Contain("if (opening.get(element) !== turn)"));
            Assert.That(Script("row-fit.js"), Does.Contain("window.removeEventListener('scroll', bar.rfScroll, true);"));
            Assert.That(Script("hover-menus.js"), Does.Contain("window.removeEventListener('scroll', backdrop.hmScroll, true);").And.Contain("scope === quietedFor"));
            Assert.That(Script("hover-menus.js"), Does.Match(@"menu\.style\.transition = 'none';\s*menu\.style\.position = 'fixed';"), "menu placé sans transition, même avec « réduire les animations »");
            Assert.That(Script("wall-edit.js"), Does.Contain("requestAnimationFrame"));
            Assert.That(Script("task-dock.js"), Does.Contain("root.style.getPropertyValue('--tasks-dock-h') !== height"));
            Assert.That(download, Does.Contain("parsed.protocol !== 'https:' && parsed.protocol !== 'http:'"), "openInNewTab : adresse web seulement");
            Assert.That(download, Does.Not.Contain("new Blob(chunks"), "plus aucun fichier de sauvegarde gardé en mémoire de l'onglet");
        });
    }

    // Performance: every second, every curve sent back its whole path, its x-coordinates and its tooltips, even in a hidden
    // tab. The path belongs to the script after the first render; only the new points go out; nothing in a hidden tab.
    [Test]
    public void LiveSpark_WhenASampleArrives_ShouldSendOnlyTheNewPointAndNothingWhileHidden()
    {
        var spark = Shared("Charts", "LiveSpark.razor");
        var script = Script("live-spark.js");

        Assert.Multiple(() =>
        {
            Assert.That(spark, Does.Not.Contain("data-tips").And.Not.Contain("data-xs"), "plus de bulles ni d'abscisses renvoyées à chaque relevé");
            Assert.That(spark, Does.Contain("\"liveSpark.push\"").And.Contain("\"liveSpark.reset\"").And.Contain("LiveSparkDelta.Added("));
            Assert.That(spark, Does.Contain("protected override bool ShouldRender()"), "le cadre ne se redessine que s'il change");
            Assert.That(script, Does.Contain("push: function (spark, data)").And.Contain("visibilitychange"));
            Assert.That(Read("Wilco.Web", "Shared", "MainLayout.razor"), Does.Contain("<LiveVisibility/>"));
            Assert.That(Read("Wilco.Web", "Services", "LiveStore.cs"), Does.Contain("LiveRhythm.Redraw(Paused, due, sample.Reachable)"));
        });
    }
}
