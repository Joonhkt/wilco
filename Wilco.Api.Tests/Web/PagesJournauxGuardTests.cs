using System.Text.RegularExpressions;
using static Wilco.Api.Tests.Web.PagesStaleReadsTests;

namespace Wilco.Api.Tests.Web;

/// <summary>Logs, Settings › Observability, Probes and late-response windows: guards on the page sources (no bUnit in this repository).</summary>
[TestFixture]
public sealed class PagesJournauxGuardTests
{
    [Test]
    public void NoHit_When7Days_ShouldNotSuggestLongerPeriod()
    {
        var page = Source("Logs/LogsPage.razor");

        Assert.That(page, Does.Match(@"else if \(_Hours < LongestPeriod\)\s*\{\s*<p>@T\(""Une période plus longue en trouvera peut-être\.""\)</p>"), "la phrase n'est dite que si une période plus longue existe");
    }

    [Test]
    public void TogglePause_WhenPutFails_ShouldRestoreSwitch()
    {
        var page = Source("Logs/LogsPage.razor");
        var body = Body(page, "SwitchAsync");

        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Match(@"<input class=""form-check-input"" type=""checkbox"" role=""switch""[^>]*@key=""[^""]*_SwitchEpoch\)?"""), "l'interrupteur est rendu à neuf après un échec");
            Assert.That(body, Does.Match(@"if \(!response\.Success\)\s*\{[^}]*_SwitchEpoch\+\+"));
        });
    }

    [Test]
    public void MetricsSwitch_ShouldRenderValidAriaChecked()
    {
        var page = Source("Settings/ObservabiliteCards.razor");

        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain(@"aria-checked=""@(_Prom.MetricsEnabled ? ""true"" : ""false"")"""));
            Assert.That(page, Does.Not.Contain(@"aria-checked=""@_Prom.MetricsEnabled"""));
        });
    }

    [Test]
    public void SettingSaved_ShouldRefreshCardState()
    {
        var page = Source("Settings/ObservabiliteCards.razor");

        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain("protected override async Task OnParametersSetAsync()"), "l'état des cartes suit les réglages de la page");
            Assert.That(Body(page, "CreateTokenAsync"), Does.Match(@"GetSettingsAsync\(\)[^;]*;[\s\S]*OnSettingChanged\.InvokeAsync"), "metrics.actif relu puis annoncé à la page");
        });
    }

    [Test]
    public void Reload_WhenStatusUnreadable_ShouldHideStaleStates()
    {
        var page = Source("Clients/ProbesPanel.razor");

        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Not.Contain("ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal) ?? _Status;"));
            Assert.That(page, Does.Contain("_Status = status.Data?.GroupBy("), "un état illisible remplace l'ancien par rien");
        });
    }

    [Test]
    public void ProbeDialog_ShouldReadConditionsThroughTheSharedRule()
    {
        var dialog = Source("Clients/ProbeDialog.razor");

        Assert.That(dialog, Does.Contain("ProbeFormRules.Split("));
    }

    [Test]
    public void Preview_WhenOlderResponseArrivesLast_ShouldKeepNewest()
    {
        var body = Body(Source("Logs/LogAlertDialog.razor"), "PreviewAsync");

        Assert.Multiple(() =>
        {
            Assert.That(body.IndexOf("++_PreviewNumber", StringComparison.Ordinal), Is.GreaterThan(0).And.LessThan(body.IndexOf("await ", StringComparison.Ordinal)));
            Assert.That(body, Does.Contain("number != _PreviewNumber"));
        });
    }

    [Test]
    public void Verify_WhenNameEditedDuringCheck_ShouldNotBeVerified()
    {
        var page = Source("Datacenters/NodeAccessStep.razor");
        var check = Body(page, "CheckAsync");

        Assert.Multiple(() =>
        {
            Assert.That(Body(page, "Edited"), Does.Contain("_Epoch++"));
            Assert.That(check, Does.Contain("var epoch = _Epoch;"));
            Assert.That(check, Does.Contain("epoch != _Epoch"));
        });
    }

    [Test]
    public void Simulate_WhenChoicesChangedDuringTest_ShouldDropResponse()
    {
        var source = Source("../Shared/Components/Proxmox/NodeMaintenanceWizard.razor.cs");

        Assert.Multiple(() =>
        {
            Assert.That(Body(source, "SimulateAsync"), Does.Contain("epoch != _SimulationEpoch"));
            Assert.That(Body(source, "SimulateClusterAsync"), Does.Contain("epoch != _SimulationEpoch"));
            Assert.That(Regex.Count(source, @"_Simulation = null;"), Is.EqualTo(1), "toute invalidation passe par ClearSimulation (une seule affectation à null)");
            Assert.That(source, Does.Contain("_SimulationEpoch++"));
        });
    }

    [Test]
    public void Open_WhenSwitchingPackage_ShouldKeepSpinnerForNewOne()
    {
        var body = Body(Source("../Shared/Components/Proxmox/PackageUpdateSummary.razor"), "ToggleAsync");

        Assert.That(body.IndexOf("_Open != package.Package", StringComparison.Ordinal), Is.GreaterThan(0)
            .And.LessThan(body.LastIndexOf("_Loading = false", StringComparison.Ordinal)), "la réponse d'un autre paquet ne coupe pas la roue du paquet ouvert");
    }

    [Test]
    public void LoadBackupStorages_WhenDialogReopenedOnAnotherDatacenter_ShouldDropTheAnswer()
    {
        var body = Body(Source("Infrastructure/DatacenterFormDialog.razor.cs"), "LoadBackupStoragesAsync");

        Assert.That(body, Does.Match(@"await _Api\.GetBackupStoragesAsync\(datacenterId\);\s*(//[^\n]*\n\s*)?if \(_Existing\?\.Id != datacenterId\)\s*return;"));
    }

    [Test]
    public void SwitchDatacenter_WhenARowCheckIsInFlight_ShouldCancelIt()
    {
        var body = Body(Source("Vms/NewVmDialog.razor.cs"), "SwitchDatacenterAsync");

        Assert.That(body, Does.Contain("_RowCheckPending.Cancel();"));
    }

    [Test]
    public void ContextRequest_WhenMessageIsVeryLong_ShouldClipItInTheAddress()
    {
        var client = Source("../Services/ProxmoxApiClient.Journaux.cs");

        Assert.That(client, Does.Contain("LogRules.ClipContext(request.Message)"));
    }
}
