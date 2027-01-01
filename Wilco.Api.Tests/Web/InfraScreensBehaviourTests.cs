extern alias WilcoWeb;

using System.Reflection;
using System.Security.Claims;
using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Pages.Account;
using WilcoWeb::Wilco.Pages.Ceph;
using WilcoWeb::Wilco.Pages.Certificats;
using WilcoWeb::Wilco.Pages.Clients;
using WilcoWeb::Wilco.Pages.Configuration;
using WilcoWeb::Wilco.Pages.Corbeille;
using WilcoWeb::Wilco.Pages.Datacenters;
using WilcoWeb::Wilco.Pages.Health;
using WilcoWeb::Wilco.Pages.Integrations;
using WilcoWeb::Wilco.Pages.Labo;
using WilcoWeb::Wilco.Pages.Pbs;
using WilcoWeb::Wilco.Pages.Reports;
using WilcoWeb::Wilco.Pages.ReverseProxy;
using WilcoWeb::Wilco.Pages.Rights;
using WilcoWeb::Wilco.Pages.Sdn;
using WilcoWeb::Wilco.Pages.Settings;
using WilcoWeb::Wilco.Pages.Tools;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Windows and panels of the infrastructure, rights and settings pages rendered for real (HtmlRenderer): what is sent is what is on
///     screen, an answer asked for something else never lands there, a secret leaves with its window, a gesture goes once.
/// </summary>
[TestFixture]
public sealed class InfraScreensBehaviourTests
{
    private static readonly DatacenterRef _Labo = new("dc1", "Labo", DatacenterProtection.Test);
    private static readonly DatacenterRef _Other = new("dc2", "Prod", DatacenterProtection.Test);

    private IProxmoxApiClient _Api = null!;
    private DialogService _Dialogs = null!;
    private ToastService _Toasts = null!;

    [SetUp]
    public void SetUp()
    {
        _Api = MigrationDialogsRenderTests.Api();
        _Dialogs = new DialogService();
        _Toasts = new ToastService();
        // Readings the windows make by themselves when they open.
        _Api.GetPbsServerAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<DatacenterDto>.Fail("X", "muet"));
        _Api.GetPbsServersAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<DatacenterDto>>.Ok([]));
        _Api.PreviewPbsPruneJobAsync(Arg.Any<string>(), Arg.Any<PbsPrunePreviewRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<PbsPruneSimulationDto>.Fail("X", "muet"));
        _Api.GetCephConsistencyAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<CephConsistencyDto>.Fail("X", "muet"));
        _Api.GetNodeHardwareAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<NodeHardwareDto>.Fail("X", "muet"));
        _Api.GetDatacenterNodesAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<DatacenterNodesDto>>.Ok([]));
        _Api.PreviewLinkedGroupChangeAsync(Arg.Any<string>(), Arg.Any<LinkGroupRequest>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<LinkedGroupChangeDto>.Ok(new LinkedGroupChangeDto()));
    }

    private sealed class Navigation : NavigationManager
    {
        public Navigation() => Initialize("http://localhost/", "http://localhost/");

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
        }
    }

    private sealed class SignedIn : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "admin")], "test"))));
    }

    private Task<ComponentHarness<T>> RenderAsync<T>(Dictionary<string, object>? parameters = null) where T : class, IComponent
    {
        var access = new AccessState(_Api, new ViewAsState());
        var gate = new ArmingGate();
        var settings = new PublicSettingsState(_Api);
        var hub = new HubService(new ConfigurationBuilder().Build(), null!, _Api, settings, NullLogger<HubService>.Instance);
        return ComponentHarness<T>.CreateAsync(new ServiceCollection().AddLogging().AddAuthorizationCore().AddCascadingAuthenticationState()
            .AddSingleton<AuthenticationStateProvider>(new SignedIn())
            .AddSingleton(_Api).AddSingleton(access).AddSingleton(Substitute.For<IJSRuntime>()).AddSingleton<IToastService>(_Toasts).AddSingleton(gate)
            .AddSingleton(hub).AddSingleton(new WebConfigurationState(_ => null, false)).AddSingleton(settings).AddSingleton<IDialogService>(_Dialogs).AddSingleton(new GuestActionRunner(_Dialogs, _Toasts, hub, access, gate))
            .AddSingleton<NavigationManager>(new Navigation()).AddSingleton<UiState>().AddSingleton<ViewAsState>().AddSingleton<RouteResolver>().BuildServiceProvider(), parameters);
    }

    private static Dictionary<string, object> On(DatacenterRef datacenter) => new() { ["Datacenter"] = datacenter };

    private static TaskCompletionSource<ApiResponse<T>> Slow<T>() => new();

    // ------------------------------------------------------------------ PBS

    [Test]
    public async Task PbsJob_WhenAJobLimitedInDepthIsSavedAgain_ShouldKeepItsDepth()
    {
        PbsJobRequest? sent = null;
        PbsPrunePreviewRequest? previewed = null;
        _Api.SavePbsJobAsync("pbs1", Arg.Do<PbsJobRequest>(r => sent = r), Arg.Any<CancellationToken>()).Returns(ApiResponse<OperationResult>.Fail("X", "refus"));
        _Api.PreviewPbsPruneJobAsync("pbs1", Arg.Do<PbsPrunePreviewRequest>(r => previewed = r), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<PbsPruneSimulationDto>.Ok(new PbsPruneSimulationDto()));
        var server = new DatacenterDto { Id = "pbs1", Name = "Sauvegardes", ApiUrl = "https://pbs.test:8007", TokenId = "wilco@pbs!t", Protection = DatacenterProtection.Test };
        var job = new PbsJobConfigDto { Kind = PbsJobKind.Prune, Id = "purge-hdd", Store = "hdd", Ns = "labo", Schedule = "sun 03:00", MaxDepth = 0, KeepLast = 3 };
        await using var dialog = await RenderAsync<PbsJobDialog>(new Dictionary<string, object>
        {
            ["Server"] = server, ["Overview"] = new PbsOverviewDto { Server = server, Datastores = [new PbsDatastoreDto { Name = "hdd" }] }, ["Config"] = new PbsConfigDto { Jobs = [job] }
        });

        await dialog.InvokeAsync("ShowAsync", job);
        dialog.SetField("_Ready", true);
        await dialog.InvokeAsync("RunAsync");

        Assert.Multiple(() =>
        {
            Assert.That(previewed?.MaxDepth, Is.Zero, "l'aperçu compte comme le job : ce niveau seulement");
            Assert.That(sent?.MaxDepth, Is.Zero, "sans profondeur, la purge descendrait dans tous les namespaces du dessous");
        });
    }

    [Test]
    public async Task PbsJob_WhenANewJobFollowsALimitedOne_ShouldNotTakeItsDepth()
    {
        PbsJobRequest? sent = null;
        _Api.SavePbsJobAsync("pbs1", Arg.Do<PbsJobRequest>(r => sent = r), Arg.Any<CancellationToken>()).Returns(ApiResponse<OperationResult>.Fail("X", "refus"));
        var server = new DatacenterDto { Id = "pbs1", Name = "Sauvegardes", ApiUrl = "https://pbs.test:8007", TokenId = "wilco@pbs!t", Protection = DatacenterProtection.Test };
        var job = new PbsJobConfigDto { Kind = PbsJobKind.Prune, Id = "purge-hdd", Store = "hdd", Schedule = "sun 03:00", MaxDepth = 2, KeepLast = 3 };
        await using var dialog = await RenderAsync<PbsJobDialog>(new Dictionary<string, object>
        {
            ["Server"] = server, ["Overview"] = new PbsOverviewDto { Server = server, Datastores = [new PbsDatastoreDto { Name = "hdd" }] }, ["Config"] = new PbsConfigDto { Jobs = [job] }
        });
        await dialog.InvokeAsync("ShowAsync", job);

        await dialog.InvokeAsync("ShowAsync", [null]);
        dialog.SetField("_Ready", true);
        await dialog.InvokeAsync("RunAsync");

        Assert.That(sent, Is.Not.Null);
        Assert.That(sent!.MaxDepth, Is.Null);
    }

    [Test]
    public async Task PbsSyncPair_WhenOpenedAgainDuringTheReading_ShouldKeepTheServersOfTheLastOpening()
    {
        var slow = Slow<IReadOnlyList<DatacenterDto>>();
        var second = new DatacenterDto { Id = "pbs9", Name = "Second", ApiUrl = "https://pbs9.test:8007", TokenId = "wilco@pbs!t" };
        _Api.GetPbsServersAsync(Arg.Any<CancellationToken>()).Returns(slow.Task, Task.FromResult(ApiResponse<IReadOnlyList<DatacenterDto>>.Ok([second])));
        _Api.GetPbsOverviewAsync("pbs9", Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<PbsOverviewDto>.Fail("X", "muet"));
        var server = new DatacenterDto { Id = "pbs1", Name = "Sauvegardes", ApiUrl = "https://pbs.test:8007", TokenId = "wilco@pbs!t", Protection = DatacenterProtection.Test };
        await using var dialog = await RenderAsync<PbsSyncPairDialog>(new Dictionary<string, object>
        {
            ["Overview"] = new PbsOverviewDto { Server = server, Datastores = [new PbsDatastoreDto { Name = "hdd" }] }, ["Config"] = new PbsConfigDto()
        });

        var first = dialog.Start("ShowAsync");
        await dialog.InvokeAsync("ShowAsync");
        slow.SetResult(ApiResponse<IReadOnlyList<DatacenterDto>>.Fail("X", "ancienne réponse"));
        await first;

        Assert.That(dialog.Field<ErrorDetail>("_Error"), Is.Null);
        Assert.That(dialog.Field<string>("_OtherId"), Is.EqualTo("pbs9"));
    }

    [Test]
    public async Task PbsRestore_WhenTakingItsPlaceIsNotAllowed_ShouldSendNothing()
    {
        const string archive = "nas:backup/vzdump-qemu-101.vma.zst";
        var options = new PbsRestoreOptionsDto
        {
            DatacenterId = "dc1", DatacenterName = "Labo", Storage = "nas", VolId = archive, NextVmId = 101, FirstFreeVmId = 101, BackupName = "web", Nodes = ["pve1"], CanCreate = false
        };
        _Api.GetFileRestoreOptionsAsync("dc1", "nas", archive, Arg.Any<CancellationToken>()).Returns(ApiResponse<PbsRestoreOptionsDto>.Ok(options));
        _Api.GetDatacenterAsync("dc1", Arg.Any<CancellationToken>()).Returns(ApiResponse<DatacenterDto>.Fail("X", "muet"));
        _Api.RestoreFileToNewAsync("dc1", Arg.Any<PbsRestoreRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<OperationResult>.Fail("X", "refus"));
        await using var dialog = await RenderAsync<PbsRestoreDialog>();
        await dialog.InvokeAsync("ShowFileAsync", new PbsSnapshotDto { BackupType = "vm", BackupId = "101" }, new PbsGroupDto { BackupType = "vm", BackupId = "101" },
            new PbsWriterDto { DatacenterId = "dc1", DatacenterName = "Labo", Storage = "nas", Datastore = "nas" }, archive, false);
        Assert.That(dialog.Field<PbsRestoreOptionsDto>("_Options"), Is.SameAs(options), "montage du test");

        await dialog.InvokeAsync("RestoreAsync");

        await _Api.DidNotReceive().RestoreFileToNewAsync(Arg.Any<string>(), Arg.Any<PbsRestoreRequest>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public void PruneListCsv_WhenATimeIsOutOfRange_ShouldKeepTheOtherRows()
    {
        var csv = PbsPruneListRules.Csv([new PbsPruneGroupDto { BackupType = "vm", BackupId = "101", Removed = [long.MaxValue] }, new PbsPruneGroupDto { BackupType = "vm", BackupId = "102", Removed = [1_700_000_000] }]);

        Assert.That(csv, Does.Contain("vm/101").And.Contain("vm/102"));
    }

    [Test]
    public async Task PbsSyncPair_WhileAnotherServerIsRead_ShouldKeepNoDatastoreOfTheFormerOne()
    {
        static DatacenterDto Pbs(string id) => new() { Id = id, Name = id, ApiUrl = $"https://{id}.test:8007", TokenId = "wilco@pbs!t" };
        var slow = Slow<PbsOverviewDto>();
        _Api.GetPbsServersAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<DatacenterDto>>.Ok([Pbs("pbs8"), Pbs("pbs9")]));
        _Api.GetPbsOverviewAsync("pbs8", Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<PbsOverviewDto>.Ok(new PbsOverviewDto { Server = Pbs("pbs8"), Datastores = [new PbsDatastoreDto { Name = "bande" }] }));
        _Api.GetPbsOverviewAsync("pbs9", Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(slow.Task);
        await using var dialog = await RenderAsync<PbsSyncPairDialog>(new Dictionary<string, object>
        {
            ["Overview"] = new PbsOverviewDto { Server = Pbs("pbs1"), Datastores = [new PbsDatastoreDto { Name = "hdd" }] }, ["Config"] = new PbsConfigDto()
        });
        await dialog.InvokeAsync("ShowAsync");
        Assert.That(dialog.Field<string>("_TargetStore"), Is.EqualTo("bande"), "montage du test");

        dialog.SetField("_OtherId", "pbs9");
        var reading = dialog.Start("LoadOtherAsync");

        Assert.That(dialog.Field<string>("_TargetStore"), Is.Empty);
        slow.SetResult(ApiResponse<PbsOverviewDto>.Fail("X", "muet"));
        await reading;
    }

    [Test]
    public async Task PbsRemote_WhenTheHostChangesDuringTheReading_ShouldNotKeepItsFingerprint()
    {
        var slow = Slow<PbsRemoteFingerprintDto>();
        _Api.GetPbsRemoteFingerprintAsync("pbs1", "a.test", Arg.Any<int?>(), Arg.Any<CancellationToken>()).Returns(slow.Task);
        var server = new DatacenterDto { Id = "pbs1", Name = "Sauvegardes", ApiUrl = "https://pbs.test:8007", TokenId = "wilco@pbs!t" };
        await using var dialog = await RenderAsync<PbsRemoteDialog>(new Dictionary<string, object> { ["Server"] = server, ["Config"] = new PbsConfigDto() });
        await dialog.InvokeAsync("ShowAsync");
        dialog.SetField("_Host", "a.test");
        var reading = dialog.Start("ReadFingerprintAsync");

        dialog.SetField("_Host", "b.test");
        await dialog.InvokeAsync("ForgetFingerprint");
        slow.SetResult(ApiResponse<PbsRemoteFingerprintDto>.Ok(new PbsRemoteFingerprintDto { Fingerprint = "AA:BB" }));
        await reading;

        Assert.That(dialog.Field<string>("_Fingerprint"), Is.Empty, "l'empreinte est celle de l'autre serveur");
    }

    [Test]
    public async Task PbsRestore_WhenAnotherBackupIsOpenedDuringTheSending_ShouldNotShowItsRefusalThere()
    {
        var sent = Slow<OperationResult>();
        _Api.GetFileRestoreOptionsAsync("dc1", "nas", Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(c => ApiResponse<PbsRestoreOptionsDto>.Ok(new PbsRestoreOptionsDto
        {
            DatacenterId = "dc1", DatacenterName = "Labo", Storage = "nas", VolId = c.ArgAt<string>(2), NextVmId = 200, FirstFreeVmId = 200, Nodes = ["pve1"], CanCreate = true
        }));
        _Api.RestoreFileToNewAsync("dc1", Arg.Any<PbsRestoreRequest>(), Arg.Any<CancellationToken>()).Returns(sent.Task);
        await using var dialog = await RenderAsync<PbsRestoreDialog>();
        Task Open(string id) => dialog.InvokeAsync("ShowFileAsync", new PbsSnapshotDto { BackupType = "vm", BackupId = id }, new PbsGroupDto { BackupType = "vm", BackupId = id },
            new PbsWriterDto { DatacenterId = "dc1", DatacenterName = "Labo", Storage = "nas", Datastore = "nas" }, $"nas:backup/{id}", false);
        await Open("101");
        var restore = dialog.Start("RestoreAsync");
        await _Api.Received(1).RestoreFileToNewAsync("dc1", Arg.Any<PbsRestoreRequest>(), Arg.Any<CancellationToken>());

        await Open("102");
        sent.SetResult(ApiResponse<OperationResult>.Fail("X", "refus de la première"));
        await restore;

        Assert.That(dialog.Field<ErrorDetail>("_ActionError"), Is.Null);
    }

    // ------------------------------------------------------------------ session of the person

    [Test]
    public async Task Access_WhenViewAsStartsDuringTheFirstReading_ShouldKeepTheRightsOfTheLastQuestion()
    {
        var slow = Slow<EffectiveAccessDto>();
        var api = Substitute.For<IProxmoxApiClient>();
        api.GetMyAccessAsync(Arg.Any<CancellationToken>()).Returns(slow.Task, Task.FromResult(ApiResponse<EffectiveAccessDto>.Ok(new EffectiveAccessDto { PrincipalId = "user:7" })));
        var access = new AccessState(api, new ViewAsState());

        var first = access.EnsureLoadedAsync();
        await access.ReloadAsync();
        slow.SetResult(ApiResponse<EffectiveAccessDto>.Ok(new EffectiveAccessDto { PrincipalId = "user:1" }));
        await first;

        Assert.That(access.Current?.PrincipalId, Is.EqualTo("user:7"));
    }

    // ------------------------------------------------------------------ SDN

    [Test]
    public async Task VnetIps_WhenAnotherVnetIsOpenedDuringAReservation_ShouldNotShowItsRefusalThere()
    {
        var sent = Slow<OperationResult>();
        _Api.GetSdnVnetIpsAsync("dc1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(c => ApiResponse<SdnVnetIpsDto>.Ok(new SdnVnetIpsDto { Vnet = c.ArgAt<string>(1), FirstFree = "10.0.0.10" }));
        _Api.ReserveSdnIpAsync("dc1", "vnet1", Arg.Any<SdnIpRequest>(), Arg.Any<CancellationToken>()).Returns(sent.Task);
        var parameters = On(_Labo);
        parameters["CanManage"] = true;
        await using var dialog = await RenderAsync<SdnVnetIpsDialog>(parameters);
        await dialog.InvokeAsync("ShowAsync", "vnet1");
        await dialog.InvokeAsync("SwitchToReserve");
        dialog.SetField("_Ready", true);
        var reservation = dialog.Start("SaveAsync");

        await dialog.InvokeAsync("ShowAsync", "vnet2");
        sent.SetResult(ApiResponse<OperationResult>.Fail("X", "adresse prise"));
        await reservation;

        Assert.That(dialog.Field<ErrorDetail>("_Error"), Is.Null, "le refus concerne l'autre VNet");
        Assert.That(dialog.Field<string>("_Vnet"), Is.EqualTo("vnet2"));
    }

    [Test]
    public async Task VnetIps_WhenGoingBackToTheList_ShouldAskTheConfirmationAgain()
    {
        _Api.GetSdnVnetIpsAsync("dc1", "vnet1", Arg.Any<CancellationToken>()).Returns(ApiResponse<SdnVnetIpsDto>.Ok(new SdnVnetIpsDto { Vnet = "vnet1" }));
        await using var dialog = await RenderAsync<SdnVnetIpsDialog>(On(_Labo));
        await dialog.InvokeAsync("ShowAsync", "vnet1");
        dialog.SetField("_Ready", true);

        await dialog.InvokeAsync("BackToList");

        Assert.That(dialog.Field<bool>("_Ready"), Is.False);
    }

    [Test]
    public async Task Sdn_WhenTwoReadingsCross_ShouldKeepTheLastOneAsked()
    {
        var slow = Slow<SdnPageDto>();
        var last = new SdnPageDto { Datacenter = _Labo, Ipams = ["dernier"] };
        _Api.GetSdnAsync("dc1", Arg.Any<CancellationToken>()).Returns(slow.Task, Task.FromResult(ApiResponse<SdnPageDto>.Ok(last)));
        _Api.GetGuestVnetsAsync("dc1", Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<GuestVnetsDto>>.Fail("X", "muet"));
        await using var page = await RenderAsync<SdnPage>(new Dictionary<string, object> { ["Id"] = "dc1" });

        var first = page.Start("RefreshAsync");
        await page.InvokeAsync("RefreshAsync");
        slow.SetResult(ApiResponse<SdnPageDto>.Ok(new SdnPageDto { Datacenter = _Labo, Ipams = ["ancien"] }));
        await first;

        Assert.That(page.Field<SdnPageDto>("_Page"), Is.SameAs(last));
    }

    [Test]
    public async Task FirewallProfile_WhenTheDatacentersCannotBeRead_ShouldNotUpdateItsTargets()
    {
        var target = new FirewallProfileTarget { Kind = FirewallTargetKind.Datacenter, DatacenterId = "dc1" };
        _Api.GetFirewallProfileApplicationsAsync("web", Arg.Any<IReadOnlyCollection<string>?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<IReadOnlyList<FirewallProfileApplicationDto>>.Ok([new FirewallProfileApplicationDto { Target = target, ProfileKey = "web" }]));
        _Api.GetDatacentersAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<DatacenterDto>>.Fail("X", "muet"));
        _Api.UpdateFirewallProfileAsync("web", Arg.Any<FirewallProfileRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<FirewallProfileSaveDto>.Fail("X", "refus"));
        await using var dialog = await RenderAsync<FirewallProfileEditorDialog>();
        await dialog.InvokeAsync("ShowAsync", new FirewallProfileDto
        {
            Key = "web", Name = "Web", TargetCount = 1, Rules = [new FirewallProfileRuleDto { Type = "in", Action = "ACCEPT", Proto = "tcp", Dport = "443" }]
        });

        await dialog.InvokeAsync("SaveAsync");

        await _Api.DidNotReceive().UpdateFirewallProfileAsync(Arg.Any<string>(), Arg.Any<FirewallProfileRequest>(), Arg.Any<CancellationToken>());
    }

    // ------------------------------------------------------------------ health

    private void StubMigrations(TaskCompletionSource<ApiResponse<MigrationRerunPlanDto>> slow)
    {
        var task = new FailedMigrationDto("UPID:1", 101, "vm101", "pve1", DateTimeOffset.UtcNow, "erreur");
        _Api.GetFailedMigrationsAsync("dc1", Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<FailedMigrationDto>>.Ok([task]));
        _Api.GetMigrationRerunPlanAsync("dc1", "UPID:1", null, Arg.Any<CancellationToken>())
            .Returns(ApiResponse<MigrationRerunPlanDto>.Ok(new MigrationRerunPlanDto(task, [], "pve2", true, false, ["pve2", "pve3"], [], false, "pve1")));
        _Api.GetMigrationRerunPlanAsync("dc1", "UPID:1", "pve3", Arg.Any<CancellationToken>()).Returns(slow.Task);
        _Api.RerunMigrationAsync("dc1", Arg.Any<MigrationRerunRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<OperationResult>.Fail("X", "refus"));
    }

    [Test]
    public async Task MigrationRerun_WhenTheNodeJustChosenIsStillBeingChecked_ShouldNotStartTowardsTheFormerOne()
    {
        var slow = Slow<MigrationRerunPlanDto>();
        StubMigrations(slow);
        await using var dialog = await RenderAsync<HealthMigrationDialog>();
        await dialog.InvokeAsync("ShowAsync", "dc1", null);
        dialog.SetField("_Ready", true);

        var choice = dialog.Start("ChangeTargetAsync", "pve3");
        await dialog.InvokeAsync("RunAsync");

        await _Api.DidNotReceive().RerunMigrationAsync(Arg.Any<string>(), Arg.Any<MigrationRerunRequest>(), Arg.Any<CancellationToken>());
        slow.SetResult(ApiResponse<MigrationRerunPlanDto>.Fail("X", "muet"));
        await choice;
    }

    [Test]
    public async Task HealthIgnore_WhenAnotherAlertIsOpenedDuringTheSending_ShouldNotFreeNorBlameItsWindow()
    {
        var sent = Slow<HealthDecisionDto>();
        _Api.IgnoreHealthAlertAsync(Arg.Any<HealthIgnoreRequest>(), Arg.Any<CancellationToken>()).Returns(sent.Task);
        await using var dialog = await RenderAsync<HealthIgnoreDialog>();
        await dialog.InvokeAsync("ShowAsync", new HealthFindingDto { Category = "RAM", Title = "Première", Check = "ram", Key = "k1" });
        dialog.SetField("_Comment", "vu");
        var first = dialog.Start("SubmitAsync");

        await dialog.InvokeAsync("ShowAsync", new HealthFindingDto { Category = "RAM", Title = "Seconde", Check = "ram", Key = "k2" });
        sent.SetResult(ApiResponse<HealthDecisionDto>.Fail("X", "refus de la première"));
        await first;

        await _Api.Received(1).IgnoreHealthAlertAsync(Arg.Any<HealthIgnoreRequest>(), Arg.Any<CancellationToken>());
        Assert.That(dialog.Field<ErrorDetail>("_Error"), Is.Null);
    }

    [Test]
    public async Task HealthFix_WhenTheNewDiagnosisCannotBeRead_ShouldNotStartTheFormerOne()
    {
        _Api.ApplyHealthFixAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<OperationResult>.Fail("X", "refus"));
        await using var dialog = await RenderAsync<HealthFixDialog>();
        dialog.SetField("_TargetId", "dc1");
        dialog.SetField("_Fix", new HealthFixDto { Check = "ntp", Cause = "Horloge décalée", Gesture = "Relancer chrony" });
        dialog.SetField("_Error", "lecture impossible");

        await dialog.InvokeAsync("RunAsync");

        await _Api.DidNotReceive().ApplyHealthFixAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task HealthRam_WhenTheNumberIsTooLargeForASize_ShouldRefuseIt()
    {
        await using var dialog = await RenderAsync<HealthRamDialog>();
        var values = dialog.Field<Dictionary<int, string>>("_Values")!;
        (values[1], values[2]) = ("9999999999999", "4");

        Assert.Multiple(() =>
        {
            Assert.That(dialog.Call("Gb", 1), Is.Null);
            Assert.That(dialog.Call("Gb", 2), Is.EqualTo(4L));
        });
    }

    [Test]
    public async Task RamReclaim_WhenAnotherDatacenterIsChosenDuringTheStart_ShouldNotFollowTheJobThere()
    {
        var sent = Slow<JobDto>();
        _Api.ApplyRamReclaimAsync("dc1", Arg.Any<RamReclaimRequest>(), Arg.Any<CancellationToken>()).Returns(sent.Task);
        _Api.GetRamReclaimProgressAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<RamReclaimProgressDto>.Fail("X", "inconnue ici"));
        await using var panel = await RenderAsync<RamReclaimPanel>();
        panel.SetField("_DcId", "dc1");
        panel.SetField("_AnalysedDc", "dc1");
        var launch = panel.Start("ApplyAsync", (IReadOnlyList<int>)[101]);
        await _Api.Received(1).ApplyRamReclaimAsync("dc1", Arg.Any<RamReclaimRequest>(), Arg.Any<CancellationToken>());

        panel.SetField("_DcId", "dc2");
        sent.SetResult(ApiResponse<JobDto>.Ok(new JobDto { Id = "j1", Tool = "ram", Title = "RAM", DatacenterId = "dc1", DatacenterName = "Labo", RequestedBy = "alice" }));
        await launch;

        Assert.That(panel.Field<JobDto>("_Job"), Is.Null);
    }

    [Test]
    public void AppTemplateParameter_WhenItIsNoLongerASecret_ShouldForgetItsValue()
    {
        var type = typeof(AppTemplatesPage).GetNestedType("ParameterRow", BindingFlags.NonPublic)!;
        var row = Activator.CreateInstance(type)!;
        void Set(string name, object value) => type.GetProperty(name)!.SetValue(row, value);
        Set("Type", AppParameterType.Secret);
        Set("Value", "secret-saisi");

        Set("Type", AppParameterType.Text);

        Assert.That(type.GetProperty("Value")!.GetValue(row), Is.EqualTo(""), "il deviendrait la valeur par défaut, en clair");
    }

    // ------------------------------------------------------------------ datacenter

    [Test]
    public async Task NodeTuning_WhenAnotherDatacenterIsChosen_ShouldNotKeepTheRowsOfTheFormerOneUnderItsName()
    {
        var slow = Slow<NodeTuningListDto>();
        var first = new DatacenterDto { Id = "dc1", Name = "Labo", ApiUrl = "https://a.test:8006", TokenId = "wilco@pve!t", Protection = DatacenterProtection.Test };
        var second = first with { Id = "dc2", Name = "Prod" };
        _Api.GetNodeTuningAsync("dc1", Arg.Any<CancellationToken>()).Returns(ApiResponse<NodeTuningListDto>.Ok(new NodeTuningListDto
        {
            EndpointId = "dc1", EndpointName = "Labo", DefaultGovernor = "powersave", Nodes = [new NodeTuningDto { Node = "pve1", Label = "pve1", WantedGovernor = "powersave" }]
        }));
        _Api.GetNodeTuningAsync("dc2", Arg.Any<CancellationToken>()).Returns(slow.Task);
        Dictionary<string, object> Shown(DatacenterDto datacenter) => new()
        {
            ["Tool"] = ToolCatalog.Find(ToolIds.CpuGovernor)!, ["Datacenters"] = (IReadOnlyList<DatacenterDto>)[first, second], ["Datacenter"] = datacenter, ["SelectedId"] = datacenter.Id
        };
        await using var panel = await RenderAsync<NodeTuningPanel>(Shown(first));
        Assert.That(panel.Field<NodeTuningListDto>("_List")?.EndpointId, Is.EqualTo("dc1"), "montage du test");

        await panel.SetParametersAsync(Shown(second));

        Assert.That(panel.Field<NodeTuningListDto>("_List"), Is.Null);
        slow.SetResult(ApiResponse<NodeTuningListDto>.Fail("X", "muet"));
    }

    [Test]
    public async Task ClusterPower_WhenTheShutdownIsRefusedOrTheTargetIsNotReady_ShouldSendNothing()
    {
        _Api.ShutdownClusterAsync("dc1", Arg.Any<CancellationToken>()).Returns(ApiResponse<JobDto>.Fail("X", "refus"));
        await using var dialog = await RenderAsync<ClusterPowerDialog>(On(_Labo));
        dialog.SetField("_State", new ClusterPowerDto { Datacenter = _Labo, Reachable = true, ShutdownBlocked = "une VM HA" });
        dialog.SetField("_Ready", true);
        await dialog.InvokeAsync("RunAsync");
        dialog.SetField("_State", new ClusterPowerDto { Datacenter = _Labo, Reachable = true });
        dialog.SetField("_Ready", false);
        await dialog.InvokeAsync("RunAsync");
        await _Api.DidNotReceive().ShutdownClusterAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());

        dialog.SetField("_Ready", true);
        await dialog.InvokeAsync("RunAsync");
        await _Api.Received(1).ShutdownClusterAsync("dc1", Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task CorosyncLink_WhenAnotherLinkIsOpenedDuringTheSending_ShouldNotShowItsJobThere()
    {
        var sent = Slow<JobDto>();
        _Api.GetCorosyncLinksAsync("dc1", Arg.Any<CancellationToken>()).Returns(ApiResponse<CorosyncLinksDto>.Ok(new CorosyncLinksDto
        {
            ClusterName = "labo", Links = [new CorosyncLinkDto { Number = 0 }, new CorosyncLinkDto { Number = 1 }, new CorosyncLinkDto { Number = 2 }]
        }));
        _Api.RemoveCorosyncLinkAsync("dc1", Arg.Any<CorosyncLinkRemoveRequest>(), Arg.Any<CancellationToken>()).Returns(sent.Task);
        await using var dialog = await RenderAsync<CorosyncLinkDialog>(On(_Labo));
        await dialog.InvokeAsync("ShowAsync", 1, true);
        var removal = dialog.Start("RunAsync");

        await dialog.InvokeAsync("ShowAsync", 2, true);
        sent.SetResult(ApiResponse<JobDto>.Ok(new JobDto { Id = "j1", Tool = "corosync", Title = "Lien 1", DatacenterId = "dc1", DatacenterName = "Labo", RequestedBy = "alice" }));
        await removal;

        Assert.That(dialog.Field<JobDto>("_Job"), Is.Null);
    }

    [Test]
    public async Task ClusterOptions_WhenAnotherDatacenterIsShownDuringTheReading_ShouldNotShowTheFormerOnes()
    {
        var slow = Slow<ClusterOptionsDto>();
        var mine = new ClusterOptionsDto { Networks = ["dc2"] };
        _Api.GetClusterOptionsAsync("dc1", Arg.Any<CancellationToken>()).Returns(slow.Task);
        _Api.GetClusterOptionsAsync("dc2", Arg.Any<CancellationToken>()).Returns(ApiResponse<ClusterOptionsDto>.Ok(mine));
        await using var card = await RenderAsync<DatacenterOptions>(On(_Other));
        await card.SetParametersAsync(On(_Labo));

        await card.SetParametersAsync(On(_Other));
        slow.SetResult(ApiResponse<ClusterOptionsDto>.Ok(new ClusterOptionsDto { Networks = ["dc1"] }));
        await card.RenderAsync();

        Assert.That(card.Field<ClusterOptionsDto>("_Options"), Is.SameAs(mine));
    }

    private static Dictionary<string, object> OverviewOf(string id) => new()
    {
        ["Overview"] = new DatacenterOverviewDto
        {
            Datacenter = new DatacenterDto { Id = id, Name = id, ApiUrl = "https://a.test:8006", TokenId = "wilco@pve!t" }, Health = new DatacenterHealth { Datacenter = new DatacenterRef(id, id, DatacenterProtection.Test) }
        }
    };

    [Test]
    public async Task HardwareMappings_WhenAnotherDatacenterIsShown_ShouldReadItsOwn()
    {
        _Api.GetHardwareMappingsAsync("dc1", Arg.Any<CancellationToken>())
            .Returns(ApiResponse<HardwareMappingsDto>.Ok(new HardwareMappingsDto { Mappings = [new HardwareMappingDto { Name = "gpu-dc1", Type = "pci" }] }));
        _Api.GetHardwareMappingsAsync("dc2", Arg.Any<CancellationToken>())
            .Returns(ApiResponse<HardwareMappingsDto>.Ok(new HardwareMappingsDto { Mappings = [new HardwareMappingDto { Name = "gpu-dc2", Type = "pci" }] }));
        await using var tab = await RenderAsync<DatacenterMappingsTab>(OverviewOf("dc1"));

        await tab.SetParametersAsync(OverviewOf("dc2"));

        Assert.That(tab.Html, Does.Contain("gpu-dc2").And.Not.Contain("gpu-dc1"));
    }

    [Test]
    public async Task Identities_WhenAnotherDatacenterIsShownDuringAPass_ShouldNotShowItsAccounts()
    {
        var run = Slow<IdentitiesDto>();
        var other = new IdentitiesDto { DatacenterName = "Prod" };
        _Api.GetIdentitiesAsync("dc1", Arg.Any<CancellationToken>()).Returns(ApiResponse<IdentitiesDto>.Ok(new IdentitiesDto { DatacenterName = "Labo" }));
        _Api.GetIdentitiesAsync("dc2", Arg.Any<CancellationToken>()).Returns(ApiResponse<IdentitiesDto>.Ok(other));
        _Api.RunIdentitiesAsync("dc1", Arg.Any<CancellationToken>()).Returns(run.Task);
        await using var block = await RenderAsync<DatacenterIdentities>(On(_Labo));
        var pass = block.Start("RunAsync");

        await block.SetParametersAsync(On(_Other));
        run.SetResult(ApiResponse<IdentitiesDto>.Ok(new IdentitiesDto { DatacenterName = "Labo" }));
        await pass;

        Assert.That(block.Field<IdentitiesDto>("_Data"), Is.SameAs(other));
    }

    [Test]
    public async Task IdentitiesToken_WhenTheTargetIsNotConfirmed_ShouldSendNothing()
    {
        _Api.SetIdentitiesTokenAsync("dc1", Arg.Any<IdentityTokenRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<IdentitiesDto>.Fail("X", "refus"));
        await using var dialog = await RenderAsync<IdentitiesTokenDialog>(On(_Labo));
        dialog.SetField("_Secret", "secret");
        dialog.SetField("_Ready", false);

        await dialog.InvokeAsync("SaveAsync");

        await _Api.DidNotReceive().SetIdentitiesTokenAsync(Arg.Any<string>(), Arg.Any<IdentityTokenRequest>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task ManagementCard_WhenTheAddressChangesAfterATest_ShouldForgetItsResult()
    {
        await using var step = await RenderAsync<NodeHardwareStep>(new Dictionary<string, object> { ["Datacenter"] = _Labo, ["Node"] = "pve1", ["Ready"] = true });
        var answer = Slow<ManagementCardTestDto>();
        _Api.TestManagementCardAsync("dc1", "pve1", Arg.Any<ManagementCardRequest>(), Arg.Any<CancellationToken>()).Returns(answer.Task);
        step.SetField("_Editing", true);
        step.SetField("_Address", "10.0.0.5");
        step.SetField("_Username", "wilco");
        step.SetField("_Password", "secret-carte");
        var test = step.Start("TestAsync");

        step.SetField("_Address", "10.0.0.6");
        answer.SetResult(ApiResponse<ManagementCardTestDto>.Ok(new ManagementCardTestDto { Ok = true }));
        await test;

        await _Api.Received(1).TestManagementCardAsync("dc1", "pve1", Arg.Any<ManagementCardRequest>(), Arg.Any<CancellationToken>());
        Assert.That(step.Field<ManagementCardTestDto>("_Test"), Is.Null, "la carte testée n'est plus celle saisie");
    }

    [Test]
    public async Task CephOsd_WhenTheSameOsdIsOpenedForAnotherAction_ShouldKeepTheLastReading()
    {
        var slow = Slow<CephOsdActionInfoDto>();
        var last = new CephOsdActionInfoDto { OsdId = 3, Node = "pve1", StopReasons = ["dernière"] };
        _Api.GetCephOsdActionAsync("dc1", 3, Arg.Any<CancellationToken>()).Returns(slow.Task, Task.FromResult(ApiResponse<CephOsdActionInfoDto>.Ok(last)));
        await using var dialog = await RenderAsync<CephOsdActionDialog>(On(_Labo));
        var osd = new CephOsdDto { Id = 3, Name = "osd.3" };

        var first = dialog.Start("ShowAsync", osd, CephOsdAction.Restart);
        await dialog.InvokeAsync("ShowAsync", osd, CephOsdAction.Stop);
        slow.SetResult(ApiResponse<CephOsdActionInfoDto>.Ok(new CephOsdActionInfoDto { OsdId = 3, Node = "pve1" }));
        await first;

        Assert.That(dialog.Field<CephOsdActionInfoDto>("_Info"), Is.SameAs(last));
    }

    // ------------------------------------------------------------------ reports, reverse proxy, integrations

    [Test]
    public async Task ReportHistory_WhenAnotherReportIsOpenedDuringTheReading_ShouldShowItsOwnRuns()
    {
        var slow = Slow<IReadOnlyList<ReportRunDto>>();
        IReadOnlyList<ReportRunDto> mine = [new ReportRunDto { Id = 2 }];
        _Api.GetReportRunsAsync(Arg.Any<ReportHistoryKind>(), Arg.Any<CancellationToken>()).Returns(slow.Task, Task.FromResult(ApiResponse<IReadOnlyList<ReportRunDto>>.Ok(mine)));
        await using var dialog = await RenderAsync<ReportHistoryDialog>();
        var kinds = Enum.GetValues<ReportHistoryKind>();

        var first = dialog.Start("ShowAsync", kinds[0], "Premier");
        await dialog.InvokeAsync("ShowAsync", kinds[1], "Second");
        slow.SetResult(ApiResponse<IReadOnlyList<ReportRunDto>>.Ok([new ReportRunDto { Id = 1 }]));
        await first;

        Assert.That(dialog.Field<IReadOnlyList<ReportRunDto>>("_Runs"), Is.SameAs(mine));
    }

    [Test]
    public async Task ProxyLevel_WhenAnotherProxyIsOpenedDuringTheReading_ShouldNotBeShownUnderIt()
    {
        var slow = Slow<ReverseProxyEditOptionsDto>();
        _Api.GetReverseProxySiteOptionsAsync("a", null, Arg.Any<CancellationToken>()).Returns(slow.Task);
        _Api.GetReverseProxySiteOptionsAsync("b", null, Arg.Any<CancellationToken>()).Returns(ApiResponse<ReverseProxyEditOptionsDto>.Ok(new ReverseProxyEditOptionsDto { Writable = false }));
        static ReverseProxyReadingDto Reading(string id) => new() { Proxy = new ReverseProxyDto { Id = id, Name = id, Address = "https://proxy.test" } };
        await using var dialog = await RenderAsync<ReverseProxyConnectDialog>(new Dictionary<string, object> { ["CanRead"] = true, ["CanWrite"] = true });

        var first = dialog.Start("ShowAsync", Reading("a"));
        await dialog.InvokeAsync("ShowAsync", Reading("b"));
        slow.SetResult(ApiResponse<ReverseProxyEditOptionsDto>.Ok(new ReverseProxyEditOptionsDto { Writable = true }));
        await first;

        Assert.That(dialog.Field<bool?>("_Writes"), Is.False, "« Retirer l'écriture » serait proposé pour le mauvais proxy");
    }

    [Test]
    public async Task WallLink_WhenTheWindowClosesDuringTheCreation_ShouldNotKeepTheToken()
    {
        var created = Slow<WallLinkCreatedDto>();
        _Api.GetWallLinksAsync("mur", Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<WallLinkDto>>.Ok([]));
        _Api.CreateWallLinkAsync("mur", Arg.Any<WallLinkCreateRequest>(), Arg.Any<CancellationToken>()).Returns(created.Task);
        await using var dialog = await RenderAsync<WallShareDialog>(new Dictionary<string, object> { ["Wall"] = new WallDto(1, "mur", "Mur", true, null, false, [], DateTimeOffset.UtcNow) });
        await dialog.InvokeAsync("ShowAsync");
        var creation = dialog.Start("CreateAsync");

        await dialog.InvokeOnAsync(dialog.Field<object>("_Dialog")!, "HandleCloseAsync");
        created.SetResult(ApiResponse<WallLinkCreatedDto>.Ok(new WallLinkCreatedDto(new WallLinkDto(1, "", "", DateTimeOffset.UtcNow, "alice", DateTimeOffset.UtcNow, null), "jeton")));
        await creation;

        Assert.That(dialog.Field<WallLinkCreatedDto>("_Created"), Is.Null);
    }

    [Test]
    public async Task ReportFirewall_WhenAnotherOneIsOpenedDuringASave_ShouldNotTakeItsPlace()
    {
        static NetworkFirewallDto Firewall(string id) => new() { Id = id, Name = id, GatewayIp = "10.0.0.1", Address = "https://10.0.0.1", HasSecret = true, Username = "wilco" };
        var saved = Slow<NetworkFirewallDto>();
        _Api.SaveNetworkFirewallAsync("a", Arg.Any<NetworkFirewallRequest>(), Arg.Any<CancellationToken>()).Returns(saved.Task);
        await using var dialog = await RenderAsync<ReseauFirewallDialog>();
        await dialog.InvokeAsync("ShowAsync", Firewall("a"), null, null);
        var saving = dialog.Start("SaveAsync");
        await _Api.Received(1).SaveNetworkFirewallAsync("a", Arg.Any<NetworkFirewallRequest>(), Arg.Any<CancellationToken>());

        await dialog.InvokeAsync("ShowAsync", Firewall("b"), null, null);
        saved.SetResult(ApiResponse<NetworkFirewallDto>.Ok(Firewall("a")));
        await saving;

        Assert.That(dialog.Field<NetworkFirewallDto>("_Existing")?.Id, Is.EqualTo("b"), "la suite s'enregistrerait sur l'autre pare-feu");
    }

    [Test]
    public async Task ReportVlan_WhenAnotherOneIsOpenedDuringASave_ShouldNotShowItsRefusalThere()
    {
        static NetworkVlanDto Vlan(int tag) => new() { DatacenterId = "dc1", Tag = tag, Name = $"VLAN {tag}", Color = "#336699", Firewall = "" };
        var saved = Slow<NetworkVlanSettingDto>();
        _Api.SaveNetworkVlanAsync("dc1", 10, Arg.Any<NetworkVlanRequest>(), Arg.Any<CancellationToken>()).Returns(saved.Task);
        await using var dialog = await RenderAsync<ReseauVlanDialog>();
        await dialog.InvokeAsync("ShowAsync", Vlan(10));
        var saving = dialog.Start("SaveAsync");
        await _Api.Received(1).SaveNetworkVlanAsync("dc1", 10, Arg.Any<NetworkVlanRequest>(), Arg.Any<CancellationToken>());

        await dialog.InvokeAsync("ShowAsync", Vlan(20));
        saved.SetResult(ApiResponse<NetworkVlanSettingDto>.Fail("X", "refus du premier"));
        await saving;

        Assert.That(dialog.Field<string>("_FormError"), Is.Null);
    }

    [Test]
    public async Task Acme_WhenAnotherNodeIsOpenedDuringTheSending_ShouldKeepItsWindowThenForgetItsKeys()
    {
        var sent = Slow<OperationResult>();
        _Api.ActivateAcmeAsync("dc1", "pve1", Arg.Any<AcmeActivationRequest>(), Arg.Any<CancellationToken>()).Returns(sent.Task);
        await using var dialog = await RenderAsync<AcmeActivateDialog>();
        await dialog.InvokeAsync("ShowAsync", _Labo, "pve1", false);
        var first = dialog.Start("ActivateAsync");
        await _Api.Received(1).ActivateAcmeAsync("dc1", "pve1", Arg.Any<AcmeActivationRequest>(), Arg.Any<CancellationToken>());

        await dialog.InvokeAsync("ShowAsync", _Labo, "pve2", false);
        dialog.SetField("_DnsData", "cle-dns");
        sent.SetResult(ApiResponse<OperationResult>.Ok(new OperationResult()));
        await first;
        var stays = dialog.Field<bool>("_Open");
        await dialog.InvokeOnAsync(dialog.Field<object>("_Dialog")!, "HandleCloseAsync");

        Assert.Multiple(() =>
        {
            Assert.That(stays, Is.True, "la fenêtre du second nœud reste ouverte");
            Assert.That(dialog.Field<string>("_DnsData"), Is.Empty, "les clés du DNS partent avec la fenêtre");
        });
    }

    [Test]
    public async Task Webhook_WhenAnotherOneIsOpenedDuringATest_ShouldNotShowItsResultThere()
    {
        var answer = Slow<IntegrationTestResult>();
        _Api.TestWebhookAsync("w1", Arg.Any<WebhookRequest>(), Arg.Any<CancellationToken>()).Returns(answer.Task);
        await using var dialog = await RenderAsync<WebhookDialog>();
        await dialog.InvokeAsync("ShowAsync", new WebhookDto { Id = "w1", Name = "Un", Host = "a.test" });
        var test = dialog.Start("TestAsync");
        await _Api.Received(1).TestWebhookAsync("w1", Arg.Any<WebhookRequest>(), Arg.Any<CancellationToken>());

        await dialog.InvokeAsync("ShowAsync", new WebhookDto { Id = "w2", Name = "Deux", Host = "b.test" });
        answer.SetResult(ApiResponse<IntegrationTestResult>.Ok(new IntegrationTestResult { Success = true, Message = "reçu" }));
        await test;

        Assert.That(dialog.Field<IntegrationTestResult>("_Result"), Is.Null);
    }

    [Test]
    public async Task NodeSshKey_WhenCreatedWithADoubleClick_ShouldBeCreatedOnce()
    {
        var created = Slow<NodeSshStatusDto>();
        _Api.GetNodeSshAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<NodeSshStatusDto>.Ok(new NodeSshStatusDto()));
        _Api.CreateNodeSshKeyAsync(Arg.Any<CancellationToken>()).Returns(created.Task);
        await using var card = await RenderAsync<NodeSshCard>();

        var first = card.Start("CreateAsync");
        await card.InvokeAsync("StateHasChanged");
        var second = card.Start("CreateAsync");
        created.SetResult(ApiResponse<NodeSshStatusDto>.Fail("X", "refus"));
        await Task.WhenAll(first, second);

        await _Api.Received(1).CreateNodeSshKeyAsync(Arg.Any<CancellationToken>());
    }

    // ------------------------------------------------------------------ clients

    [Test]
    public async Task ClientRun_WhenAnotherClientHasATaskOfTheSameNumber_ShouldReadItsOwn()
    {
        static ClientRunDetailDto Run(string code) => new() { Run = new ClientRunDto { Id = 7, ClientCode = code, ClientName = code, Status = SemaphoreTaskStatus.Success } };
        _Api.GetClientRunAsync("a", 7, Arg.Any<CancellationToken>()).Returns(ApiResponse<ClientRunDetailDto>.Ok(Run("a")));
        _Api.GetClientRunAsync("b", 7, Arg.Any<CancellationToken>()).Returns(ApiResponse<ClientRunDetailDto>.Ok(Run("b")));
        Dictionary<string, object> Of(string code) => new() { ["Code"] = code, ["RunId"] = 7L, ["Datacenter"] = _Labo };
        await using var panel = await RenderAsync<ClientRunPanel>(Of("a"));

        await panel.SetParametersAsync(Of("b"));

        await _Api.Received(1).GetClientRunAsync("b", 7, Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task PartnerAttach_WhenAnotherPartnerIsOpenedDuringTheReading_ShouldKeepItsClients()
    {
        var slow = Slow<IReadOnlyList<ClientDto>>();
        static ClientDto Client(string code) => new() { Code = code, Name = code, DatacenterId = "dc1", Pool = code };
        _Api.GetClientRegistryAsync(Arg.Any<CancellationToken>()).Returns(slow.Task, Task.FromResult(ApiResponse<IReadOnlyList<ClientDto>>.Ok([Client("a"), Client("b")])));
        _Api.GetPartnersAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<PartnerDto>>.Ok([]));
        await using var dialog = await RenderAsync<PartnerAttachDialog>();

        var first = dialog.Start("ShowAsync", new PartnerDto { Code = "p1", Name = "Un" });
        await dialog.InvokeAsync("ShowAsync", new PartnerDto { Code = "p2", Name = "Deux", Clients = ["a"] });
        slow.SetResult(ApiResponse<IReadOnlyList<ClientDto>>.Ok([Client("a"), Client("b")]));
        await first;

        Assert.That(dialog.Field<IReadOnlyList<SelectOption<string>>>("_Options")!.Select(o => o.Value), Is.EqualTo(new[] { "b" }), "« a » est déjà à ce partenaire");
    }

    [Test]
    public async Task LaboPassword_WhenAnotherEnvironmentIsShownDuringTheReading_ShouldNotBeKept()
    {
        var slow = Slow<LaboCredentialsDto>();
        _Api.GetLaboCredentialsAsync("a", 101, Arg.Any<CancellationToken>()).Returns(slow.Task);
        await using var page = await RenderAsync<LaboEnvironment>(new Dictionary<string, object> { ["Id"] = "a" });
        var asked = page.Start("ToggleCredentialsAsync", new LaboVmDto { VmId = 101, Name = "vm" });

        await page.SetParametersAsync(new Dictionary<string, object> { ["Id"] = "b" });
        slow.SetResult(ApiResponse<LaboCredentialsDto>.Ok(new LaboCredentialsDto { User = "labo", Password = "secret" }));
        await asked;

        Assert.That(page.Field<Dictionary<int, LaboCredentialsDto>>("_Credentials"), Is.Empty);
    }

    // ------------------------------------------------------------------ rights

    [Test]
    public async Task KeyPerimeter_WhenItsGroupsAreNotDescribed_ShouldNotSayEverywhere()
    {
        await using var chips = await RenderAsync<ApiTokenPerimeterChips>(new Dictionary<string, object> { ["Token"] = new ApiTokenDto { Name = "ci", Perimeter = ["g-labo"] } });

        Assert.That(chips.Html, Does.Contain("g-labo").And.Not.Contain("Partout"));
    }

    [Test]
    public async Task LinkedGroupChange_WhenTheGroupHasSeveralRoles_ShouldNameThemAll()
    {
        var group = new LinkedGroupDto
        {
            GroupId = "1", Name = "Support", Key = "support",
            Assignments = [new AssignmentDto { Id = 1, PrincipalId = "1", Profile = "it", ScopeLabel = "Labo" }, new AssignmentDto { Id = 2, PrincipalId = "1", Profile = "devops", ScopeLabel = "Prod" }]
        };
        await using var dialog = await RenderAsync<LinkedGroupChangeDialog>();

        await dialog.InvokeAsync("OpenAsync", new LinkedGroupChangeDialog.LinkedGroupChange(group, false, "it", "Labo", ScopeType.Datacenter, "lecture", "Labo", new LinkGroupRequest()));

        Assert.That(dialog.Html, Does.Contain("Labo").And.Contain("Prod"), "l'enregistrement remplace tous les rôles du groupe");
    }

    [Test]
    public async Task Account_WhenTurnedOnAfterAChangeElsewhere_ShouldNotPutTheFormerAddressBack()
    {
        UserUpsertRequest? sent = null;
        static UserDto Nina(string mail) => new() { Id = "7", Login = "nina", DisplayName = "Nina", Email = mail, Enabled = false };
        _Api.GetUsersAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<UserDto>>.Ok([Nina("nouvelle@example.com")]));
        _Api.UpdateUserAsync("7", Arg.Do<UserUpsertRequest>(r => sent = r), Arg.Any<CancellationToken>()).Returns(ApiResponse<UserDto>.Fail("X", "refus"));
        await using var page = await RenderAsync<RightsPage>();

        await page.InvokeAsync("ToggleEnabledAsync", Nina("ancienne@example.com"));

        Assert.Multiple(() =>
        {
            Assert.That(sent?.Email, Is.EqualTo("nouvelle@example.com"));
            Assert.That(sent?.Enabled, Is.True);
        });
    }

    [Test]
    public async Task ObjectGroup_WhenTheReviewAppearsUnderADoubleClick_ShouldNotSaveYet()
    {
        _Api.UpdateObjectGroupAsync("g1", Arg.Any<ObjectGroupUpsertRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<ObjectGroupDto>.Fail("X", "refus"));
        await using var dialog = await RenderAsync<ObjectGroupEditor>();
        dialog.SetField("_Id", "g1");
        dialog.SetField("_Name", "Labo");
        dialog.SetField("_Review", new ObjectGroupChangeDto());

        await dialog.InvokeAsync("SaveAsync", new MouseEventArgs { Detail = 2 });
        await _Api.DidNotReceive().UpdateObjectGroupAsync(Arg.Any<string>(), Arg.Any<ObjectGroupUpsertRequest>(), Arg.Any<CancellationToken>());

        await dialog.InvokeAsync("SaveAsync", new MouseEventArgs { Detail = 1 });
        await _Api.Received(1).UpdateObjectGroupAsync("g1", Arg.Any<ObjectGroupUpsertRequest>(), Arg.Any<CancellationToken>());
    }

    // ------------------------------------------------------------------ settings, configuration, trash

    [Test]
    public async Task SignInProvider_WhenItsClientChanges_ShouldNotSayTheSecretIsKept()
    {
        var provider = new SignInProviderDto { Id = "1", Kind = SignInProviderKind.Entra, ButtonName = "Microsoft", Tenant = "example.com", ClientId = "app-1", HasSecret = true };
        await using var dialog = await RenderAsync<SignInProviderDialog>();
        await dialog.InvokeAsync("EditAsync", provider);
        Assert.That(dialog.Html, Does.Contain("Secret enregistré"), "montage du test");

        dialog.SetField("_ClientId", "app-2");
        await dialog.RenderAsync();

        Assert.That(dialog.Html, Does.Not.Contain("Secret enregistré"));
    }

    [Test]
    public async Task Providers_WhenTurnedOff_ShouldStayOffWhenSavedAgain()
    {
        SignInProviderRequest? provider = null;
        DirectorySettingsRequest? directory = null;
        _Api.UpdateSignInProviderAsync("1", Arg.Do<SignInProviderRequest>(r => provider = r), Arg.Any<CancellationToken>()).Returns(ApiResponse<SignInProviderDto>.Fail("X", "refus"));
        _Api.SetDirectoryAsync(Arg.Do<DirectorySettingsRequest>(r => directory = r), Arg.Any<CancellationToken>()).Returns(ApiResponse<DirectorySettingsDto>.Fail("X", "refus"));
        await using var entra = await RenderAsync<SignInProviderDialog>();
        await using var ldap = await RenderAsync<DirectoryDialog>();

        await entra.InvokeAsync("EditAsync", new SignInProviderDto { Id = "1", Kind = SignInProviderKind.Entra, Tenant = "example.com", ClientId = "app-1", HasSecret = true, Enabled = false });
        await entra.InvokeAsync("SaveAsync");
        await ldap.InvokeAsync("OpenAsync", new DirectorySettingsDto { Configured = true, Enabled = false, Server = "ldaps://dc.test", BindUser = "svc", HasPassword = true, BaseDn = "DC=test" });
        await ldap.InvokeAsync("SaveAsync");

        Assert.Multiple(() =>
        {
            Assert.That(provider?.Enabled, Is.False);
            Assert.That(directory?.Enabled, Is.False);
        });
    }

    [Test]
    public async Task Directory_WhenRemovedWithADoubleClickOnTheConfirmation_ShouldBeRemovedOnce()
    {
        var removed = Slow<bool>();
        _Api.DeleteDirectoryAsync(Arg.Any<CancellationToken>()).Returns(removed.Task);
        await using var dialog = await RenderAsync<DirectoryDialog>();
        await dialog.InvokeAsync("DeleteAsync");

        var first = dialog.Start("DeleteAsync");
        await dialog.InvokeAsync("DeleteAsync");
        var third = dialog.Start("DeleteAsync");
        removed.SetResult(ApiResponse<bool>.Fail("X", "refus"));
        await Task.WhenAll(first, third);

        await _Api.Received(1).DeleteDirectoryAsync(Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task ConfigurationExport_WhenTheWindowCloses_ShouldForgetThePassword()
    {
        await using var dialog = await RenderAsync<ConfigurationExportDialog>();
        dialog.SetField("_Password", "secret-export");
        dialog.SetField("_Confirm", "secret-export");

        var window = dialog.Field<object>("_Dialog")!;
        await dialog.InvokeOnAsync(window, "ShowAsync");
        await dialog.InvokeOnAsync(window, "HandleCloseAsync");

        Assert.That(dialog.Field<string>("_Password") + dialog.Field<string>("_Confirm"), Is.Empty);
    }

    [Test]
    public async Task ConfigurationImport_WhenThePartsChangeDuringACheck_ShouldKeepTheLastReport()
    {
        var slow = Slow<ConfigurationImportReportDto>();
        var last = new ConfigurationImportReportDto { AppVersion = "1.0", VerificationToken = "dernier" };
        _Api.VerifyConfigurationAsync(Arg.Any<ConfigurationImportRequest>(), Arg.Any<CancellationToken>()).Returns(slow.Task, Task.FromResult(ApiResponse<ConfigurationImportReportDto>.Ok(last)));
        await using var dialog = await RenderAsync<ConfigurationImportDialog>();
        dialog.SetField("_Content", "AAAA");

        var first = dialog.Start("VerifyAsync");
        await dialog.InvokeAsync("VerifyAsync");
        slow.SetResult(ApiResponse<ConfigurationImportReportDto>.Ok(new ConfigurationImportReportDto { AppVersion = "1.0", VerificationToken = "ancien" }));
        await first;

        Assert.That(dialog.Field<ConfigurationImportReportDto>("_Report"), Is.SameAs(last));
    }

    /// <summary>Only the parts of the file are ticked and sent: schedules alone ask for no arming, permissions still do (same rule as the API).</summary>
    [TestCase(ConfigurationParts.Schedules, false)]
    [TestCase(ConfigurationParts.Rights, true)]
    public async Task ConfigurationImport_WhenTheFileHoldsOnePart_ShouldAskForWhatThisPartNeeds(string part, bool arming)
    {
        ConfigurationImportRequest? sent = null;
        _Api.VerifyConfigurationAsync(Arg.Any<ConfigurationImportRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<ConfigurationImportReportDto>.Ok(new ConfigurationImportReportDto
        {
            AppVersion = "1.0", VerificationToken = "vu", Parts = [new ConfigurationPartReportDto(part, 1, ConfigurationDiff.Empty, [])]
        }));
        _Api.ImportConfigurationAsync(Arg.Do<ConfigurationImportRequest>(r => sent = r), Arg.Any<CancellationToken>()).Returns(ApiResponse<ConfigurationImportReportDto>.Fail("X", "muet"));
        await using var dialog = await RenderAsync<ConfigurationImportDialog>();
        await dialog.InvokeAsync("ShowAsync");
        dialog.SetField("_Content", "AAAA");
        dialog.SetField("_Modes", ConfigurationParts.All.ToDictionary(p => p, _ => ConfigurationImportMode.Merge));
        dialog.SetField("_Targets", (IReadOnlyList<ConfigurationArmTarget>)[new ConfigurationArmTarget(new DatacenterRef("dc1", "Paris", DatacenterProtection.Production), EndpointKind.Pve)]);

        await dialog.InvokeAsync("VerifyAsync");
        var (asked, disabled) = (dialog.Html.Contains("cfg-arming", StringComparison.Ordinal), dialog.DisabledButtons("Importer"));
        await dialog.InvokeAsync("ImportAsync");

        Assert.Multiple(() =>
        {
            Assert.That(dialog.Field<Dictionary<string, ConfigurationImportMode>>("_Modes")!.Keys, Is.EqualTo(new[] { part }));
            Assert.That(sent!.Modes.Keys, Is.EqualTo(new[] { part }));
            Assert.That(asked, Is.EqualTo(arming), "arming asked only when the API asks for it");
            Assert.That(disabled, Is.EqualTo(new[] { false }));
        });
    }

    /// <summary>The refusal is in the footer, beside the button that was clicked: the part that scrolls can hide it. Said once.</summary>
    [Test]
    public async Task ConfigurationImport_WhenRefusedWithAReport_ShouldSayItOnceInTheFooter()
    {
        _Api.ImportConfigurationAsync(Arg.Any<ConfigurationImportRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<ConfigurationImportReportDto>.Fail("X", "refus de l'import"));
        await using var dialog = await RenderAsync<ConfigurationImportDialog>();
        await dialog.InvokeAsync("ShowAsync");
        dialog.SetField("_Content", "AAAA");
        dialog.SetField("_Database", true);
        dialog.SetField("_Report", new ConfigurationImportReportDto { AppVersion = "1.0", ConfirmationCode = "123456" });

        await dialog.InvokeAsync("ImportAsync");

        var html = dialog.Html;
        Assert.Multiple(() =>
        {
            Assert.That(System.Text.RegularExpressions.Regex.Count(html, "refus de l'import"), Is.EqualTo(1));
            Assert.That(html.IndexOf("refus de l'import", StringComparison.Ordinal), Is.GreaterThan(html.IndexOf("dialog-footer", StringComparison.Ordinal)).And.GreaterThan(html.IndexOf("Code de confirmation : tapez 123456", StringComparison.Ordinal)));
            Assert.That(html, Does.Contain("dialog-footer"));
            Assert.That(html, Does.Contain("Code de confirmation : tapez 123456</span>"), "un libellé, pas seulement un texte dans le champ");
        });
    }

    [Test]
    public async Task Trash_WhenAnItemArrivesDuringTheConfirmation_ShouldNotEraseItToo()
    {
        _Api.GetTrashAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<TrashItemDto>>.Ok([new TrashItemDto { Id = 4, Kind = TrashKinds.Wall, Name = "mur" }]));
        await using var page = await RenderAsync<TrashPage>();
        page.SetField("_Items", (IReadOnlyList<TrashItemDto>)[new TrashItemDto { Id = 4, Kind = TrashKinds.Wall, Name = "mur" }]);
        _Api.EmptyTrashAsync(Arg.Any<long?>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<int>.Ok(1));
        var emptying = page.Start("EmptyAsync");

        page.SetField("_Items", (IReadOnlyList<TrashItemDto>)[new TrashItemDto { Id = 9, Kind = TrashKinds.Probe, Name = "arrivée" }, new TrashItemDto { Id = 4, Kind = TrashKinds.Wall, Name = "mur" }]);
        _Dialogs.SetConfirmResult(true);
        await emptying;

        await _Api.Received(1).EmptyTrashAsync(4, Arg.Any<CancellationToken>());
    }
}
