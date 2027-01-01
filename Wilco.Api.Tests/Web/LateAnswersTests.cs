extern alias WilcoWeb;

using Entities.Constants;
using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Pages.Isos;
using WilcoWeb::Wilco.Pages.Tools;
using WilcoWeb::Wilco.Pages.Vms;
using WilcoWeb::Wilco.Services;
using WilcoWeb::Wilco.Shared.Components.Dialog;
using WilcoWeb::Wilco.Shared.Components.Proxmox;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Windows and pages rendered for real (HtmlRenderer): an answer asked for an earlier opening, another object or other choices never
///     lands in what is displayed since, an action goes to the object it was confirmed for, and only once.
/// </summary>
[TestFixture]
public sealed class LateAnswersTests
{
    private static readonly DatacenterRef _Labo = new("dc1", "Labo", DatacenterProtection.Test);

    private IProxmoxApiClient _Api = null!;
    private DialogService _Dialogs = null!;
    private ToastService _Toasts = null!;

    [SetUp]
    public void SetUp()
    {
        _Api = MigrationDialogsRenderTests.Api();
        _Dialogs = new DialogService();
        _Toasts = new ToastService();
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
            Task.FromResult(new AuthenticationState(new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity("test"))));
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
            .AddSingleton(hub).AddSingleton(settings).AddSingleton<RouteResolver>().AddSingleton<IDialogService>(_Dialogs).AddSingleton(new GuestActionRunner(_Dialogs, _Toasts, hub, access, gate))
            .AddSingleton<ILogger<DialogContainer>>(NullLogger<DialogContainer>.Instance)
            .AddSingleton<NavigationManager>(new Navigation()).BuildServiceProvider(), parameters);
    }

    private static GuestSummary Summary(int vmId) => new()
    {
        DatacenterId = "dc1", DatacenterName = "Labo", VmId = vmId, Type = GuestType.Qemu, Name = $"vm{vmId}", Node = "pve1", Status = "running"
    };

    private static Dictionary<string, object> OnGuest(int vmId) => new()
    {
        ["Guest"] = new GuestDetailDto { Datacenter = _Labo, Summary = Summary(vmId), Functions = [Capabilities.VmConfig, Capabilities.VmBackups] },
        ["Datacenter"] = _Labo
    };

    private static JobDto Job(string id, string datacenter = "dc1", JobState state = JobState.Ok, IReadOnlyList<JobStepDto>? steps = null) => new()
    {
        Id = id, Tool = ToolIds.GuestPackages, Title = "Mise à jour", DatacenterId = datacenter, DatacenterName = datacenter, RequestedBy = "alice", State = state,
        Steps = steps ?? []
    };

    // ------------------------------------------------------------------ confirmation

    [Test]
    public async Task Confirmation_WhenAnotherRequestTookItsPlace_ShouldNotAnswerForIt()
    {
        await using var container = await RenderAsync<DialogContainer>();
        var first = _Dialogs.ConfirmAsync("Éteindre app-demo1", "", "Éteindre");
        await container.RenderAsync();
        var replaced = container.Field<object>("_ConfirmRef")!;
        var second = _Dialogs.ConfirmAsync("Supprimer app-demo2", "", "Supprimer");
        await container.RenderAsync();

        // The replaced window ends its arming afterwards: its "yes" is for the request it was showing.
        await container.InvokeOnAsync(replaced, "AnswerAsync", true, true);

        Assert.That(await first, Is.False);
        Assert.That(second.IsCompleted, Is.False, "la nouvelle demande attend toujours sa propre réponse");

        await container.InvokeOnAsync(container.Field<object>("_ConfirmRef")!, "AnswerAsync", true, true);
        Assert.That(await second, Is.True);
    }

    // ------------------------------------------------------------------ secrets of a closed window

    [Test]
    public async Task NewVm_WhenTheWindowCloses_ShouldForgetThePasswordAndThePastedKey()
    {
        await using var dialog = await RenderAsync<NewVmDialog>(new Dictionary<string, object> { ["Datacenter"] = _Labo });
        dialog.SetField("_LxcPassword", "secret-root");
        dialog.SetField("_Pasted", "ssh-ed25519 AAAA demo");
        dialog.SetField("_Pasting", true);

        await dialog.InvokeAsync("OnClosed");

        Assert.Multiple(() =>
        {
            Assert.That(dialog.Field<string>("_LxcPassword"), Is.Empty);
            Assert.That(dialog.Field<string>("_Pasted"), Is.Empty);
            Assert.That(dialog.Field<bool>("_Pasting"), Is.False);
        });
    }

    [Test]
    public async Task CloudInitDump_WhenTheWindowClosedDuringTheReading_ShouldNotBeKept()
    {
        var read = new TaskCompletionSource<ApiResponse<CloudInitDumpDto>>();
        _Api.DumpCloudInitAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(read.Task);
        await using var dialog = await RenderAsync<CloudInitDialog>(OnGuest(101));
        var reading = dialog.Start("ToggleDumpAsync");

        await dialog.InvokeAsync("ForgetSecrets");
        read.SetResult(ApiResponse<CloudInitDumpDto>.Ok(new CloudInitDumpDto("password: secret", "", "")));
        await reading;

        Assert.That(dialog.Field<CloudInitDumpDto>("_Dump"), Is.Null, "la configuration générée contient le mot de passe");
    }

    [Test]
    public async Task CloudInit_WhenReopenedDuringTheFirstReading_ShouldKeepTheLastOne()
    {
        var slow = new TaskCompletionSource<ApiResponse<CloudInitDto>>();
        _Api.GetCloudInitAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(slow.Task, Task.FromResult(ApiResponse<CloudInitDto>.Ok(new CloudInitDto { User = "second", Dns = "192.0.2.1", SearchDomain = "lab.test" })));
        _Api.GetCloudInitKeysAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<CloudInitTeamKeyDto>>.Ok([]));
        _Api.GetCloudInitUserDataAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(ApiResponse<CloudInitUserDataDto>.Ok(new CloudInitUserDataDto()));
        await using var dialog = await RenderAsync<CloudInitDialog>(OnGuest(101));

        var first = dialog.Start("ShowAsync");
        await dialog.InvokeAsync("ShowAsync");
        slow.SetResult(ApiResponse<CloudInitDto>.Ok(new CloudInitDto { User = "first", Dns = "192.0.2.1", SearchDomain = "lab.test" }));
        await first;

        Assert.That(dialog.Field<string>("_User"), Is.EqualTo("second"));
    }

    // ------------------------------------------------------------------ backups and migrations

    [Test]
    public async Task Backup_WhenClickedTwice_ShouldSendOnceAndStayBusy()
    {
        var sent = new TaskCompletionSource<ApiResponse<OperationResult>>();
        _Api.BackupAsync("dc1", 101, Arg.Any<BackupRequest>(), Arg.Any<CancellationToken>()).Returns(sent.Task);
        var parameters = OnGuest(101);
        parameters["Data"] = new GuestBackupsDto();
        await using var dialog = await RenderAsync<GuestBackupDialog>(parameters);
        dialog.SetField("_Storage", "pbs");
        dialog.SetField("_Ready", true);

        var first = dialog.Start("BackupAsync", false);
        await dialog.InvokeAsync("BackupAsync", false);
        await dialog.InvokeAsync("QueueAsync", false);

        Assert.That(dialog.Field<bool>("_Busy"), Is.True, "le bouton reste grisé tant que le premier envoi court");
        sent.SetResult(ApiResponse<OperationResult>.Fail("X", "refus"));
        await first;
        _ = _Api.Received(1).BackupAsync("dc1", 101, Arg.Any<BackupRequest>(), Arg.Any<CancellationToken>());
    }

    [TestCase("BackupAsync")]
    [TestCase("QueueAsync")]
    public async Task Backup_WhenTheButtonClickedDidNotSayPrune_ShouldSendNothing(string method)
    {
        _Api.BackupAsync("dc1", 101, Arg.Any<BackupRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<OperationResult>.Fail("X", "refus"));
        var parameters = OnGuest(101);
        parameters["Data"] = new GuestBackupsDto { Storages = [new BackupStorageDto { Storage = "full", Full = 3 }] };
        await using var dialog = await RenderAsync<GuestBackupDialog>(parameters);
        dialog.SetField("_Storage", "full");
        dialog.SetField("_Ready", true);

        await dialog.InvokeAsync(method, false);
        _ = _Api.DidNotReceive().BackupAsync("dc1", 101, Arg.Any<BackupRequest>(), Arg.Any<CancellationToken>());

        await dialog.InvokeAsync(method, true);
        _ = _Api.Received(1).BackupAsync("dc1", 101, Arg.Is<BackupRequest>(r => r.Prune), Arg.Any<CancellationToken>());
    }

    // ------------------------------------------------------------------ clicks sent before the page displayed the change

    private static readonly string[] _Snapshots = ["avant-maj"];

    [Test]
    public async Task MoveDisks_WhenClickedBeforeTheSnapshotsBoxWasDisplayed_ShouldNotDeleteThem()
    {
        _Api.MoveDisksAsync("dc1", 101, Arg.Any<MoveDisksRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<JobDto>.Fail("X", "refus"));
        _Api.GetDiskTargetStoragesAsync("dc1", 101, Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<StorageSummary>>.Ok(
            [new StorageSummary { DatacenterId = "dc1", Storage = "ssd", Node = "pve1", Type = "zfspool", Total = 1L << 40, Used = 0 }]));
        await using var dialog = await RenderAsync<GuestDisksMoveDialog>(new Dictionary<string, object>
        {
            ["Guest"] = new GuestDetailDto
            {
                Datacenter = _Labo, Summary = Summary(101), Functions = [Capabilities.VmDisks, Capabilities.VmSnapshotsDelete],
                Disks = [new GuestDisk { Key = "scsi0", Storage = "lent", Volume = "vm-101-disk-0", SizeBytes = 1L << 30, Movable = true }]
            },
            ["Datacenter"] = _Labo, ["SnapshotNames"] = (IReadOnlyList<string>)_Snapshots
        });
        await dialog.InvokeAsync("ShowAsync");
        dialog.SetField("_Target", "ssd");
        dialog.SetField("_Ready", true);
        var pressed = dialog.PressedButton("Déplacer 1 disque vers ssd");

        // The box is ticked, the page has not displayed it yet: neither the new meaning of the button nor the name to type again.
        dialog.SetField("_DeleteSnapshots", true);
        await pressed();
        _ = _Api.DidNotReceive().MoveDisksAsync("dc1", 101, Arg.Any<MoveDisksRequest>(), Arg.Any<CancellationToken>());

        dialog.SetField("_Ready", true);
        await dialog.ClickAsync("Déplacer 1 disque vers ssd");
        _ = _Api.Received(1).MoveDisksAsync("dc1", 101, Arg.Is<MoveDisksRequest>(r => r.DeleteSnapshots && r.Snapshots.SequenceEqual(_Snapshots)), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task MoveDisks_WhenTheTargetIsNoLongerReady_ShouldSendNothing()
    {
        _Api.MoveDisksAsync("dc1", 101, Arg.Any<MoveDisksRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<JobDto>.Fail("X", "refus"));
        await using var dialog = await RenderAsync<GuestDisksMoveDialog>(new Dictionary<string, object>
        {
            ["Guest"] = new GuestDetailDto
            {
                Datacenter = _Labo, Summary = Summary(101), Functions = [Capabilities.VmDisks],
                Disks = [new GuestDisk { Key = "scsi0", Storage = "lent", Volume = "vm-101-disk-0", SizeBytes = 1L << 30, Movable = true }]
            },
            ["Datacenter"] = _Labo
        });
        dialog.Field<HashSet<string>>("_Chosen")!.Add("scsi0");
        dialog.SetField("_Target", "ssd");
        dialog.SetField("_Ready", true);
        var pressed = dialog.PressedButton("Déplacer 1 disque vers ssd");

        dialog.SetField("_Ready", false);
        await pressed();

        _ = _Api.DidNotReceive().MoveDisksAsync("dc1", 101, Arg.Any<MoveDisksRequest>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task NetworkWindow_WhenReopenedOnTheSameAction_ShouldStartFromANewForm()
    {
        _Api.GetNicLinkAsync("dc1", 101, "net0", Arg.Any<CancellationToken>()).Returns(
            ApiResponse<GuestNicLinkDto>.Ok(new GuestNicLinkDto { Key = "net0", Bridge = "vmbr0", Connected = true }),
            ApiResponse<GuestNicLinkDto>.Ok(new GuestNicLinkDto { Key = "net0", Bridge = "vmbr0" }));
        await using var window = await RenderAsync<GuestNetworksDialog>(new Dictionary<string, object>
        {
            ["Guest"] = new GuestDetailDto { Datacenter = _Labo, Summary = Summary(101), Functions = [Capabilities.VmConfig], Networks = [new GuestNetwork { Key = "net0", Bridge = "vmbr0" }] },
            ["Datacenter"] = _Labo
        });
        var unplug = new WindowPanel(GuestNetworksDialog.Link, "net0");

        await window.InvokeAsync("OpenAsync", unplug);
        Assert.That(window.Html, Does.Contain("Débrancher la carte net0 de vm101"));

        // Closed by its cross with the action still unfolded, then opened again on it: the card is read again, unplugged meanwhile.
        await window.InvokeAsync("OpenAsync", unplug);
        Assert.That(window.Html, Does.Contain("Rebrancher la carte net0 de vm101"));
    }

    [Test]
    public async Task UnfoldedForm_WhenRefusedOnceFolded_ShouldStillTellIt()
    {
        List<string> told = [];
        _Toasts.OnShow += toast => told.Add(toast.Message);
        await using var form = await RenderAsync<GuestVolumeRemoveDialog>(new Dictionary<string, object>
        {
            ["Guest"] = new GuestDetailDto
            {
                Datacenter = _Labo, Summary = Summary(101), Functions = [Capabilities.VmConfig],
                Disks = [new GuestDisk { Key = "unused0", Storage = "ceph-vm", Volume = "vm-101-disk-1" }]
            },
            ["Datacenter"] = _Labo, ["Line"] = "unused0"
        });

        form.Call("Refused", ErrorDetail.FromMessage("volume verrouillé"));
        Assert.That(told, Is.Empty, "still unfolded: the refusal is in the form");

        ((IDisposable)form.Instance).Dispose();
        form.Call("Refused", ErrorDetail.FromMessage("volume verrouillé"));
        Assert.That(told, Is.EqualTo(new[] { "volume verrouillé" }));
    }

    private static Dictionary<string, object> Restorable(string status) => new()
    {
        ["Guest"] = new GuestDetailDto { Datacenter = _Labo, Summary = Summary(101) with { Status = status }, Functions = [Capabilities.VmBackups] }, ["Datacenter"] = _Labo
    };

    private async Task<ComponentHarness<GuestRestoreDialog>> RestoreAsync(string status)
    {
        _Api.RestoreBackupAsync("dc1", 101, Arg.Any<RestoreRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<OperationResult>.Fail("X", "refus"));
        _Api.GetDiskTargetStoragesAsync("dc1", 101, Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<StorageSummary>>.Ok([]));
        var dialog = await RenderAsync<GuestRestoreDialog>(Restorable(status));
        await dialog.InvokeAsync("ShowAsync", new BackupDto { VolId = "pbs:backup/vm/101/1", Storage = "pbs" });
        dialog.SetField("_Ready", true);
        return dialog;
    }

    [Test]
    public async Task Restore_WhenTheVmStartedSinceTheButtonWasDisplayed_ShouldNotStopIt()
    {
        await using var dialog = await RestoreAsync("stopped");
        var pressed = dialog.PressedButton("Remplacer vm101");

        await dialog.SetParametersAsync(Restorable("running"));
        dialog.SetField("_Ready", true);
        await pressed();
        _ = _Api.DidNotReceive().RestoreBackupAsync("dc1", 101, Arg.Any<RestoreRequest>(), Arg.Any<CancellationToken>());

        await dialog.ClickAsync("Arrêter et remplacer vm101");
        _ = _Api.Received(1).RestoreBackupAsync("dc1", 101, Arg.Is<RestoreRequest>(r => r.StopFirst), Arg.Any<CancellationToken>());
    }

    [TestCase("running", true)]
    [TestCase("stopped", false)]
    public async Task Restore_WhenTheVmRuns_ShouldSayThatTheStopMayBeForced(string status, bool said)
    {
        await using var dialog = await RestoreAsync(status);

        Assert.That(dialog.Html.Contains("arrêt forcé si elle ne répond pas", StringComparison.Ordinal), Is.EqualTo(said));
    }

    [Test]
    public async Task Restore_WhenTheTargetIsNoLongerReady_ShouldSendNothing()
    {
        await using var dialog = await RestoreAsync("stopped");
        var pressed = dialog.PressedButton("Remplacer vm101");

        dialog.SetField("_Ready", false);
        await pressed();

        _ = _Api.DidNotReceive().RestoreBackupAsync("dc1", 101, Arg.Any<RestoreRequest>(), Arg.Any<CancellationToken>());
    }

    private static ToolPreviewDto Rebalancing(string to) => new()
    {
        Tool = ToolIds.Rebalance, Datacenter = _Labo, Items = [new ToolItemDto { VmId = 101, Name = "vm101", Node = "pve1", Status = "running", Argument = to }],
        Projection = [new NodeProjectionDto("pve1", 90, 60), new NodeProjectionDto(to, 20, 50)], Moves = [new ToolMoveDto(101, "vm101", "pve1", to, 1L << 30)]
    };

    /// <summary>A node excluded from the plan: the plan still displayed is the one that sends VMs to it, until the new one is read.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task Rebalance_WhenANodeWasExcluded_ShouldStartOnlyTheNewPlan(bool fails)
    {
        var second = new TaskCompletionSource<ApiResponse<ToolPreviewDto>>();
        _Api.PreviewToolAsync("dc1", ToolIds.Rebalance, "", Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<ToolPreviewDto>.Ok(Rebalancing("pve2")));
        _Api.PreviewToolAsync("dc1", ToolIds.Rebalance, "pve2", Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(second.Task, Task.FromResult(ApiResponse<ToolPreviewDto>.Ok(Rebalancing("pve3"))));
        _Api.ApplyToolAsync("dc1", ToolIds.Rebalance, Arg.Any<ToolApplyRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<JobDto>.Fail("X", "refus"));
        _Dialogs.OnConfirmRequested += request => _Dialogs.Answer(request, true);
        await using var page = await RenderAsync<ToolsPage>();
        ((ToolsPage)page.Instance).Dc = "dc1";
        ((ToolsPage)page.Instance).ToolId = ToolIds.Rebalance;
        page.SetField("_Tool", ToolCatalog.Find(ToolIds.Rebalance));
        page.SetField("_Datacenter", (await _Api.GetDatacenterAsync("dc1")).Data);
        await page.InvokeAsync("LoadPreviewAsync");

        var reading = page.Start("ExcludeNodeAsync", "pve2");
        await page.InvokeAsync("ApplyAsync");
        _ = _Api.DidNotReceive().ApplyToolAsync("dc1", ToolIds.Rebalance, Arg.Any<ToolApplyRequest>(), Arg.Any<CancellationToken>());

        second.SetResult(fails ? ApiResponse<ToolPreviewDto>.Fail("X", "illisible") : ApiResponse<ToolPreviewDto>.Ok(Rebalancing("pve3")));
        await reading;
        if (fails)
        {
            await page.InvokeAsync("ApplyAsync");
            _ = _Api.DidNotReceive().ApplyToolAsync("dc1", ToolIds.Rebalance, Arg.Any<ToolApplyRequest>(), Arg.Any<CancellationToken>());
            await page.InvokeAsync("LoadPreviewAsync");
        }

        await page.InvokeAsync("ApplyAsync");
        _ = _Api.Received(1).ApplyToolAsync("dc1", ToolIds.Rebalance, Arg.Is<ToolApplyRequest>(r => r.Items.Single().Argument == "pve3"), Arg.Any<CancellationToken>());
    }

    /// <summary>Schedule of a bulk migration: a target that no longer has the room is not saved by a click sent before it was said.</summary>
    [Test]
    public async Task ScheduledMigration_WhenTheTargetNoLongerFits_ShouldSaveNothing()
    {
        var plan = Plan("pve2");
        var saved = 0;
        await using var dialog = await RenderAsync<BulkMigrationDialog>(new Dictionary<string, object>
        {
            ["Datacenter"] = _Labo, ["Guests"] = (IReadOnlyList<GuestSummary>)[Summary(101)], ["ScheduleMode"] = true,
            ["OnScheduled"] = EventCallback.Factory.Create<ActionStepEdit>(this, () => saved++)
        });
        dialog.SetField("_Plan", plan);
        dialog.SetField("_Target", "pve2");
        var pressed = dialog.PressedButton("Valider l'action");

        dialog.SetField("_Plan", plan with { Candidates = [plan.Candidates[0] with { Fits = false }] });
        await pressed();
        Assert.That((saved, dialog.DisabledButtons("Valider l'action").Single()), Is.EqualTo((0, true)));

        dialog.SetField("_Plan", plan);
        await dialog.ClickAsync("Valider l'action");
        Assert.That(saved, Is.EqualTo(1));
    }

    private static BulkMigrationPlanDto Plan(string node) => new()
    {
        SourceNodes = ["pve1"], GuestCount = 1, Candidates = [new MigrationCandidate { Node = node, Online = true, Allowed = true, Fits = true, Recommended = true }]
    };

    [Test]
    public async Task BulkMigration_WhenTheListIsRefreshedBehindTheWindow_ShouldMoveTheVmsOfThePlan()
    {
        _Api.GetBulkMigrationPlanAsync(Arg.Any<BulkMigrationPlanRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<BulkMigrationPlanDto>.Ok(Plan("pve2")));
        BulkMigrateRequest? sent = null;
        _Api.BulkMigrateAsync(Arg.Do<BulkMigrateRequest>(r => sent = r), Arg.Any<CancellationToken>()).Returns(ApiResponse<JobDto>.Fail("X", "refus"));
        await using var dialog = await RenderAsync<BulkMigrationDialog>(new() { ["Datacenter"] = _Labo, ["Guests"] = (IReadOnlyList<GuestSummary>)[Summary(1)] });
        await dialog.InvokeAsync("ShowAsync");

        await dialog.SetParametersAsync(new Dictionary<string, object> { ["Datacenter"] = _Labo, ["Guests"] = (IReadOnlyList<GuestSummary>)[Summary(8), Summary(9)] });
        await dialog.InvokeAsync("MigrateAsync");

        Assert.That(sent?.Targets.Select(t => t.VmId), Is.EqualTo(new[] { 1 }));
    }

    [Test]
    public async Task BulkMigration_WhenReopenedDuringTheFirstReading_ShouldKeepThePlanOfTheLastOpening()
    {
        var slow = new TaskCompletionSource<ApiResponse<BulkMigrationPlanDto>>();
        _Api.GetBulkMigrationPlanAsync(Arg.Any<BulkMigrationPlanRequest>(), Arg.Any<CancellationToken>())
            .Returns(slow.Task, Task.FromResult(ApiResponse<BulkMigrationPlanDto>.Ok(Plan("pve3"))));
        await using var dialog = await RenderAsync<BulkMigrationDialog>(new() { ["Datacenter"] = _Labo, ["Guests"] = (IReadOnlyList<GuestSummary>)[Summary(1)] });

        var first = dialog.Start("ShowAsync");
        await dialog.InvokeAsync("ShowAsync");
        slow.SetResult(ApiResponse<BulkMigrationPlanDto>.Ok(Plan("pve2")));
        await first;

        Assert.That(dialog.Field<string>("_Target"), Is.EqualTo("pve3"));
    }

    [Test]
    public async Task GuestMigration_WhenAnOlderPlanArrivesLast_ShouldKeepTheNewerOne()
    {
        static MigrationPlanDto Of(string node) => new()
        {
            SourceNode = "pve1", Candidates = [new MigrationCandidate { Node = node, Online = true, Allowed = true, Fits = true, Recommended = true }]
        };
        var slow = new TaskCompletionSource<ApiResponse<MigrationPlanDto>>();
        _Api.GetMigrationPlanAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(slow.Task, Task.FromResult(ApiResponse<MigrationPlanDto>.Ok(Of("pve3"))));
        await using var dialog = await RenderAsync<GuestMigrationDialog>(OnGuest(101));

        var first = dialog.Start("LoadAsync");
        await dialog.InvokeAsync("LoadAsync");
        slow.SetResult(ApiResponse<MigrationPlanDto>.Ok(Of("pve2")));
        await first;

        Assert.That(dialog.Field<string>("_Target"), Is.EqualTo("pve3"));
    }

    // ------------------------------------------------------------------ updates

    [Test]
    public async Task DistUpgrade_WhenReopenedOnAnotherVm_ShouldNotShowTheFirstOne()
    {
        static DistUpgradeStateDto State(int vmId) => new() { DatacenterId = "dc1", VmId = vmId, Name = $"vm{vmId}" };
        var slow = new TaskCompletionSource<ApiResponse<DistUpgradeStateDto>>();
        _Api.PlanGuestPackagesAsync(Arg.Any<GuestPackagesPlanRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<GuestPackagesPlanDto>.Ok(new GuestPackagesPlanDto
        {
            Guests = [new GuestPackagesGuestDto { DatacenterId = "dc1", DatacenterName = "Labo", Protection = DatacenterProtection.Test, VmId = 1, Name = "vm1" }]
        }));
        _Api.GetDistUpgradeAsync("dc1", 1, Arg.Any<CancellationToken>()).Returns(slow.Task);
        _Api.GetDistUpgradeAsync("dc1", 2, Arg.Any<CancellationToken>()).Returns(ApiResponse<DistUpgradeStateDto>.Ok(State(2)));
        await using var dialog = await RenderAsync<GuestDistUpgradeDialog>();

        var first = dialog.Start("OpenAsync", (IReadOnlyList<GuestTarget>)[new GuestTarget { DatacenterId = "dc1", VmId = 1 }]);
        await dialog.InvokeAsync("OpenAsync", (IReadOnlyList<GuestTarget>)[new GuestTarget { DatacenterId = "dc1", VmId = 2 }]);
        slow.SetResult(ApiResponse<DistUpgradeStateDto>.Ok(State(1)));
        await first;

        Assert.That(dialog.Field<List<DistUpgradeStateDto>>("_States")!.Select(s => s.VmId), Is.EqualTo(new[] { 2 }));
    }

    [Test]
    public async Task SshScript_WhenReopenedDuringARun_ShouldLeaveTheNewWindowAlone()
    {
        var host = new NodeSshScriptHostDto { EndpointId = "dc1", EndpointName = "Labo", Node = "pve1", Label = "pve1", Online = true };
        var hosts = new NodeSshScriptHostsDto { HasKey = true, ScriptVersion = 99, Hosts = [host] };
        _Api.GetSshScriptHostsAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<NodeSshScriptHostsDto>.Ok(hosts));
        var run = new TaskCompletionSource<ApiResponse<JobDto>>();
        _Api.UpdateAllNodesScriptsAsync("dc1", Arg.Any<NodeScriptsRequest>(), Arg.Any<CancellationToken>()).Returns(run.Task);
        await using var dialog = await RenderAsync<SshScriptDialog>();
        await dialog.InvokeAsync("ShowAsync", SshScriptOpening.Health, "dc1", "Labo", null);
        dialog.Field<HashSet<string>>("_Checked")!.Add("dc1/pve1");
        var running = dialog.Start("RunAsync");

        await dialog.InvokeAsync("OnClosed");
        await dialog.InvokeAsync("ShowAsync", SshScriptOpening.Health, "dc1", "Labo", null);
        dialog.Field<HashSet<string>>("_Checked")!.Add("dc1/pve1");
        run.SetResult(ApiResponse<JobDto>.Ok(Job("j1")));
        await running;

        Assert.That(dialog.Field<HashSet<string>>("_Checked"), Is.EquivalentTo(new[] { "dc1/pve1" }), "les cases de la nouvelle ouverture restent");
    }

    [Test]
    public async Task MajorUpgrade_WhenAnotherNodeIsOpened_ShouldNotTakeTheValidationOfTheFirst()
    {
        static Dictionary<string, object> On(string node) => new() { ["Datacenter"] = _Labo, ["Node"] = node };
        _Api.GetNodeMajorUpgradeAsync("dc1", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(c => ApiResponse<NodeMajorUpgradeDto>.Ok(new NodeMajorUpgradeDto { Node = c.ArgAt<string>(1) }));
        var validation = new TaskCompletionSource<ApiResponse<NodeMajorUpgradeDto>>();
        _Api.ValidateNodeMajorUpgradeAsync("dc1", "pve1", Arg.Any<NodeMajorUpgradeRequest>(), Arg.Any<CancellationToken>()).Returns(validation.Task);
        await using var panel = await RenderAsync<NodeMajorUpgradePanel>(On("pve1"));
        var validating = panel.Start("ValidateAsync");

        await panel.SetParametersAsync(On("pve2"));
        validation.SetResult(ApiResponse<NodeMajorUpgradeDto>.Ok(new NodeMajorUpgradeDto { Node = "pve1", ValidatedAt = DateTimeOffset.UtcNow }));
        await validating;

        Assert.Multiple(() =>
        {
            Assert.That(panel.Field<NodeMajorUpgradeDto>("_State")?.Node, Is.EqualTo("pve2"));
            Assert.That(panel.Field<bool>("_Busy"), Is.False);
        });
    }

    // ------------------------------------------------------------------ ready template

    [Test]
    public async Task ReadyTemplateReview_WhenTheChoicesChangedMeanwhile_ShouldBeDropped()
    {
        var review = new TaskCompletionSource<ApiResponse<ReadyTemplateReviewDto>>();
        _Api.ReviewReadyTemplateAsync("dc1", Arg.Any<ReadyTemplateRequest>(), Arg.Any<CancellationToken>()).Returns(review.Task);
        await using var dialog = await RenderAsync<ReadyTemplateDialog>();
        dialog.SetField("_Datacenter", _Labo);
        dialog.SetField("_Image", "debian-13");
        var reviewing = dialog.Start("NextFromSourceAsync");

        await dialog.InvokeAsync("PickImage", new ReadyImageDto { Id = "ubuntu-26", Label = "Ubuntu", Host = "h", User = "u" });
        review.SetResult(ApiResponse<ReadyTemplateReviewDto>.Ok(new ReadyTemplateReviewDto { Name = "tpl-debian-13" }));
        await reviewing;

        Assert.Multiple(() =>
        {
            Assert.That(dialog.Field<ReadyTemplateReviewDto>("_Review"), Is.Null, "contrôles d'une autre image");
            Assert.That(dialog.Field<int>("_Step"), Is.EqualTo(1));
            Assert.That(dialog.Field<bool>("_Busy"), Is.False);
        });
    }

    [Test]
    public async Task ReadyTemplate_WhenReopenedOnAnotherDatacenter_ShouldKeepItsOwnChoices()
    {
        TwoDatacenters();
        _Api.GetCloudInitKeysAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<CloudInitTeamKeyDto>>.Ok([]));
        _Api.GetMySshKeysAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<LaboSshKeyDto>>.Ok([]));
        var slow = new TaskCompletionSource<ApiResponse<ReadyTemplateOptionsDto>>();
        _Api.GetReadyTemplateOptionsAsync("dc1", Arg.Any<CancellationToken>()).Returns(slow.Task);
        _Api.GetReadyTemplateOptionsAsync("dc2", Arg.Any<CancellationToken>()).Returns(ApiResponse<ReadyTemplateOptionsDto>.Ok(new ReadyTemplateOptionsDto { NextVmId = 9002 }));
        await using var dialog = await RenderAsync<ReadyTemplateDialog>();

        var first = dialog.Start("OpenAsync", _Labo, null);
        await dialog.InvokeAsync("OpenAsync", new DatacenterRef("dc2", "Autre", DatacenterProtection.Test), null);
        slow.SetResult(ApiResponse<ReadyTemplateOptionsDto>.Ok(new ReadyTemplateOptionsDto { NextVmId = 9001 }));
        await first;

        Assert.That(dialog.Field<int>("_VmId"), Is.EqualTo(9002));
    }

    // ------------------------------------------------------------------ jobs

    [Test]
    public async Task PackagesSummary_WhenThePageMovesToAnotherJob_ShouldForgetTheFirstOne()
    {
        var second = new TaskCompletionSource<ApiResponse<GuestPackagesJobDto>>();
        _Api.GetGuestPackagesJobAsync("j1", Arg.Any<CancellationToken>()).Returns(ApiResponse<GuestPackagesJobDto>.Ok(new GuestPackagesJobDto
        {
            JobId = "j1", Guests = [new GuestPackagesOutcomeDto { DatacenterId = "dc1", VmId = 1, Name = "vm1", Succeeded = true, Snapshot = "avant-maj" }]
        }));
        _Api.GetGuestPackagesJobAsync("j2", Arg.Any<CancellationToken>()).Returns(second.Task);
        await using var summary = await RenderAsync<GuestPackagesJobSummary>(new() { ["Job"] = Job("j1") });

        await summary.SetParametersAsync(new Dictionary<string, object> { ["Job"] = Job("j2") });

        Assert.That(summary.Field<GuestPackagesJobDto>("_Summary"), Is.Null, "le résumé et les snapshots de la première opération ne restent pas");
        second.SetResult(ApiResponse<GuestPackagesJobDto>.Ok(new GuestPackagesJobDto { JobId = "j2" }));
    }

    [Test]
    public async Task PackagesSummary_WhenTheFirstReadingArrivesLate_ShouldNotReplaceTheSecond()
    {
        var first = new TaskCompletionSource<ApiResponse<GuestPackagesJobDto>>();
        _Api.GetGuestPackagesJobAsync("j1", Arg.Any<CancellationToken>()).Returns(first.Task);
        _Api.GetGuestPackagesJobAsync("j2", Arg.Any<CancellationToken>()).Returns(ApiResponse<GuestPackagesJobDto>.Ok(new GuestPackagesJobDto { JobId = "j2" }));
        await using var summary = await RenderAsync<GuestPackagesJobSummary>(new() { ["Job"] = Job("j0", state: JobState.Running) });
        await summary.SetParametersAsync(new Dictionary<string, object> { ["Job"] = Job("j1") });

        await summary.SetParametersAsync(new Dictionary<string, object> { ["Job"] = Job("j2") });
        first.SetResult(ApiResponse<GuestPackagesJobDto>.Ok(new GuestPackagesJobDto { JobId = "j1" }));
        await summary.RenderAsync();

        Assert.That(summary.Field<GuestPackagesJobDto>("_Summary")?.JobId, Is.EqualTo("j2"));
    }

    private void TwoDatacenters()
    {
        static DatacenterDto Of(string id, DatacenterProtection protection) => new()
        {
            Id = id, Name = id, ApiUrl = "https://pve.test:8006", TokenId = "wilco@pve!t", Protection = protection
        };
        _Api.GetDatacenterAsync("dc1", Arg.Any<CancellationToken>()).Returns(ApiResponse<DatacenterDto>.Ok(Of("dc1", DatacenterProtection.Test)));
        _Api.GetDatacenterAsync("dc2", Arg.Any<CancellationToken>()).Returns(ApiResponse<DatacenterDto>.Ok(Of("dc2", DatacenterProtection.Production)));
    }

    [Test]
    public async Task JobAnswer_WhenTheJobIsOfAnotherDatacenter_ShouldTargetItsProtection()
    {
        TwoDatacenters();
        await using var answer = await RenderAsync<JobAnswer>(new() { ["Job"] = Job("j1", state: JobState.Running) });
        Assert.That((await answer.ResultAsync<OperationTarget?>("TargetAsync", Job("j1", state: JobState.Running)))?.Datacenter.Protection, Is.EqualTo(DatacenterProtection.Test));

        await answer.SetParametersAsync(new Dictionary<string, object> { ["Job"] = Job("j2", "dc2", JobState.Running) });

        Assert.That((await answer.ResultAsync<OperationTarget?>("TargetAsync", Job("j2", "dc2", JobState.Running)))?.Datacenter.Protection, Is.EqualTo(DatacenterProtection.Production));
    }

    [Test]
    public async Task JobTree_WhenTheJobIsOfAnotherDatacenter_ShouldTargetItsProtection()
    {
        TwoDatacenters();
        await using var tree = await RenderAsync<JobTree>(new() { ["Job"] = Job("j1", state: JobState.Running) });
        Assert.That((await tree.ResultAsync<OperationTarget?>("TargetAsync", Job("j1", state: JobState.Running)))?.Datacenter.Protection, Is.EqualTo(DatacenterProtection.Test));

        await tree.SetParametersAsync(new Dictionary<string, object> { ["Job"] = Job("j2", "dc2", JobState.Running) });

        Assert.That((await tree.ResultAsync<OperationTarget?>("TargetAsync", Job("j2", "dc2", JobState.Running)))?.Datacenter.Protection, Is.EqualTo(DatacenterProtection.Production));
    }

    // ------------------------------------------------------------------ whole cluster

    [Test]
    public async Task ClusterWizard_WhenTheReadingOfAnotherActionFails_ShouldGreyOutRun()
    {
        var cluster = new ClusterUpdatePreviewDto { Datacenter = _Labo, Plan = new ClusterPlanDto() };
        _Api.PreviewClusterUpdateAsync("dc1", Arg.Any<MaintenanceUpdateMode?>(), ClusterMaintenanceAction.Update, Arg.Any<CancellationToken>())
            .Returns(ApiResponse<ClusterUpdatePreviewDto>.Ok(cluster));
        _Api.PreviewClusterUpdateAsync("dc1", Arg.Any<MaintenanceUpdateMode?>(), ClusterMaintenanceAction.Reboot, Arg.Any<CancellationToken>())
            .Returns(ApiResponse<ClusterUpdatePreviewDto>.Fail("PROXMOX_UNREACHABLE", "Lecture impossible."));
        var datacenter = (await _Api.GetDatacenterAsync("dc1")).Data!;
        await using var wizard = await RenderAsync<NodeMaintenanceWizard>(new() { ["Datacenter"] = datacenter, ["Node"] = MaintenancePlanner.ClusterChoice });
        Assert.That(wizard.Call("ClusterBlocked", cluster), Is.Null, "première lecture bonne : « Lancer » est actif");

        await wizard.InvokeAsync("SetClusterActionAsync", ClusterMaintenanceAction.Reboot);
        Assert.That(wizard.Call("ClusterBlocked", cluster), Is.EqualTo("Lecture impossible."));

        await wizard.InvokeAsync("SetClusterActionAsync", ClusterMaintenanceAction.Update);
        Assert.That(wizard.Call("ClusterBlocked", cluster), Is.Null, "lecture suivante bonne : actif de nouveau");
    }

    [Test]
    public void MaintenanceLaunch_WhenThePageMovesToAnotherNode_ShouldStartFromAClosedWindow()
    {
        var wizard = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Shared", "Components", "Proxmox", "NodeMaintenanceWizard.razor"));
        var start = wizard.IndexOf("mw-start\" @onclick=\"StartAsync\"", StringComparison.Ordinal);

        Assert.Multiple(() =>
        {
            Assert.That(wizard, Does.Contain("<MaintenanceLaunchDialog @ref=\"_Launch\" @key=\"(launchDc.Id, Node)\""), "armée pour un nœud, elle ne lance pas le suivant");
            Assert.That(wizard, Does.Contain("<MaintenanceLaunchDialog @ref=\"_ClusterLaunch\" @key=\"clusterDc.Id\""));
            Assert.That(wizard[start..wizard.IndexOf("</button>", start, StringComparison.Ordinal)], Does.Contain("_Starting || _Simulating ||"), "grisé pendant « Tester puis lancer »");
        });
    }

    // ------------------------------------------------------------------ page of a VM

    [Test]
    public void VmPage_WhenItMovesToAnotherVm_ShouldRecreateItsWindows()
    {
        var page = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Vms", "VmDetail.razor")).ReplaceLineEndings("\n");
        var windows = page.IndexOf("<div class=\"vm-dialogs\" @key=\"@((\"windows\", SheetKey))\">", StringComparison.Ordinal);

        Assert.That(windows, Is.GreaterThan(0), "les fenêtres suivent la VM pour laquelle elles ont été ouvertes");
        foreach (var dialog in System.Text.RegularExpressions.Regex.Matches(page, "<Guest\\w+Dialog[^>]*Guest=\"_Guest\"").Select(m => m.Index))
            Assert.That(dialog, Is.GreaterThan(windows), page[dialog..page.IndexOf(' ', dialog)]);
    }

    [TestCase(false, 1)]
    [TestCase(true, 0)]
    public async Task Start_OnATestDatacenter_ShouldAskWhenItComesFromAnAddress(bool fromAddress, int started)
    {
        var access = new AccessState(_Api, new ViewAsState());
        var toasts = new ToastService();
        var settings = new PublicSettingsState(_Api);
        var hub = new HubService(new ConfigurationBuilder().Build(), null!, _Api, settings, NullLogger<HubService>.Instance);
        var runner = new GuestActionRunner(_Dialogs, toasts, hub, access, new ArmingGate());
        ConfirmDialogRequest? asked = null;
        _Dialogs.OnConfirmRequested += request =>
        {
            asked = request;
            _Dialogs.SetConfirmResult(false);
        };
        _Api.PowerAsync("dc1", 101, PowerAction.Start, Arg.Any<ShutdownOptions?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<OperationResult>.Fail("X", "refus"));

        await VmDetail.RunPowerAsync(runner, _Api, _Labo, Summary(101), PowerAction.Start, fromAddress: fromAddress);

        _ = _Api.Received(started).PowerAsync("dc1", 101, PowerAction.Start, Arg.Any<ShutdownOptions?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        Assert.That(asked is not null, Is.EqualTo(fromAddress), "un lien suivi ne démarre jamais une VM sans la question");
    }
}
