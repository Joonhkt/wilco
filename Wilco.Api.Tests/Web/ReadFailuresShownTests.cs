namespace Wilco.Api.Tests.Web;

/// <summary>
///     Failed API reading (500, timeout, right refused): the screen says it, with "Retry" when reading again makes sense, instead of an empty
///     state ("No Docker host", "No node online", "No probe", "no valid email address") or an endless spinner.
/// </summary>
[TestFixture]
public sealed class ReadFailuresShownTests
{
    [TestCase("Wilco.Web/Pages/Vms/NewStackForm.razor", "<ApiErrorAlert Error=\"_HostsError\"", "(overview?.Hosts ?? [])")]
    [TestCase("Wilco.Web/Pages/Datacenters/NodeChecksStep.razor", "<ApiErrorAlert Error=\"_Error\" OnRetry=\"ReadAsync\"/>", null)]
    [TestCase("Wilco.Web/Pages/Datacenters/NodeClusterStep.razor", "<ApiErrorAlert Error=\"_Error\" OnRetry=\"ReadAsync\"/>", null)]
    [TestCase("Wilco.Web/Pages/Datacenters/NodeNetworkStep.razor", "<ApiErrorAlert Error=\"_Error\" OnRetry=\"PlanAsync\"/>", null)]
    [TestCase("Wilco.Web/Shared/Components/Widgets/NodeCpuWidget.razor", "Board.Data.Dashboard(dc) is { Success: false } failed", null)]
    [TestCase("Wilco.Web/Shared/Components/Widgets/NodeRingsWidget.razor", "Board.Data.Dashboard(dc) is { Success: false } failed", null)]
    [TestCase("Wilco.Web/Shared/Components/Widgets/RamHeatmapWidget.razor", "Board.Data.Dashboard(dc) is { Success: false } failed", null)]
    [TestCase("Wilco.Web/Shared/Components/Widgets/RamWaterfallWidget.razor", "Capacité illisible : {0}", null)]
    [TestCase("Wilco.Web/Shared/Components/Layout/NotificationBell.razor", "_FailedReason = response.Error", null)]
    [TestCase("Wilco.Web/Pages/Account/NotificationDestinationsBlock.razor", "<ApiErrorAlert Error=\"_LoadError\"", "response.Data ?? new NotificationDestinationsDto()")]
    [TestCase("Wilco.Web/Pages/Rights/ObjectsTab.razor", "_GivenError = given.Error", null)]
    [TestCase("Wilco.Web/Pages/Pbs/PbsDetail.razor", "_UpdatesError", "_Updates = updates.Data ?? _Updates;")]
    [TestCase("Wilco.Web/Pages/Integrations/ProbeMigrationDialog.razor", "_Preview is null && _Error is null", null)]
    [TestCase("Wilco.Web/Pages/Clients/ProbesPanel.razor", "<ApiErrorAlert Error=\"_ListError\"", "_Probes = listed.Data ?? [];")]
    [TestCase("Wilco.Web/Pages/Tools/RamReclaimPage.razor", "<ApiErrorAlert Error=\"_LoadError\"", "(datacenters.Data ?? [])")]
    [TestCase("Wilco.Web/Pages/Tools/ToolsPage.razor", "_DatacentersError", null)]
    [TestCase("Wilco.Web/Pages/Tools/ToolsPage.razor.cs", "_DatacentersError = datacenters.Data is null ? datacenters.Error", null)]
    [TestCase("Wilco.Web/Pages/ReadableRoute.razor", "ApiErrorCodes.ValidationError", "(await _Api.GetDatacentersAsync()).Data ?? []")]
    [TestCase("Wilco.Web/Pages/Jobs/JobPage.razor", "<ApiErrorAlert Error=\"_StillStoppedError\" OnRetry=\"LoadStillStoppedAsync\"", ".ToHashSet() : new HashSet<int>()")]
    [TestCase("Wilco.Web/Pages/Tools/ToolsPage.razor", "<ApiErrorAlert Error=\"_ScheduleError\" OnRetry=\"LoadScheduleAsync\"", null)]
    [TestCase("Wilco.Web/Pages/Tools/ToolsPage.razor.cs", "_ScheduleError = ", "(await _Api.GetScheduledMaintenancesAsync()).Data is")]
    [TestCase("Wilco.Web/Pages/Tools/ActionPlannerPage.razor", "<ApiErrorAlert Error=\"_MaintenancesError\" OnRetry=\"LoadMaintenancesAsync\"", "?? new Dictionary<int, ScheduledMaintenanceDto>()")]
    [TestCase("Wilco.Web/Pages/Tools/ActionPlannerPage.razor", "_Backups ??=", "?? new BackupPlannerDto()")]
    [TestCase("Wilco.Web/Pages/Settings/IdentityIntegrations.razor", "<ApiErrorAlert Error=\"_Error\" OnRetry=\"LoadAsync\"", ".ToList() ?? []")]
    public void Read_WhenTheApiFails_ShouldShowTheErrorNotAnEmptyState(string path, string shown, string? swallowed)
    {
        var source = RepositoryFiles.ReadSource(Path.Combine(RepositoryFiles.RepositoryRoot(), path));

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain(shown), "l'erreur de la lecture est gardée et montrée");
            if (swallowed is not null)
                Assert.That(source, Does.Not.Contain(swallowed), "la lecture en échec n'est plus prise pour une liste vide");
        });
    }
}
