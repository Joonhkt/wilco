extern alias WilcoWeb;

using Entities.Constants;
using Entities.Interfaces;
using Entities.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;
using WilcoWeb::Wilco.Pages.Jobs;
using WilcoWeb::Wilco.Pages.Vms;
using WilcoWeb::Wilco.Services;
using WilcoWeb::Wilco.Shared.Components.Admin;
using WilcoWeb::Wilco.Shared.Components.Layout;
using WilcoWeb::Wilco.Shared.Components.Proxmox;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Windows of a VM and of the administration, counters of the menu, rendered for real (HtmlRenderer): the end of a call sent from an
///     earlier opening leaves the new one alone, what was created for a closed window is not lost, what was left alone is not sent.
/// </summary>
[TestFixture]
public sealed class LateReadingsTests
{
    private static readonly DatacenterRef _Labo = new("dc1", "Labo", DatacenterProtection.Test);

    private IProxmoxApiClient _Api = null!;
    private Browser _Js = null!;

    [SetUp]
    public void SetUp()
    {
        _Api = MigrationDialogsRenderTests.Api();
        _Js = new Browser();
    }

    /// <summary>Browser that notes the calls it receives.</summary>
    private sealed class Browser : IJSRuntime
    {
        public List<string> Calls { get; } = [];

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            Calls.Add(identifier);
            return ValueTask.FromResult(typeof(TValue) == typeof(IJSVoidResult) ? default(TValue)! : default!);
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => InvokeAsync<TValue>(identifier, args);

        public int Count(string identifier) => Calls.Count(c => c == identifier);
    }

    private sealed class Navigation : NavigationManager
    {
        public Navigation() => Initialize("http://localhost/", "http://localhost/");

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
        }
    }

    private Task<ComponentHarness<T>> RenderAsync<T>(Dictionary<string, object>? parameters = null) where T : class, IComponent
    {
        var access = new AccessState(_Api, new ViewAsState());
        var toasts = new ToastService();
        var dialogs = new DialogService();
        var gate = new ArmingGate();
        var settings = new PublicSettingsState(_Api);
        var hub = new HubService(new ConfigurationBuilder().Build(), null!, _Api, settings, NullLogger<HubService>.Instance);
        return ComponentHarness<T>.CreateAsync(new ServiceCollection()
            .AddSingleton(_Api).AddSingleton(access).AddSingleton<IJSRuntime>(_Js).AddSingleton<IToastService>(toasts).AddSingleton(gate)
            .AddSingleton(hub).AddSingleton(settings).AddSingleton<IDialogService>(dialogs).AddSingleton(new GuestActionRunner(dialogs, toasts, hub, access, gate))
            .AddSingleton(new UiState()).AddSingleton(new OpenRelays()).AddSingleton<NavigationManager>(new Navigation()).BuildServiceProvider(), parameters);
    }

    private static Dictionary<string, object> OnGuest(int cores = 2, long memoryMb = 2048, string pool = "", params string[] tags) => new()
    {
        ["Guest"] = new GuestDetailDto
        {
            Datacenter = _Labo, Functions = [Capabilities.VmConfig], Sockets = 1, Cores = cores, MemoryMb = memoryMb,
            Summary = new GuestSummary { DatacenterId = "dc1", DatacenterName = "Labo", VmId = 101, Type = GuestType.Qemu, Name = "vm101", Node = "pve1", Status = "running", Pool = pool, Tags = tags }
        },
        ["Datacenter"] = _Labo
    };

    // ------------------------------------------------------------------ windows of a VM

    [Test]
    public async Task Rename_WhenReopenedDuringTheCall_ShouldNotShowTheRefusalOfTheFirstOne()
    {
        var sent = new TaskCompletionSource<ApiResponse<OperationResult>>();
        _Api.UpdateConfigAsync("dc1", 101, Arg.Any<GuestConfigUpdateRequest>(), Arg.Any<CancellationToken>()).Returns(sent.Task);
        await using var dialog = await RenderAsync<GuestRenameDialog>(OnGuest());
        await dialog.InvokeAsync("ShowAsync", false, null);
        dialog.SetField("_Name", "web-02");
        var first = dialog.Start("RenameAsync");

        await dialog.InvokeAsync("ShowAsync", false, null);
        sent.SetResult(ApiResponse<OperationResult>.Fail("X", "refus"));
        await first;

        _ = _Api.Received(1).UpdateConfigAsync("dc1", 101, Arg.Any<GuestConfigUpdateRequest>(), Arg.Any<CancellationToken>());
        Assert.That(dialog.Field<ErrorDetail>("_ActionError"), Is.Null, "le refus du premier envoi n'est pas celui de cette ouverture");
    }

    [Test]
    public async Task Rename_WhenReopenedDuringTheCall_ShouldStayOpenAtItsEnd()
    {
        var sent = new TaskCompletionSource<ApiResponse<OperationResult>>();
        _Api.UpdateConfigAsync("dc1", 101, Arg.Any<GuestConfigUpdateRequest>(), Arg.Any<CancellationToken>()).Returns(sent.Task);
        await using var dialog = await RenderAsync<GuestRenameDialog>(OnGuest());
        await dialog.InvokeAsync("ShowAsync", false, null);
        dialog.SetField("_Name", "web-02");
        var first = dialog.Start("RenameAsync");

        await dialog.InvokeAsync("ShowAsync", false, null);
        var closed = _Js.Count("dialogHelper.close");
        sent.SetResult(ApiResponse<OperationResult>.Ok(new OperationResult()));
        await first;

        Assert.That(_Js.Count("dialogHelper.close"), Is.EqualTo(closed));
    }

    [Test]
    public async Task CpuRam_WhenTheVmChangedElsewhere_ShouldOnlySendWhatWasTyped()
    {
        await using var dialog = await RenderAsync<GuestCpuRamDialog>(OnGuest(cores: 2, memoryMb: 2048));
        await dialog.InvokeAsync("OpenAsync", false);
        dialog.SetField("_Cores", 4);

        // Somebody else gave the VM 8 GB meanwhile: the page reads it again behind the window.
        await dialog.SetParametersAsync(OnGuest(cores: 2, memoryMb: 8192));
        var request = (GuestConfigUpdateRequest)dialog.Call("BuildRequest")!;

        Assert.That((request.Cores, request.MemoryMb), Is.EqualTo(((int?)4, (long?)null)), "la RAM laissée telle quelle n'est pas remise à son ancienne valeur");
    }

    [TestCase("1.5", 1536, true)]
    [TestCase("", 0, false)]
    public async Task CpuRam_WhenDecimalsAreTyped_ShouldReadThemAsTyped(string typed, int expectedMb, bool accepted)
    {
        await using var dialog = await RenderAsync<GuestCpuRamDialog>(OnGuest(memoryMb: 2048));
        await dialog.InvokeAsync("OpenAsync", false);
        dialog.SetField("_MemoryGb", typed);

        Assert.That(((GuestConfigUpdateRequest)dialog.Call("BuildRequest")!).MemoryMb, Is.EqualTo((long?)expectedMb));
        Assert.That(dialog.Call("get_Invalid") is null, Is.EqualTo(accepted), "an emptied field, or a number half typed, is never sent");
    }

    [Test]
    public async Task CpuRam_WhenDynamicRamIsTicked_ShouldAskItsMinimumAndSendEverythingAtOnce()
    {
        var parameters = OnGuest(cores: 2, memoryMb: 4096);
        parameters["Cpu"] = new GuestCpuTypeDto("x86-64-v2-AES", "x86-64-v3", 2, new CpuChoiceDto { Best = "x86-64-v3", Hosts = 2, Choices = ["x86-64-v2-AES", "x86-64-v3"] });
        parameters["Balloon"] = new GuestBalloonDto(BalloonState.Disabled, 4096, 0, 2048, 0, null, 5);
        await using var dialog = await RenderAsync<GuestCpuRamDialog>(parameters);
        await dialog.InvokeAsync("OpenAsync", false);
        var closed = dialog.Html;
        var untouched = (GuestConfigUpdateRequest)dialog.Call("BuildRequest")!;

        dialog.SetField("_Type", "x86-64-v3");
        await dialog.InvokeAsync("SetDynamic", true);
        var request = (GuestConfigUpdateRequest)dialog.Call("BuildRequest")!;

        Assert.Multiple(() =>
        {
            Assert.That(closed, Does.Contain("cpuram-type").And.Not.Contain("cpuram-minimum"), "the minimum only shows once the dynamic RAM is ticked");
            Assert.That((untouched.CpuType, untouched.BalloonMb), Is.EqualTo(((string?)null, (long?)null)), "nothing typed, nothing sent");
            Assert.That(dialog.Html, Does.Contain("cpuram-minimum"));
            Assert.That((request.CpuType, request.BalloonMb, request.MemoryMb), Is.EqualTo(("x86-64-v3", (long?)2048, (long?)null)));
            Assert.That(dialog.Call("get_Invalid"), Is.Null);
        });

        dialog.SetField("_MemoryGb", "1");
        Assert.That(dialog.Call("get_Invalid"), Is.Not.Null, "a minimum above the RAM is refused as soon as typed");

        dialog.SetField("_AdvancedOpen", false);
        var opened = dialog.Call("get_AdvancedShown");
        dialog.SetField("_MinimumGb", "0.5");
        Assert.That((opened, dialog.Call("get_AdvancedShown")), Is.EqualTo(((object)true, (object)true)), "the field does not go away while it is typed");
    }

    [Test]
    public async Task CpuRam_WhenAdvancedIsFolded_ShouldSayWhatItHoldsAndSendItsSettingsWithTheRest()
    {
        var parameters = OnGuest(cores: 2, memoryMb: 4096);
        parameters["Guest"] = (GuestDetailDto)parameters["Guest"]! with { CpuLimit = 1.5 };
        parameters["Balloon"] = new GuestBalloonDto(BalloonState.Active, 4096, 1024, 2048, 0, null, 5);
        await using var dialog = await RenderAsync<GuestCpuRamDialog>(parameters);
        await dialog.InvokeAsync("OpenAsync", false);
        var folded = dialog.Html;
        var untouched = (GuestConfigUpdateRequest)dialog.Call("BuildRequest")!;
        dialog.SetField("_Limit", "");
        dialog.SetField("_Units", "200");
        dialog.SetField("_Shares", "2000");
        var request = (GuestConfigUpdateRequest)dialog.Call("BuildRequest")!;
        dialog.SetField("_Limit", "two");

        Assert.Multiple(() =>
        {
            Assert.That(folded, Does.Contain("dat-pill").And.Not.Contain("cpuram-limit"));
            Assert.That((untouched.CpuLimit, untouched.CpuUnits, untouched.MemoryShares), Is.EqualTo(((double?)null, (int?)null, (int?)null)), "nothing typed, nothing sent");
            Assert.That((request.CpuLimit, request.CpuUnits, request.MemoryShares), Is.EqualTo(((double?)0, (int?)200, (int?)2000)), "an emptied limit is no limit");
            Assert.That(dialog.Call("get_Invalid"), Is.Not.Null, "a limit that is not a number");
        });
    }

    [TestCase("_Units", "1.5", false)]
    [TestCase("_Shares", "-5", false)]
    [TestCase("_Units", "", true)]
    public async Task CpuRam_WhenAWeightIsNotAWholeNumber_ShouldRefuseItInsteadOfChangingIt(string field, string typed, bool accepted)
    {
        var parameters = OnGuest(cores: 2, memoryMb: 4096);
        parameters["Balloon"] = new GuestBalloonDto(BalloonState.Active, 4096, 1024, 2048, 0, null, 5);
        await using var dialog = await RenderAsync<GuestCpuRamDialog>(parameters);
        await dialog.InvokeAsync("OpenAsync", false);
        dialog.SetField(field, typed);

        Assert.That(dialog.Call("get_Invalid") is null, Is.EqualTo(accepted));
    }

    [TestCase("0", false)]
    [TestCase("2048", true)]
    public async Task CpuRam_WhenTheDynamicRamWaitsForARestart_ShouldShowWhatWasAsked(string waiting, bool ticked)
    {
        var parameters = OnGuest(cores: 2, memoryMb: 4096);
        parameters["Guest"] = (GuestDetailDto)parameters["Guest"]! with { PendingConfig = new PendingConfigDto { Changes = [new PendingConfigItem("balloon", ticked ? "0" : "1024", waiting, false)] } };
        parameters["Balloon"] = new GuestBalloonDto(ticked ? BalloonState.Disabled : BalloonState.Active, 4096, ticked ? 0 : 1024, 2048, 0, null, 5);
        await using var dialog = await RenderAsync<GuestCpuRamDialog>(parameters);
        await dialog.InvokeAsync("OpenAsync", false);

        Assert.That((dialog.Field<bool>("_Dynamic"), ((GuestConfigUpdateRequest)dialog.Call("BuildRequest")!).BalloonMb), Is.EqualTo((ticked, (long?)null)), "nothing typed, nothing sent");
    }

    [Test]
    public async Task CpuRam_WhenTheMinimumWasSetBelowTheFloorInProxmox_ShouldStillChangeTheCores()
    {
        var parameters = OnGuest(cores: 2, memoryMb: 4096);
        parameters["Balloon"] = new GuestBalloonDto(BalloonState.Active, 4096, 128, 2048, 0, null, 5);
        await using var dialog = await RenderAsync<GuestCpuRamDialog>(parameters);
        await dialog.InvokeAsync("OpenAsync", false);
        dialog.SetField("_Cores", 4);
        var kept = dialog.Call("get_Invalid");
        dialog.SetField("_MinimumGb", "0.1");

        Assert.Multiple(() =>
        {
            Assert.That(kept, Is.Null);
            Assert.That(dialog.Call("get_Invalid"), Is.EqualTo(string.Format(global::System.Globalization.CultureInfo.CurrentCulture, global::Entities.Resources.Messages.Balloon_MinimumRange, 256, 4096)), "a new one below the floor stays refused, with the RAM of this VM");
        });
    }

    [Test]
    public async Task CpuRam_WhenTheMinimumIsTheWholeRam_ShouldBringItDownWithTheRam()
    {
        var parameters = OnGuest(cores: 2, memoryMb: 4096);
        parameters["Balloon"] = new GuestBalloonDto(BalloonState.NoMargin, 4096, 4096, 2048, 0, null, 5);
        await using var dialog = await RenderAsync<GuestCpuRamDialog>(parameters);
        await dialog.InvokeAsync("OpenAsync", false);
        var untouched = (GuestConfigUpdateRequest)dialog.Call("BuildRequest")!;
        dialog.SetField("_MemoryGb", "2");
        var lowered = (GuestConfigUpdateRequest)dialog.Call("BuildRequest")!;
        dialog.SetField("_MemoryGb", "8");
        var raised = (GuestConfigUpdateRequest)dialog.Call("BuildRequest")!;

        Assert.Multiple(() =>
        {
            Assert.That(untouched.BalloonMb, Is.Null);
            Assert.That((lowered.MemoryMb, lowered.BalloonMb), Is.EqualTo(((long?)2048, (long?)2048)));
            Assert.That((raised.MemoryMb, raised.BalloonMb), Is.EqualTo(((long?)8192, (long?)null)));
        });
    }

    [TestCase("5", 5, true)]
    [TestCase("1.5", -1, false)]
    public async Task DiskGrowth_WhenNotAWholeNumber_ShouldBeRefused(string typed, int expectedGb, bool accepted)
    {
        await using var window = await RenderAsync<GuestDisksDialog>(OnGuest());
        await window.InvokeAsync("SetGrow", "scsi0", typed);

        var request = (GuestConfigUpdateRequest)window.Call("BuildRequest")!;

        Assert.That(request.DiskResizes.Select(d => d.AddGb), Is.EqualTo(new[] { expectedGb }));
        Assert.That(global::Entities.Validation.ProxmoxValidator.GuestConfig(request) is null, Is.EqualTo(accepted));
    }

    [Test]
    public async Task RestoreOver_WhenTheVmHasSnapshots_ShouldNameThem()
    {
        _Api.GetSnapshotsAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<SnapshotDto>>.Ok([new SnapshotDto { Name = "before-upgrade" }]));
        _Api.GetSnapshotsAsync("dc1", 102, Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<SnapshotDto>>.Ok([]));
        _Api.GetSnapshotsAsync("dc1", 103, Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<SnapshotDto>>.Fail("TIMEOUT", "unreadable"));

        async Task<string> NoteAsync(int vmId)
        {
            await using var note = await RenderAsync<SnapshotsLostNote>(new() { ["DatacenterId"] = "dc1", ["VmId"] = vmId });
            return note.Html;
        }

        Assert.That(await NoteAsync(101), Does.Contain("before-upgrade"));
        Assert.That(await NoteAsync(102), Is.Empty.Or.Not.Contain("<span"));
        Assert.That(await NoteAsync(103), Does.Contain("<span"), "unreadable: said all the same");
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task KeptOriginal_ShouldOfferTheReturnAndNeverSayThatTheCopyRuns(bool keptOnSource)
    {
        _Api.GetRelocationsOfJobAsync("job-1", Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<RelocationDto>>.Ok([new RelocationDto
        {
            Id = 1, SourceId = "dc1", SourceName = "Labo", DestinationId = "dc2", DestinationName = "Solo", Name = "web", VmId = 101, TargetVmId = 101,
            State = keptOnSource ? RelocationState.Done : RelocationState.Returned, KeptOnSource = keptOnSource,
            StartedAt = DateTimeOffset.UtcNow.AddMinutes(-9), FinishedAt = DateTimeOffset.UtcNow.AddMinutes(-3).AddSeconds(-20), ReminderAt = DateTimeOffset.UtcNow.AddDays(7)
        }]));
        await using var line = await RenderAsync<RelocationKeptLine>(new() { ["JobId"] = "job-1" });

        Assert.That(line.Html, Does.Contain("gardée depuis 3 min").And.Not.Contain("tourne"));
        Assert.That(line.Html.Contains("Revenir à Labo", StringComparison.Ordinal), Is.EqualTo(keptOnSource));
        Assert.That(line.Html.Contains("Supprimer l&#x27;originale", StringComparison.Ordinal) || line.Html.Contains("Supprimer l'originale", StringComparison.Ordinal),
            Is.EqualTo(keptOnSource), "after a return, the VM to delete is the copy");
        Assert.That(line.Html.Contains("Supprimer la copie", StringComparison.Ordinal), Is.EqualTo(!keptOnSource));
    }

    /// <summary>Plan of the move of VMs 101… to a datacenter: two nodes, each with its own storage.</summary>
    private static RelocationPlanDto PlanOf(RelocationPlanRequest asked)
    {
        var (destination, node) = (asked.DestinationId ?? "dc2", asked.Node ?? "node1");
        return new RelocationPlanDto
        {
            SourceId = "dc1", SourceName = "Labo", DestinationId = destination, Mode = RelocationMode.Direct, Nodes = ["node1", "node2"], Node = node,
            Destinations =
            [
                new RelocationDestinationDto { Id = "dc2", Name = "Solo", Protection = DatacenterProtection.Test, Mode = RelocationMode.Direct },
                new RelocationDestinationDto { Id = "dc3", Name = "Duo", Protection = DatacenterProtection.Test, Mode = RelocationMode.Direct }
            ],
            Storages = [$"{destination}-{node}"], Storage = $"{destination}-{node}",
            Guests = [.. asked.Targets.Select(t => new RelocationGuestDto { VmId = t.VmId, Name = t.Name ?? "" })]
        };
    }

    /// <summary>Window opened on these VMs; the readings answer at once until a test holds them.</summary>
    private async Task<ComponentHarness<RelocationDialog>> RelocationAsync(int guests)
    {
        _Api.GetRelocationPlanAsync(Arg.Any<RelocationPlanRequest>(), Arg.Any<CancellationToken>())
            .Returns(c => ApiResponse<RelocationPlanDto>.Ok(PlanOf(c.Arg<RelocationPlanRequest>())));
        _Api.CheckRelocationAsync(Arg.Any<RelocationIpCheckRequest>(), Arg.Any<CancellationToken>()).Returns(c => Checked(c.Arg<RelocationIpCheckRequest>()));
        foreach (var id in new[] { "dc2", "dc3" })
            _Api.GetDatacenterAsync(id, Arg.Any<CancellationToken>()).Returns(ApiResponse<DatacenterDto>.Ok(new DatacenterDto
            {
                Id = id, Name = id, ApiUrl = "https://pve.test:8006", TokenId = "wilco@pve!t", Protection = DatacenterProtection.Test, Arming = new ArmingStatusDto { IsArmed = true }
            }));
        _Api.RelocateAsync(Arg.Any<RelocateRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<JobDto>.Fail("X", "refused"));
        var first = ((GuestDetailDto)OnGuest()["Guest"]).Summary;
        return await RenderAsync<RelocationDialog>(new()
        {
            ["Source"] = _Labo, ["Guests"] = (IReadOnlyList<GuestSummary>)[.. Enumerable.Range(0, guests).Select(i => first with { VmId = 101 + i, Name = $"vm{101 + i}" })]
        });
    }

    /// <summary>Every number asked for is free; without one, the VM keeps its own.</summary>
    private static ApiResponse<RelocationCheckDto> Checked(RelocationIpCheckRequest asked) => ApiResponse<RelocationCheckDto>.Ok(new RelocationCheckDto
    {
        VmIds = [.. asked.VmIds.Select(v => new RelocationVmIdVerdictDto { VmId = v.VmId, TargetVmId = v.TargetVmId ?? v.VmId })]
    });

    private List<RelocateRequest> Relocated() =>
        [.. _Api.ReceivedCalls().Where(c => c.GetMethodInfo().Name == nameof(IProxmoxApiClient.RelocateAsync)).Select(c => (RelocateRequest)c.GetArguments()[0]!)];

    [TestCase("number", "Déménager vers Solo", "dc2", "node1", 913)]
    [TestCase("destination", "Déménager vers Duo", "dc3", "node1", 101)]
    [TestCase("node", "Déménager vers Solo", "dc2", "node2", 101)]
    public async Task Relocation_WhenClickedBeforeTheNewChoiceIsRead_ShouldSendNothingThenTheNewChoice(string changed, string button, string destination, string node, int number)
    {
        await using var dialog = await RelocationAsync(1);
        await dialog.InvokeAsync("ShowAsync");
        var reading = new TaskCompletionSource();
        _Api.GetRelocationPlanAsync(Arg.Any<RelocationPlanRequest>(), Arg.Any<CancellationToken>()).Returns(async c =>
        {
            var asked = c.Arg<RelocationPlanRequest>();
            await reading.Task;
            return ApiResponse<RelocationPlanDto>.Ok(PlanOf(asked));
        });
        _Api.CheckRelocationAsync(Arg.Any<RelocationIpCheckRequest>(), Arg.Any<CancellationToken>()).Returns(async c =>
        {
            var asked = c.Arg<RelocationIpCheckRequest>();
            await reading.Task;
            return Checked(asked);
        });
        var plan = dialog.Field<RelocationPlanDto>("_Plan")!;
        var change = changed switch
        {
            "number" => dialog.Start("SetVmIdAsync", plan.Guests[0], "913"),
            "destination" => dialog.Start("PickDestinationAsync", plan.Destinations[1]),
            _ => dialog.Start("PickNodeAsync", "node2")
        };

        // The click is already on its way when the button is greyed out.
        await dialog.InvokeAsync("RelocateAsync");
        Assert.That(Relocated(), Is.Empty, "the choice shown is not the one that was read");

        reading.SetResult();
        await change;
        await dialog.ClickAsync(button);

        var sent = Relocated().Single();
        Assert.That((sent.DestinationId, sent.Node, sent.Storage, sent.VmIds.Single().TargetVmId), Is.EqualTo((destination, node, $"{destination}-{node}", (int?)number)));
    }

    [TestCase(1, null)]
    [TestCase(2, null)]
    [TestCase(1, "opening")]
    [TestCase(1, "destination")]
    [TestCase(2, "destination")]
    public async Task Relocation_WhenThePlanIsRead_ShouldLetTheMoveStart(int guests, string? failure)
    {
        await using var dialog = await RelocationAsync(guests);
        var unread = ApiResponse<RelocationPlanDto>.Fail("TIMEOUT", "unreadable");
        if (failure == "opening")
            _Api.GetRelocationPlanAsync(Arg.Any<RelocationPlanRequest>(), Arg.Any<CancellationToken>())
                .Returns(_ => unread, c => ApiResponse<RelocationPlanDto>.Ok(PlanOf(c.Arg<RelocationPlanRequest>())));
        await dialog.InvokeAsync("ShowAsync");
        var name = failure == "destination" ? "Duo" : "Solo";
        if (failure == "destination")
        {
            _Api.GetRelocationPlanAsync(Arg.Any<RelocationPlanRequest>(), Arg.Any<CancellationToken>())
                .Returns(_ => unread, c => ApiResponse<RelocationPlanDto>.Ok(PlanOf(c.Arg<RelocationPlanRequest>())));
            await dialog.InvokeAsync("PickDestinationAsync", dialog.Field<RelocationPlanDto>("_Plan")!.Destinations[1]);
            await dialog.InvokeAsync(guests == 1 ? "RelocateAsync" : "NextAsync");
            Assert.That(Relocated(), Is.Empty, "the plan shown is still the one of the other destination");
            Assert.That(dialog.DisabledButtons(guests == 1 ? "Déménager vers Solo" : "Suivant"), Is.EqualTo(new[] { true }));
        }

        // "Retry" of the error, as the window asks for it.
        if (failure is not null)
            await dialog.InvokeAsync("LoadAsync", dialog.Field<string>("_DestinationId"), dialog.Field<string>("_Node"));
        if (guests > 1)
            await dialog.ClickAsync("Suivant");
        await dialog.ClickAsync(guests == 1 ? $"Déménager vers {name}" : $"Déménager les {guests} VM");

        var sent = Relocated().Single();
        Assert.That((sent.DestinationId, sent.VmIds.Count), Is.EqualTo((failure == "destination" ? "dc3" : "dc2", guests)));
    }

    [TestCase(true, "Supprimer l'originale", "Revenir à Labo")]
    [TestCase(false, "Revenir à Labo", "Supprimer l'originale")]
    public async Task RelocationEnd_ShouldOnlyDeleteOrGoBackOnceConfirmed(bool deletes, string action, string other)
    {
        _Api.DeleteKeptRelocationsAsync(Arg.Any<RelocationIdsRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<JobDto>.Fail("X", "refused"));
        _Api.ReturnRelocationsAsync(Arg.Any<RelocationIdsRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<JobDto>.Fail("X", "refused"));
        await using var dialog = await RenderAsync<RelocationDialog>(new()
        {
            ["Source"] = _Labo, ["Guests"] = (IReadOnlyList<GuestSummary>)[((GuestDetailDto)OnGuest()["Guest"]).Summary]
        });
        dialog.SetField("_Phase", Enum.Parse(dialog.Instance.GetType().GetNestedType("RelocationPhase", System.Reflection.BindingFlags.NonPublic)!, "Progress"));
        dialog.SetField("_Job", new JobDto
        {
            Id = "job-1", Tool = ToolIds.Relocation, Title = "web", DatacenterId = "dc1", DatacenterName = "Labo", RequestedBy = "tester@example.com", State = JobState.Ok,
            Steps = [new JobStepDto { Index = 0, Label = "web", State = JobState.Ok }]
        });
        dialog.SetField("_Rows", (IReadOnlyList<RelocationDto>)[new RelocationDto
        {
            Id = 7, SourceId = "dc1", SourceName = "Labo", DestinationId = "dc2", DestinationName = "Solo", Name = "web", VmId = 101, TargetVmId = 101,
            State = RelocationState.Done, KeptOnSource = true, StartedAt = DateTimeOffset.UtcNow.AddMinutes(-9), FinishedAt = DateTimeOffset.UtcNow.AddMinutes(-3),
            ReminderAt = DateTimeOffset.UtcNow.AddDays(7)
        }]);
        dialog.SetField("_ArmingReady", true);

        await dialog.ClickAsync(action);
        var asked = (Mine: dialog.DisabledButtons(action), Other: dialog.DisabledButtons(other), Sent: Sent());
        await dialog.ClickAsync("Annuler");
        var cancelled = (Mine: dialog.DisabledButtons(action), Other: dialog.DisabledButtons(other), Sent: Sent());
        await dialog.ClickAsync(action);
        await dialog.ClickAsync(action);

        Assert.Multiple(() =>
        {
            Assert.That(asked.Mine, Is.EqualTo(new[] { true, false }), "the button clicked stays in its place, disabled: a second click there does nothing");
            Assert.That(asked.Other, Is.EqualTo(new[] { true }));
            Assert.That(asked.Sent, Is.Zero, "the first click only asks");
            Assert.That(cancelled.Mine, Is.EqualTo(new[] { false }));
            Assert.That(cancelled.Other, Is.EqualTo(new[] { false }));
            Assert.That(cancelled.Sent, Is.Zero);
            Assert.That(Sent(), Is.EqualTo(1));
        });
        _ = _Api.Received(deletes ? 1 : 0).DeleteKeptRelocationsAsync(Arg.Is<RelocationIdsRequest>(r => r.Ids.Single() == 7), Arg.Any<CancellationToken>());
        _ = _Api.Received(deletes ? 0 : 1).ReturnRelocationsAsync(Arg.Is<RelocationIdsRequest>(r => r.Ids.Single() == 7), Arg.Any<CancellationToken>());

        int Sent() => _Api.ReceivedCalls().Count(c => c.GetMethodInfo().Name is nameof(IProxmoxApiClient.DeleteKeptRelocationsAsync) or nameof(IProxmoxApiClient.ReturnRelocationsAsync));
    }

    [Test]
    public async Task TagsPool_WhenThePoolChangedElsewhere_ShouldOnlySendTheTags()
    {
        _Api.GetGuestPoolTagsOptionsAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(ApiResponse<GuestPoolTagsOptionsDto>.Ok(new GuestPoolTagsOptionsDto()));
        _Api.SetGuestTagsAsync("dc1", 101, Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<OperationResult>.Ok(new OperationResult()));
        _Api.SetGuestPoolAsync("dc1", 101, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<OperationResult>.Ok(new OperationResult()));
        await using var dialog = await RenderAsync<GuestTagsPoolDialog>(OnGuest(pool: "client-a", tags: "web"));
        await dialog.InvokeAsync("ShowAsync");
        dialog.SetField("_Tags", (IReadOnlyList<string>)["web", "prod"]);

        await dialog.SetParametersAsync(OnGuest(pool: "client-b", tags: "web"));
        await dialog.InvokeAsync("SaveAsync");

        _ = _Api.Received(1).SetGuestTagsAsync("dc1", 101, Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>());
        _ = _Api.DidNotReceiveWithAnyArgs().SetGuestPoolAsync(default!, default, default!, default);
    }

    [Test]
    public async Task AppPlan_WhenAValueChangedMeanwhile_ShouldBeDropped()
    {
        _Api.GetAppInstallChoicesAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(ApiResponse<AppInstallChoicesDto>.Ok(new AppInstallChoicesDto
        {
            SignedPlan = true, Templates = [new AppTemplateLaunchDto { Key = "app", Name = "App", Parameters = [new AppTemplateParameter { Name = "version", Default = "1" }] }]
        }));
        var plan = new TaskCompletionSource<ApiResponse<AppInstallPlanDto>>();
        _Api.PlanAppInstallAsync(Arg.Any<AppInstallRequest>(), Arg.Any<CancellationToken>()).Returns(plan.Task);
        await using var dialog = await RenderAsync<AppInstallDialog>(OnGuest());
        await dialog.InvokeAsync("ShowAsync");
        var preparing = dialog.Start("PlanAsync");

        await dialog.InvokeAsync("SetValue", "version", "2");
        plan.SetResult(ApiResponse<AppInstallPlanDto>.Ok(new AppInstallPlanDto { PlanId = "p1" }));
        await preparing;

        Assert.Multiple(() =>
        {
            Assert.That(dialog.Field<AppInstallPlanDto>("_Plan"), Is.Null, "plan de l'ancienne valeur");
            Assert.That(dialog.Field<bool>("_Busy"), Is.False);
        });
    }

    [Test]
    public async Task Delete_WhenTheBackupsAreTickedAgain_ShouldWaitForThePbsServerAgain()
    {
        await using var dialog = await RenderAsync<GuestDeleteDialog>();
        dialog.SetField("_Plan", new GuestDeletePlanDto
        {
            Guests =
            [
                new GuestDeleteItemDto
                {
                    DatacenterId = "dc1", VmId = 101, Name = "vm101",
                    Backups = [new GuestDeleteGroupDto { ServerId = "pbs1", ServerName = "PBS", Datastore = "store", Group = "vm/101" }]
                }
            ]
        });
        var ready = dialog.Field<Dictionary<string, bool>>("_Ready")!;
        ready["pbs1"] = true;

        await dialog.InvokeAsync("ResetReadyAsync");

        Assert.That(ready.GetValueOrDefault("pbs1"), Is.False, "sa carte n'a pas encore relu son armement");
    }

    [Test]
    public async Task NewVm_WhenBackOnContainer_ShouldNotTickTheKeysAgain()
    {
        _Api.GetCloudInitKeysAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<CloudInitTeamKeyDto>>.Ok([]));
        _Api.GetMySshKeysAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<LaboSshKeyDto>>.Ok([]));
        await using var dialog = await RenderAsync<NewVmDialog>(new Dictionary<string, object> { ["Datacenter"] = _Labo });
        var kind = dialog.Instance.GetType().GetField("_Kind", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.FieldType;

        await dialog.InvokeAsync("SelectKind", Enum.Parse(kind, "Lxc"));
        await dialog.InvokeAsync("SelectKind", Enum.Parse(kind, "Vm"));
        await dialog.InvokeAsync("SelectKind", Enum.Parse(kind, "Lxc"));

        _ = _Api.Received(1).GetMySshKeysAsync(Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task NewVm_WhenOpenedAgain_ShouldForgetTheChoicesOfThePreviousCreation()
    {
        _Api.GetNewVmOptionsAsync("dc1", Arg.Any<CancellationToken>()).Returns(ApiResponse<NewVmOptionsDto>.Fail("X", "illisible"));
        await using var dialog = await RenderAsync<NewVmDialog>(new Dictionary<string, object> { ["Datacenter"] = _Labo });
        dialog.SetField("_Dhcp", true);
        dialog.SetField("_DownloadDrivers", true);
        dialog.SetField("_ActionError", ErrorDetail.FromMessage("refus de la fois d'avant"));

        await dialog.InvokeAsync("ShowAsync", null, false, null);

        Assert.Multiple(() =>
        {
            Assert.That(dialog.Field<bool>("_Dhcp"), Is.False);
            Assert.That(dialog.Field<bool>("_DownloadDrivers"), Is.False);
            Assert.That(dialog.Field<ErrorDetail>("_ActionError"), Is.Null);
        });
    }

    // ------------------------------------------------------------------ administration

    [Test]
    public async Task AddProduction_WhenClosedDuringTheCreation_ShouldRevokeTheCommand()
    {
        var created = new TaskCompletionSource<ApiResponse<AjouterProdDto>>();
        _Api.AjouterProdAsync(Arg.Any<AjouterProdRequest>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(created.Task);
        _Api.GetConnecteursAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<ConnecteursDto>.Ok(new ConnecteursDto()));
        await using var dialog = await RenderAsync<AjouterProdDialog>();
        var creating = dialog.Start("CreerAsync");

        await dialog.InvokeAsync("FermeAsync");
        created.SetResult(ApiResponse<AjouterProdDto>.Ok(new AjouterProdDto { Id = "c1", Expire = DateTimeOffset.UtcNow.AddHours(1) }));
        await creating;

        _ = _Api.Received(1).RetirerConnecteurAsync("c1", Arg.Any<CancellationToken>());
        Assert.That(dialog.Field<AjouterProdDto>("_Cree"), Is.Null, "rien ne reste dans une fenêtre fermée");
    }

    [Test]
    public async Task AddProduction_WhenLinked_ShouldSayItAndNoLongerShowTheCommand()
    {
        _Api.AjouterProdAsync(Arg.Any<AjouterProdRequest>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<AjouterProdDto>.Ok(new AjouterProdDto { Id = "c1", Commande = "docker run", Expire = DateTimeOffset.UtcNow.AddHours(1) }));
        _Api.GetConnecteursAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<ConnecteursDto>.Ok(new ConnecteursDto()));
        // The API gives the code only while the link waits.
        _Api.LierConnecteurAsync("c1", Arg.Any<CancellationToken>()).Returns(ApiResponse<ConnecteurDto>.Ok(new ConnecteurDto { Id = "c1", Etat = "Lie" }));
        await using var dialog = await RenderAsync<AjouterProdDialog>();
        await dialog.InvokeAsync("CreerAsync");

        await dialog.InvokeAsync("ValiderAsync");

        Assert.Multiple(() =>
        {
            Assert.That(dialog.Html, Does.Contain("Prod liée"));
            Assert.That(dialog.Html, Does.Not.Contain("docker run"));
            Assert.That(dialog.Html, Does.Not.Contain("Copier la commande"));
        });
    }

    [Test]
    public async Task RecoveryCode_WhenClosedDuringTheCreation_ShouldComeBackWithTheNewCode()
    {
        var created = new TaskCompletionSource<ApiResponse<CoffreSecoursCreeDto>>();
        _Api.GetCoffreSecoursAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<CoffreSecoursEtatDto>.Ok(new CoffreSecoursEtatDto()));
        _Api.CreateCoffreSecoursAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(created.Task);
        await using var card = await RenderAsync<CoffreSecoursCard>();
        await card.InvokeAsync("OpenCreateAsync");
        var creating = card.Start("CreateAsync");

        await card.InvokeAsync("Forget");
        var shown = _Js.Count("dialogHelper.showModal");
        created.SetResult(ApiResponse<CoffreSecoursCreeDto>.Ok(new CoffreSecoursCreeDto { Code = "code-neuf", State = new CoffreSecoursEtatDto { Exists = true } }));
        await creating;

        Assert.Multiple(() =>
        {
            Assert.That(card.Field<string>("_Code"), Is.EqualTo("code-neuf"));
            Assert.That(_Js.Count("dialogHelper.showModal"), Is.EqualTo(shown + 1), "l'ancien code n'ouvre plus rien : le nouveau est montré");
        });
    }

    // ------------------------------------------------------------------ counters of the menu

    [Test]
    public async Task LaboRequests_WhenAnOlderCountArrivesLast_ShouldKeepTheNewerOne()
    {
        var slow = new TaskCompletionSource<ApiResponse<int>>();
        _Api.CountLaboPendingRequestsAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(ApiResponse<int>.Ok(0)), slow.Task, Task.FromResult(ApiResponse<int>.Ok(3)));
        await using var item = await RenderAsync<LaboRequestsNavItem>();

        var first = item.Start("RefreshAsync");
        await item.InvokeAsync("RefreshAsync");
        slow.SetResult(ApiResponse<int>.Ok(7));
        await first;

        Assert.That(item.Field<int>("_Pending"), Is.EqualTo(3));
    }

    [Test]
    public async Task ClientAlerts_WhenAnOlderCountArrivesLast_ShouldKeepTheNewerOne()
    {
        static ApiResponse<ClientAlertsDto> Of(int count) => ApiResponse<ClientAlertsDto>.Ok(new ClientAlertsDto { Items = new ClientAlertItemDto[count] });
        var slow = new TaskCompletionSource<ApiResponse<ClientAlertsDto>>();
        _Api.GetClientAlertsAsync(true, Arg.Any<CancellationToken>()).Returns(slow.Task, Task.FromResult(Of(0)));
        await using var item = await RenderAsync<ClientAlertsNavItem>();

        var first = item.Start("RefreshAsync");
        await item.InvokeAsync("RefreshAsync");
        slow.SetResult(Of(2));
        await first;

        Assert.That(item.Field<int>("_Count"), Is.Zero);
    }
}
