extern alias WilcoWeb;

using System.Security.Claims;
using Entities.Interfaces;
using Entities.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Pages.Datacenters;
using WilcoWeb::Wilco.Pages.Reports;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Storages (add, edit, purge, replication), report history, ISOs and disk moves: the encryption key
///     shown only once is not lost, a refusal or a failed reading is said in the window, the list that was read remains.
/// </summary>
[TestFixture]
public sealed class StoragesIsosPagesTests
{
    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine([RepositoryFiles.RepositoryRoot(), "Wilco.Web", .. parts]));

    private static ServiceProvider Services(IProxmoxApiClient api, IJSRuntime js, out List<ToastMessage> toasts)
    {
        api.GetMyAccessAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<EffectiveAccessDto>.Fail("UNAVAILABLE", "Droits illisibles."));
        var toastService = new ToastService();
        var shown = new List<ToastMessage>();
        toastService.OnShow += shown.Add;
        toasts = shown;
        var access = new AccessState(api, new ViewAsState());
        var hub = new HubService(new ConfigurationBuilder().Build(), null!, api, new PublicSettingsState(api), NullLogger<HubService>.Instance);
        var gate = new ArmingGate();
        return new ServiceCollection()
            .AddSingleton(api).AddSingleton(access).AddSingleton(js).AddSingleton<IToastService>(toastService).AddSingleton(toastService).AddSingleton(gate)
            .AddSingleton(hub).AddSingleton(new PublicSettingsState(api)).AddSingleton(new GuestActionRunner(new DialogService(), toastService, hub, access, gate))
            .AddSingleton<AuthenticationStateProvider>(new SignedIn()).AddSingleton<NavigationManager>(new TestNavigation()).BuildServiceProvider();
    }

    [Test]
    public async Task PbsKey_WhenClosedWithoutAck_ShouldNotLoseTheKey()
    {
        var js = Substitute.For<IJSRuntime>();
        var api = Substitute.For<IProxmoxApiClient>();
        var datacenter = new DatacenterRef("dc1", "Site-B", DatacenterProtection.Test);
        var launched = new List<string>();
        await using var dialog = await ComponentHarness<StorageAddDialog>.CreateAsync(Services(api, js, out _),
            new Dictionary<string, object> { ["Datacenter"] = datacenter, ["OnLaunched"] = EventCallback.Factory.Create<JobDto>(this, j => launched.Add(j.Id)) });
        var job = new JobDto { Id = "j1", Tool = "storage-add", Title = "t", DatacenterId = "dc1", DatacenterName = "Site-B", RequestedBy = "admin" };
        dialog.SetField("_Added", new StorageAddResultDto { Job = job, EncryptionKey = "{\"kdf\":null}", Fingerprint = "aa:bb" });
        dialog.SetField("_AddedId", "pbs-1");
        dialog.SetField("_Open", true);

        await dialog.InvokeAsync("OnClosedAsync");

        Assert.That(dialog.Field<StorageAddResultDto>("_Added"), Is.Not.Null, "fermée par Échap sans la case cochée : la clé reste en mémoire");
        Assert.That(js.ReceivedCalls().Any(c => c.GetArguments().Any(a => a is "dialogHelper.showModal")), Is.True, "la fenêtre se rouvre sur la clé");

        dialog.SetField("_Saved", true);
        await dialog.InvokeAsync("OnClosedAsync");

        Assert.That(dialog.Field<StorageAddResultDto>("_Added"), Is.Null, "case cochée : la fermeture efface la clé");
        Assert.That(launched, Is.EqualTo(new[] { "j1" }), "la page reçoit le job à la fermeture, une seule fois");
    }

    [Test]
    public void ArmedDialog_WhenTheKeyIsShown_ShouldHideTheCloseCross()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Read("Pages", "Datacenters", "StorageAddDialog.razor"), Does.Contain("CloseCross=\"@(_Added is null)\""));
            Assert.That(Read("Shared", "Components", "Dialog", "ArmedDialog.razor"), Does.Contain("@if (CloseCross)"));
        });
    }

    [Test]
    public async Task ReportHistory_WhenOpeningARunFails_ShouldKeepTheListAndShowTheError()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        var run = new ReportRunDto { Id = 7, Kind = ReportHistoryKind.Backups, DatacenterId = "dc1", DatacenterName = "Site-A", StartedAt = DateTimeOffset.UtcNow, ConfirmedAt = DateTimeOffset.UtcNow, Reads = 1 };
        api.GetReportRunsAsync(ReportHistoryKind.Backups, Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<ReportRunDto>>.Ok([run]));
        api.GetReportRunAsync(7, Arg.Any<CancellationToken>()).Returns(ApiResponse<ReportRunDetailDto>.Fail("UNAVAILABLE", "Passage perdu."));
        await using var dialog = await ComponentHarness<ReportHistoryDialog>.CreateAsync(Services(api, Substitute.For<IJSRuntime>(), out _));

        await dialog.InvokeAsync("ShowAsync", ReportHistoryKind.Backups, "Sauvegardes");
        await dialog.InvokeAsync("OpenAsync", 7L);

        Assert.That(dialog.Html, Does.Contain("Passage perdu.").And.Contain("Site-A"), "l'erreur au-dessus, la liste des passages toujours là");
    }

    [Test]
    public async Task ReportHistory_WhenTheListCannotBeRead_ShouldShowTheErrorAndNoSpinner()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        api.GetReportRunsAsync(ReportHistoryKind.Backups, Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<ReportRunDto>>.Fail("UNAVAILABLE", "Base illisible."));
        await using var dialog = await ComponentHarness<ReportHistoryDialog>.CreateAsync(Services(api, Substitute.For<IJSRuntime>(), out _));

        await dialog.InvokeAsync("ShowAsync", ReportHistoryKind.Backups, "Sauvegardes");

        Assert.That(dialog.Html, Does.Contain("Base illisible.").And.Not.Contain("spinner"));
    }

    [Test]
    public void RunClientInFormWithResult_WhenTheMessageIsNull_ShouldShowNoToast()
    {
        var js = Substitute.For<IJSRuntime>();
        var api = Substitute.For<IProxmoxApiClient>();
        using var services = Services(api, js, out var toasts);
        var runner = services.GetRequiredService<GuestActionRunner>();

        var partial = runner.RunClientInFormWithResultAsync(() => Task.FromResult(ApiResponse<IsoRenameResultDto>.Ok(new IsoRenameResultDto { VolId = "a", NewName = "b", Nodes = [new("pve1", false, "x")] })),
            "ISO", r => r.Nodes.All(n => n.Renamed) ? "ISO renommée" : null, _ => { }).GetAwaiter().GetResult();

        Assert.That(partial, Is.Not.Null);
        Assert.That(toasts, Is.Empty, "une copie n'a pas suivi : aucun toast vert");

        runner.RunClientInFormWithResultAsync(() => Task.FromResult(ApiResponse<IsoRenameResultDto>.Ok(new IsoRenameResultDto { VolId = "a", NewName = "b", Nodes = [new("pve1", true, null)] })),
            "ISO", r => r.Nodes.All(n => n.Renamed) ? "ISO renommée" : null, _ => { }).GetAwaiter().GetResult();

        Assert.That(toasts.Select(t => t.Message), Is.EqualTo(new[] { "ISO renommée" }));
    }

    [Test]
    public void IsoPage_ShouldNotShowAGreenToastForAPartialRenameAndShowTheRetryError()
    {
        var page = Read("Pages", "Isos", "IsoPage.razor");
        var result = page[page.IndexOf("else if (_RenameResult is { } result)", StringComparison.Ordinal)..];
        result = result[..result.IndexOf("<div class=\"vmx-section\">", StringComparison.Ordinal)];
        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain("RunClientInFormWithResultAsync"));
            Assert.That(page, Does.Not.Contain("T(\"ISO — {0}\", file.Name), T(\"ISO renommée\")"));
            Assert.That(result, Does.Contain("<ApiErrorAlert Error=\"_RenameFailure\"/>"), "l'erreur de « Réessayer » est montrée sous l'issue nœud par nœud");
        });
    }

    [Test]
    public void IsoPage_WhenTheDatacenterChanges_ShouldClearTheSelectionAndTheMenu()
    {
        var page = Read("Pages", "Isos", "IsoPage.razor");
        var change = page[page.IndexOf("if (Dc != _LoadedDc)", StringComparison.Ordinal)..];
        change = change[..change.IndexOf("await LoadAsync(fresh: false);", StringComparison.Ordinal)];
        Assert.That(change, Does.Contain("_Selected.Clear();").And.Contain("_Menu"));
    }

    [Test]
    public void StoragePurgeDialog_WhenLaunching_ShouldSendThePreviewItShowed()
    {
        var dialog = Read("Pages", "Datacenters", "StoragePurgeDialog.razor");
        Assert.That(dialog, Does.Contain("PreviewId = _Preview?.PreviewId"));
    }

    [Test]
    public void IsoPage_WhenOneIsoIsSelected_ShouldAgreeTheCountInNumber()
    {
        var page = Read("Pages", "Isos", "IsoPage.razor");
        Assert.That(page, Does.Not.Contain("T(\"{0} ISO sélectionnées\""), "« 1 ISO sélectionnées » : l'accord se fait par Words.N");
        Assert.That(page, Does.Contain("Words.N(_Selected.Count, T(\"ISO sélectionnée\"), T(\"ISO sélectionnées\"))"));
    }

    [TestCase("StoragePurgeDialog.razor", "error => _Error = error?.Message ?? T(\"Purge refusée.\")")]
    [TestCase("ReplicationJobDialog.razor", "error => _Error = error")]
    public void Dialog_WhenTheApiRefuses_ShouldShowTheRefusalInTheWindow(string file, string callback)
    {
        Assert.That(Read("Pages", "Datacenters", file), Does.Contain(callback), "le refus de l'API est rendu à la fenêtre, pas perdu");
    }

    [Test]
    public void StorageEditDialog_WhenTheReadFails_ShouldRedrawAndShowASpinnerWhileReading()
    {
        var dialog = Read("Pages", "Datacenters", "StorageEditDialog.razor");
        var failure = dialog[dialog.IndexOf("T(\"Stockage illisible.\")", StringComparison.Ordinal)..];
        failure = failure[..failure.IndexOf("return;", StringComparison.Ordinal)];
        Assert.Multiple(() =>
        {
            Assert.That(failure, Does.Contain("StateHasChanged();"));
            Assert.That(dialog, Does.Contain("<LoadingSpinner"));
        });
    }

    [Test]
    public void GuestDisksMoveDialog_WhenProductionNeedsAPasskey_ShouldCarryTheSigningPlan()
    {
        var dialog = Read("Pages", "Vms", "GuestDisksMoveDialog.razor");
        var target = dialog[dialog.IndexOf("private OperationTarget OperationTarget", StringComparison.Ordinal)..];
        target = target[..target.IndexOf(';', StringComparison.Ordinal)];
        Assert.That(target, Does.Contain("Passkey: DiskMovePlanner.Passkey(Guest.Summary.Type, Guest.Summary.VmId)"));
    }

    private sealed class SignedIn : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "admin")], "test"))));
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/");

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
        }
    }
}
