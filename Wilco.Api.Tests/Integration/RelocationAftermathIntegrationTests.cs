using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.FakePve;
using static Wilco.Api.Tests.Integration.RelocationIntegrationTests;
using Loss = Wilco.Api.Tests.Integration.RelocationLossIntegrationTests;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Moving, what remains after a stop: copy whose follow-up was lost, move that nothing runs any more, number or address taken since, kept
///     original that must not start by itself, "Back" run again.
/// </summary>
[TestFixture]
public sealed class RelocationAftermathIntegrationTests
{
    private const string NewIp = "172.22.40.21";
    private static readonly RelocationNicChoice[] _Nics = [new() { VmId = VmId, Key = "net0", Network = "vnet40", Ip = NewIp }];
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task Answer_WhenTheFollowUpOfTheCopyWasLost_ShouldNotCopyTwice()
    {
        var (factory, client, paris, lyon) = await DirectAsync();
        factory.FakePveState.HideCopyTasks(true);
        var job = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations", Request(paris, lyon))).Id);
        Assert.That(job.IsWaiting, Is.True, Steps(job));
        // The copy is on arrival: the person must not read that the VM still runs at the departure.
        Assert.That((await RowAsync(client, job)).Reason, Does.Contain($"db-01 est à la fois à {paris.Name}"));
        factory.FakePveState.HideCopyTasks(false);

        var finished = await ResumeAsync(client, job);

        Assert.That(finished.State, Is.EqualTo(JobState.Ok), Steps(finished));
        var arrived = await GuestAsync(factory.CreateFakePve2Client(), VmId);
        Assert.That((arrived.Status, arrived.Config["ipconfig0"]), Is.EqualTo(("running", "ip=172.22.40.21/24,gw=172.22.40.1")));
    }

    [Test]
    public async Task Relocate_WhenTheListIsLateOnACopyThatRuns_ShouldNotStartItAgain()
    {
        var (factory, client, paris, lyon) = await DirectAsync();
        factory.FakePve2State.ListedStopped = VmId;

        var job = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations", Request(paris, lyon))).Id);

        Assert.That(job.State, Is.EqualTo(JobState.Ok), Steps(job));
        Assert.That((await GuestAsync(factory.CreateFakePve2Client(), VmId)).Status, Is.EqualTo("running"));
    }

    [Test]
    public async Task Relocate_WhenTheCopyDoesNotComeBackFromItsRestart_ShouldSayItThenStartItOnResume()
    {
        var (factory, client, paris, lyon) = await DirectAsync();
        // Time left to the VM to come back: the shortest of the setting.
        using var delay = await client.PutAsJsonAsync($"/api/settings/{OperationsSettings.ShutdownTimeoutSeconds.Key}", new SettingUpdateRequest { Value = "10" }, ApiFactory.Json);
        Assert.That(delay.IsSuccessStatusCode, Is.True, await delay.Content.ReadAsStringAsync());
        factory.FakePve2State.RebootStaysOff.Add(VmId);

        var job = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations", Request(paris, lyon))).Id);

        Assert.That(job.IsWaiting, Is.True, Steps(job));
        Assert.That((await RowAsync(client, job)).Reason, Does.StartWith(string.Format(CultureInfo.CurrentCulture, Messages.Relocation_Error_NotBack, "db-01", lyon.Name)));
        var finished = await ResumeAsync(client, job);
        Assert.That(finished.State, Is.EqualTo(JobState.Ok), Steps(finished));
        Assert.That((await GuestAsync(factory.CreateFakePve2Client(), VmId)).Status, Is.EqualTo("running"));
    }

    [Test]
    public async Task Answer_WhenTheResumeFailsToo_ShouldStillSayWhereTheVmIs()
    {
        var (factory, client, paris, lyon) = await ThroughPbsAsync();
        var job = await StoppedOnRestoreAsync(factory, client, paris, lyon);
        factory.FakePve2State.Forget(VmId);
        factory.FakePve2State.FailNextRestoreHalfway();

        await ResumeAsync(client, job);

        var row = await RowAsync(client, job);
        Assert.That(row.State, Is.EqualTo(RelocationState.Failed));
        Assert.That(row.Reason, Does.Contain($"db-01 est à la fois à {paris.Name}"), "copy half made, original stopped");
    }

    [Test]
    public async Task Answer_WhenTheNewAddressWasTakenMeanwhile_ShouldNotStartTheCopyWithIt()
    {
        var (factory, client, paris, lyon) = await ThroughPbsAsync();
        var job = await StoppedOnRestoreAsync(factory, client, paris, lyon);
        factory.FakePve2State.Forget(VmId);
        await CreateAsync(factory.CreateFakePve2Client(), "lyon-pve-01", 5321, "occupant", "vnet40", $"ip={NewIp}/24");

        var finished = await ResumeAsync(client, job);

        Assert.That(finished.State, Is.Not.EqualTo(JobState.Ok), Steps(finished));
        Assert.That(Steps(finished), Does.Contain("occupant"));
        Assert.That((await RowAsync(client, job)).Reason, Does.Contain("occupant").And.Not.Contain(".."), "the reason ends with its own full stop");
    }

    [Test]
    public async Task Relocate_WhenTheKeptAddressIsTakenOnArrival_ShouldRefuse()
    {
        var (factory, client, paris, lyon) = await DirectAsync(replaceVlan30: false, start: false);
        await ConfigureAsync(factory.CreateFakePveClient(), "ipconfig0", "ip=172.22.30.21/24");
        await CreateAsync(factory.CreateFakePve2Client(), "lyon-pve-01", 5321, "occupant", "vnet30", "ip=172.22.30.21/24");

        var response = await client.PostAsJsonAsync("/api/relocations", Request(paris, lyon) with { Nics = [] }, ApiFactory.Json);

        var body = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), body);
        Assert.That(body, Does.Contain("172.22.30.21").Or.Contain("occupant"));
    }

    [Test]
    public async Task Relocate_WhenTheNumberIsHeldByItsOwnCopy_ShouldSayIt()
    {
        var (factory, client, paris, lyon) = await DirectAsync(start: false);
        await CopyByHandAsync(factory);

        var response = await client.PostAsJsonAsync("/api/relocations", Request(paris, lyon), ApiFactory.Json);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That((await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))?.Error?.Message,
            Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Relocation_Error_OwnCopy, VmId, lyon.Name, "db-01")));
    }

    /// <summary>wilco stopped during the copy, Proxmox ended it: another number on arrival would only give the raw refusal of Proxmox.</summary>
    [TestCase(RelocationState.Failed)]
    [TestCase(RelocationState.Returned)]
    public async Task Relocate_WhenTheCopyOfAnEarlierMoveIsThere_ShouldRefuseWhateverTheNumber(RelocationState state)
    {
        var (factory, client, paris, lyon) = await DirectAsync(start: false);
        await AddRowAsync(factory, paris, lyon, state);
        await CopyByHandAsync(factory);

        var response = await client.PostAsJsonAsync("/api/relocations",
            Request(paris, lyon) with { VmIds = [new RelocationVmIdChoice { VmId = VmId, TargetVmId = 5399 }] }, ApiFactory.Json);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That((await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))?.Error?.Message,
            Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Relocation_Error_OwnCopy, VmId, lyon.Name, "db-01")));
    }

    [Test]
    public async Task Plan_WhenTheTokenHoldsItsVmRightsOnTheVmsPathOnly_ShouldOfferTheDirectLink()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeTwoFakePvesAsync(second: o => o with { VmsOnlyPrivileges = ["VM.Allocate"] });
        var client = factory.CreateClient();
        await PrepareAsync(factory);
        var (paris, _) = await DatacentersAsync(client);

        var plan = await client.PostDataAsync<RelocationPlanDto>("/api/relocations/plan",
            new RelocationPlanRequest { Targets = [new GuestTarget { DatacenterId = paris.Id, VmId = VmId }] });

        Assert.That(plan.Destinations.Single().Mode, Is.EqualTo(RelocationMode.Direct), plan.Destinations.Single().Detail);
    }

    [Test]
    public async Task Relocate_WhenTheOriginalStartsWithItsNode_ShouldLeaveThatToTheCopyThenGiveItBackOnReturn()
    {
        var (factory, client, paris, lyon) = await ThroughPbsAsync();
        await ConfigureAsync(factory.CreateFakePveClient(), "onboot", "1");

        var moved = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations", Request(paris, lyon))).Id);
        Assert.That(moved.State, Is.EqualTo(JobState.Ok), Steps(moved));
        Assert.That(await StopsAsync(factory), Is.Empty, "the original is off on purpose");
        var afterMove = await OnbootAsync(factory);
        var row = await RowAsync(client, moved);
        var back = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations/return", new RelocationIdsRequest { Ids = [row.Id] })).Id);
        Assert.That(back.State, Is.EqualTo(JobState.Ok), Steps(back));

        Assert.That((afterMove, await OnbootAsync(factory)), Is.EqualTo((("0", "1"), ("1", "0"))), "(original, copy)");
    }

    [Test]
    public async Task Unlock_WhenTheVmIsTheOriginalOfAMove_ShouldNoLongerStartItWithItsNode()
    {
        var (factory, client, paris, lyon) = await DirectAsync();
        await ConfigureAsync(factory.CreateFakePveClient(), "onboot", "1");
        var moved = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations", Request(paris, lyon))).Id);
        Assert.That(moved.State, Is.EqualTo(JobState.Ok), Steps(moved));
        var original = await GuestAsync(factory.CreateFakePveClient(), VmId);
        Assert.That((original.Lock, original.Config["onboot"]), Is.EqualTo(("migrate", "1")), "only its lock keeps it stopped");

        var unlocked = await client.PostDataAsync<OperationResult>($"/api/datacenters/{paris.Id}/guests/{VmId}/unlock", new { });

        original = await GuestAsync(factory.CreateFakePveClient(), VmId);
        Assert.That((original.Lock, original.Config["onboot"]), Is.EqualTo(((string?)null, "0")));
        Assert.That(unlocked.Done, Does.Contain(lyon.Name));
        var numbers = (await factory.Services.GetRequiredService<IAuditRepository>().QueryAsync(new AuditQuery { PageSize = 20 }, CancellationToken.None)).Items
            .Where(a => a.Action is AuditActions.GuestUnlock or AuditActions.UpdateConfig).Take(2).Select(a => a.OperationNumber).Distinct().ToList();
        Assert.That(numbers, Has.Count.EqualTo(1).And.All.StartsWith("1157"), "one action, one number");
    }

    [Test]
    public async Task Return_WhenRunAgainAfterItStoppedTheCopy_ShouldStillStartTheOriginal()
    {
        var (factory, client, paris, lyon) = await DirectAsync(ssh: false);
        var moved = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations", Request(paris, lyon))).Id);
        Assert.That(moved.State, Is.EqualTo(JobState.Ok), Steps(moved));
        var row = await RowAsync(client, moved);
        // Without the SSH key of the nodes, the original stays locked: the copy is stopped, and nothing runs any more.
        var first = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations/return", new RelocationIdsRequest { Ids = [row.Id] })).Id);
        Assert.That(first.State, Is.EqualTo(JobState.Error), Steps(first));
        Assert.That((await GuestAsync(factory.CreateFakePve2Client(), VmId)).Status, Is.EqualTo("stopped"));
        Assert.That(await StopsAsync(factory), Is.EqualTo(new[] { (lyon.Id, VmId) }), "in the database: a restart of wilco does not forget it");
        var off = $"La copie de {row.Name} à {lyon.Name} est arrêtée et n'est pas redémarrée : relancez le retour, ou ne démarrez qu'une seule des deux.";
        Assert.That(first.Steps.Single().Message, Does.EndWith(off).And.Not.Contain(".."));
        // Nothing to stop this time: it is still this return that left the copy off.
        var again = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations/return", new RelocationIdsRequest { Ids = [row.Id] })).Id);
        Assert.That(again.Steps.Single().Message, Does.EndWith(off));
        await SshAsync(client, paris.Id);

        var second = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations/return", new RelocationIdsRequest { Ids = [row.Id] })).Id);

        Assert.That(second.State, Is.EqualTo(JobState.Ok), Steps(second));
        Assert.That((await GuestAsync(factory.CreateFakePveClient(), VmId)).Status, Is.EqualTo("running"));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Interrupt_WhenTheMoveWaitsAfterItsStop_ShouldStartTheOriginalAgainOrSayItIsOff(bool free)
    {
        var (factory, client, paris, lyon) = await ThroughPbsAsync();
        // A long pause between two readings of the lock: the release is not seen before "Interrupt".
        using var poll = await client.PutAsJsonAsync($"/api/settings/{OperationsSettings.LockWaitPollSeconds.Key}", new SettingUpdateRequest { Value = "60" }, ApiFactory.Json);
        Assert.That(poll.IsSuccessStatusCode, Is.True, await poll.Content.ReadAsStringAsync());
        var state = factory.FakePveState;
        state.Guest(VmId)!.LockOnceStopped = "backup";
        IReadOnlyList<(string, int)>? atTheStop = null;
        state.OnWrite = (_, path) =>
        {
            if (path.EndsWith("/status/shutdown", StringComparison.Ordinal))
                atTheStop ??= Task.Run(() => StopsAsync(factory)).GetAwaiter().GetResult();
            return WriteFault.None;
        };
        var job = await client.PostDataAsync<JobDto>("/api/relocations", Request(paris, lyon));
        var waiting = await client.PollJobAsync(job.Id, 60, j => j.IsFinished || j.Steps.Any(s => s.Watch is not null));
        Assert.That(waiting.IsFinished, Is.False, Steps(waiting));
        state.OnWrite = null;
        if (free)
            state.SetLock(VmId, null);

        using var cancel = await client.PostAsJsonAsync($"/api/jobs/{job.Id}/cancel", new { }, ApiFactory.Json);
        var finished = await client.PollJobAsync(job.Id, 60, j => j.IsFinished);

        var expected = string.Format(CultureInfo.CurrentCulture, free ? Messages.Relocation_Failed_KeptRunning : Messages.Relocation_Interrupted_KeptStopped,
            Messages.SousTaches_WaitInterrupted.TrimEnd('.'), "db-01", paris.Name);
        Assert.That(atTheStop, Is.EqualTo(new[] { (paris.Id, VmId) }), "noted before the stop is sent");
        Assert.That(state.Guest(VmId)!.Status, Is.EqualTo(free ? "running" : "stopped"), Steps(finished));
        Assert.That(finished.Steps.Single().Message, Is.EqualTo(expected));
        Assert.That((await RowAsync(client, finished)).Reason, Is.EqualTo(expected));
        Assert.That(await StopsAsync(factory), Is.EqualTo(new[] { (paris.Id, VmId) }.Where(_ => !free)), "Health names it as long as it is off");
    }

    [Test]
    public async Task Return_WhenWilcoRestartedOnceTheCopyWasStopped_ShouldStartTheOriginalOnlyWhenTheCopyIsReadStopped()
    {
        var (factory, client, paris, lyon) = await DirectAsync();
        var moved = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations", Request(paris, lyon))).Id);
        Assert.That(moved.State, Is.EqualTo(JobState.Ok), Steps(moved));
        var row = await RowAsync(client, moved);
        // What a return cut right after its stop leaves: the copy off, and its note.
        await factory.Services.GetRequiredService<IGuestStopStore>()
            .AddAsync(new GuestStopRecord(lyon.Id, VmId, "db-01", "lyon-pve-01", "gone", DateTimeOffset.UtcNow), CancellationToken.None);
        factory.FakePve2State.Guest(VmId)!.Status = "stopped";
        factory.FakePve2State.UnreadablePath = $"/qemu/{VmId}/status/current";

        var unread = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations/return", new RelocationIdsRequest { Ids = [row.Id] })).Id);
        factory.FakePve2State.UnreadablePath = null;
        var original = (await GuestAsync(factory.CreateFakePveClient(), VmId)).Status;
        var back = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations/return", new RelocationIdsRequest { Ids = [row.Id] })).Id);

        Assert.That((unread.State, original), Is.EqualTo((JobState.Error, "stopped")), Steps(unread));
        Assert.That(unread.Steps.Single().Message, Does.StartWith($"La copie de db-01 à {lyon.Name} est illisible"));
        Assert.That(back.State, Is.EqualTo(JobState.Ok), Steps(back));
        Assert.That((await GuestAsync(factory.CreateFakePveClient(), VmId)).Status, Is.EqualTo("running"));
        Assert.That(await StopsAsync(factory), Is.Empty, "the copy is off on purpose");
    }

    [Test]
    public async Task Return_WhenWilcoRestartedOnceTheOriginalWasStarted_ShouldEndTheReturn()
    {
        var (factory, client, paris, lyon) = await ThroughPbsAsync();
        var moved = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations", Request(paris, lyon))).Id);
        Assert.That(moved.State, Is.EqualTo(JobState.Ok), Steps(moved));
        var row = await RowAsync(client, moved);
        await factory.Services.GetRequiredService<IGuestStopStore>()
            .AddAsync(new GuestStopRecord(lyon.Id, VmId, "db-01", "lyon-pve-01", "gone", DateTimeOffset.UtcNow), CancellationToken.None);
        factory.FakePve2State.Guest(VmId)!.Status = "stopped";
        factory.FakePveState.Guest(VmId)!.Status = "running";

        var back = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations/return", new RelocationIdsRequest { Ids = [row.Id] })).Id);

        Assert.That(back.State, Is.EqualTo(JobState.Ok), Steps(back));
        Assert.That((await RowAsync(client, moved)).State, Is.EqualTo(RelocationState.Returned));
        Assert.That((factory.FakePveState.Guest(VmId)!.Status, factory.FakePve2State.Guest(VmId)!.Status), Is.EqualTo(("running", "stopped")));
        Assert.That(await StopsAsync(factory), Is.Empty);
    }

    [Test]
    public async Task Return_WhenTheOriginalIsNotSeenRunning_ShouldNotEndTheReturn()
    {
        var (factory, client, paris, lyon) = await ThroughPbsAsync();
        var moved = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations", Request(paris, lyon))).Id);
        Assert.That(moved.State, Is.EqualTo(JobState.Ok), Steps(moved));
        var row = await RowAsync(client, moved);
        using var delay = await client.PutAsJsonAsync($"/api/settings/{OperationsSettings.ShutdownTimeoutSeconds.Key}", new SettingUpdateRequest { Value = "10" }, ApiFactory.Json);
        factory.FakePveState.StartStaysOff.Add(VmId);

        var back = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations/return", new RelocationIdsRequest { Ids = [row.Id] })).Id);

        Assert.That(back.State, Is.EqualTo(JobState.Error), Steps(back));
        Assert.That(back.Steps.Single().Message, Does.StartWith(string.Format(CultureInfo.CurrentCulture, Messages.Relocation_Error_NotStarted, "db-01", paris.Name)));
        Assert.That((await RowAsync(client, moved)).State, Is.EqualTo(RelocationState.Done));
        Assert.That(await StopsAsync(factory), Is.EqualTo(new[] { (lyon.Id, VmId) }), "the copy is still named as off");
    }

    [Test]
    public async Task Return_WhenInterruptedOnceTheCopyIsStopped_ShouldSayThatTheCopyIsOff()
    {
        var (factory, client, paris, lyon) = await ThroughPbsAsync();
        var moved = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations", Request(paris, lyon))).Id);
        Assert.That(moved.State, Is.EqualTo(JobState.Ok), Steps(moved));
        var row = await RowAsync(client, moved);
        factory.FakePveState.SetLock(VmId, "backup");
        var job = await client.PostDataAsync<JobDto>("/api/relocations/return", new RelocationIdsRequest { Ids = [row.Id] });
        var waiting = await client.PollJobAsync(job.Id, 60, j => j.IsFinished || j.Steps.Any(s => s.Watch is not null));
        Assert.That(waiting.IsFinished, Is.False, Steps(waiting));

        using var cancel = await client.PostAsJsonAsync($"/api/jobs/{job.Id}/cancel", new { }, ApiFactory.Json);
        var finished = await client.PollJobAsync(job.Id, 60, j => j.IsFinished);

        Assert.That(finished.Steps.Single().Message, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Relocation_Return_CopyOff,
            Messages.SousTaches_WaitInterrupted.TrimEnd('.'), "db-01", lyon.Name)));
        Assert.That(factory.FakePve2State.Guest(VmId)!.Status, Is.EqualTo("stopped"));
    }

    [Test]
    public async Task Return_WhenTheCopyDidNotComeBackFromItsRestart_ShouldStartTheOriginal()
    {
        var (factory, client, paris, lyon) = await DirectAsync();
        using var delay = await client.PutAsJsonAsync($"/api/settings/{OperationsSettings.ShutdownTimeoutSeconds.Key}", new SettingUpdateRequest { Value = "10" }, ApiFactory.Json);
        factory.FakePve2State.RebootStaysOff.Add(VmId);
        var job = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations", Request(paris, lyon))).Id);
        Assert.That(job.IsWaiting, Is.True, Steps(job));
        Assert.That(await StopsAsync(factory), Is.EqualTo(new[] { (lyon.Id, VmId) }));
        using var left = await client.PostAsJsonAsync($"/api/relocations/job/{job.Id}/steps/0/answer", new RelocationAnswerRequest { Resume = false }, ApiFactory.Json);
        await client.PollJobAsync(job.Id, 60, j => j.IsFinished);
        var row = await RowAsync(client, job);

        var back = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations/return", new RelocationIdsRequest { Ids = [row.Id] })).Id);

        Assert.That(back.State, Is.EqualTo(JobState.Ok), Steps(back));
        Assert.That((await GuestAsync(factory.CreateFakePveClient(), VmId)).Status, Is.EqualTo("running"));
        Assert.That(await StopsAsync(factory), Is.Empty);
    }

    [Test]
    public async Task Return_WhenTheCopyCannotShutDownCleanly_ShouldSayTheForcedStop()
    {
        var (factory, client, paris, lyon) = await DirectAsync();
        var moved = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations", Request(paris, lyon))).Id);
        Assert.That(moved.State, Is.EqualTo(JobState.Ok), Steps(moved));
        var row = await RowAsync(client, moved);
        // Paused: Proxmox has no clean shutdown for it.
        factory.FakePve2State.Guest(VmId)!.Status = "paused";

        var back = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations/return", new RelocationIdsRequest { Ids = [row.Id] })).Id);

        Assert.That(back.State, Is.EqualTo(JobState.Ok), Steps(back));
        var journal = await client.GetDataAsync<JobJournalDto>($"/api/jobs/{back.Id}/journal");
        Assert.That(journal.Lines.Select(l => l.Text), Does.Contain(string.Format(CultureInfo.CurrentCulture, Messages.GuestDelete_Forced, "db-01")));
    }

    /// <summary>Under HA, the end of the stop task only says that the request was passed on: the copy still runs, with the same addresses.</summary>
    [Test]
    public async Task Return_WhenTheCopyIsUnderHa_ShouldStartTheOriginalOnlyOnceTheCopyIsSeenStopped()
    {
        var factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await factory.InitializeTwoFakePvesAsync(second: o => o with { HaStopAfter = TimeSpan.FromSeconds(3), HaPickupDelay = TimeSpan.FromSeconds(1) });
        var client = factory.CreateClient();
        await PrepareAsync(factory);
        var (paris, lyon) = await DatacentersAsync(client);
        await SshAsync(client, paris.Id);
        var moved = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations", Request(paris, lyon))).Id);
        Assert.That(moved.State, Is.EqualTo(JobState.Ok), Steps(moved));
        var row = await RowAsync(client, moved);
        factory.FakePve2State.SetHa($"vm:{VmId}", "started", null, create: true);
        string? copyAtTheStart = null;
        factory.FakePveState.OnWrite = (_, path) =>
        {
            if (path.EndsWith("/status/start", StringComparison.Ordinal))
                copyAtTheStart ??= Task.Run(() => GuestAsync(factory.CreateFakePve2Client(), VmId)).GetAwaiter().GetResult().Status;
            return WriteFault.None;
        };

        var back = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations/return", new RelocationIdsRequest { Ids = [row.Id] })).Id);
        factory.FakePveState.OnWrite = null;

        Assert.That(back.State, Is.EqualTo(JobState.Ok), Steps(back));
        Assert.That(copyAtTheStart, Is.EqualTo("stopped"), "état de la copie quand l'originale démarre");
        Assert.That((await GuestAsync(factory.CreateFakePveClient(), VmId)).Status, Is.EqualTo("running"));
    }

    [TestCase(RelocationState.Pending)]
    [TestCase(RelocationState.Running)]
    public async Task ByJob_WhenNothingRunsTheMoveAnyMore_ShouldEndItWithoutOfferingToDeleteAnything(RelocationState state)
    {
        var (factory, client, paris, lyon) = await DirectAsync(start: false);
        // Cut while running: the copy seen on arrival may be half made.
        if (state == RelocationState.Running)
            await CopyByHandAsync(factory);
        var id = await AddRowAsync(factory, paris, lyon, state);

        var row = (await client.GetDataAsync<IReadOnlyList<RelocationDto>>("/api/relocations/job/gone")).Single();
        var kept = await client.GetDataAsync<IReadOnlyList<RelocationDto>>("/api/relocations/kept");
        var delete = await client.PostAsJsonAsync("/api/relocations/delete-kept", new RelocationIdsRequest { Ids = [id] }, ApiFactory.Json);

        var expected = state == RelocationState.Pending
            ? string.Format(CultureInfo.CurrentCulture, Messages.Relocation_Failed_Kept, Messages.Jobs_StepInterrupted, "db-01", paris.Name)
            : string.Format(CultureInfo.CurrentCulture, Messages.Relocation_Failed_Unknown, Messages.Jobs_StepInterrupted, "db-01", paris.Name, lyon.Name);
        Assert.Multiple(() =>
        {
            Assert.That((row.State, row.Reason, row.ReminderAt), Is.EqualTo((RelocationState.Failed, expected, (DateTimeOffset?)null)));
            Assert.That(row.FinishedAt, Is.Not.Null);
            Assert.That(kept, Is.Empty);
            Assert.That(delete.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        });
    }

    [Test]
    public async Task Kept_WhenTheMoveFailedAfterItsWholeCopyArrived_ShouldListTheOriginalAndAllowItsReturn()
    {
        var factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await factory.InitializeTwoFakePvesAsync(second: o => o with { DeniedPrivileges = ["VM.Config.Cloudinit"] });
        var client = factory.CreateClient();
        await PrepareAsync(factory);
        var (paris, lyon) = await DatacentersAsync(client);
        await SshAsync(client, paris.Id);
        var job = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations", Request(paris, lyon))).Id);
        Assert.That(job.IsWaiting, Is.True, Steps(job));
        await client.PostAsJsonAsync($"/api/relocations/job/{job.Id}/steps/0/answer", new RelocationAnswerRequest { Resume = false }, ApiFactory.Json);
        await client.PollJobAsync(job.Id, 60, j => j.IsFinished);

        var kept = await client.GetDataAsync<IReadOnlyList<RelocationDto>>("/api/relocations/kept");

        Assert.That(kept.Select(r => (r.KeptDatacenterId, r.KeptVmId, r.State)), Is.EqualTo(new[] { (paris.Id, VmId, RelocationState.Failed) }));
        var back = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations/return", new RelocationIdsRequest { Ids = [kept[0].Id] })).Id);
        Assert.That(back.State, Is.EqualTo(JobState.Ok), Steps(back));
        Assert.That((await GuestAsync(factory.CreateFakePveClient(), VmId)).Status, Is.EqualTo("running"));
    }

    [Test]
    public async Task Power_WhenTheKeptOriginalIsStartedWhileItsCopyRuns_ShouldRefuse()
    {
        var (factory, client, paris, lyon) = await ThroughPbsAsync();
        var moved = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations", Request(paris, lyon))).Id);
        Assert.That(moved.State, Is.EqualTo(JobState.Ok), Steps(moved));
        var guests = factory.Services.GetRequiredService<Wilco.Api.Services.IGuestOperationsService>();

        // The way of every start: page of the VM, plan, start of the cluster, client portal.
        var refusal = await Assert.CatchAsync<Wilco.Api.Exceptions.ApiException>(() => guests.PowerAsync(paris.Id, VmId, PowerAction.Start, Wilco.Api.Auth.AppUser.System, CancellationToken.None));

        Assert.That(refusal!.Message, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Relocation_Error_TwinRuns, "db-01", lyon.Name, paris.Name)));
        Assert.That((await GuestAsync(factory.CreateFakePveClient(), VmId)).Status, Is.EqualTo("stopped"));
    }

    [Test]
    public async Task Power_WhenTheCopyIsStartedWhileTheOriginalRuns_ShouldRefuse()
    {
        var (factory, client, paris, lyon) = await ThroughPbsAsync();
        var moved = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations", Request(paris, lyon))).Id);
        Assert.That(moved.State, Is.EqualTo(JobState.Ok), Steps(moved));
        // A return stopped the copy then failed; the original was started by hand.
        factory.FakePve2State.Guest(VmId)!.Status = "stopped";
        factory.FakePveState.Guest(VmId)!.Status = "running";
        var guests = factory.Services.GetRequiredService<Wilco.Api.Services.IGuestOperationsService>();

        var refusal = await Assert.CatchAsync<Wilco.Api.Exceptions.ApiException>(() => guests.PowerAsync(lyon.Id, VmId, PowerAction.Start, Wilco.Api.Auth.AppUser.System, CancellationToken.None));

        Assert.That(refusal!.Message, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Relocation_Error_TwinRuns, "db-01", paris.Name, lyon.Name)));
        Assert.That(factory.FakePve2State.Guest(VmId)!.Status, Is.EqualTo("stopped"));
    }

    [Test]
    public async Task HealthStart_WhenTheCopyCannotBeRead_ShouldLeaveTheOriginalOff()
    {
        var (factory, client, paris, lyon) = await DirectAsync(start: false);
        // wilco cut once the copy was started: the note of the original is still there.
        await CopyByHandAsync(factory);
        factory.FakePve2State.Guest(VmId)!.Status = "running";
        await AddRowAsync(factory, paris, lyon, RelocationState.Failed);
        var stops = factory.Services.GetRequiredService<IGuestStopStore>();
        await stops.AddAsync(new GuestStopRecord(paris.Id, VmId, "db-01", "pve-node-01", "gone", DateTimeOffset.UtcNow), CancellationToken.None);
        var fix = ActivatorUtilities.CreateInstance<Wilco.Api.Services.GuestLeftOffFix>(factory.Services);
        var context = new Wilco.Api.Services.HealthFixContext(Wilco.Api.Auth.AppUser.System, paris.Id, new HealthFindingDto
        {
            Category = "VM", Title = "t", Check = Wilco.Api.Services.HealthCheckIds.GuestLeftOff, Subject = VmId.ToString(CultureInfo.InvariantCulture)
        });
        factory.FakePve2State.UnreadablePath = $"/qemu/{VmId}/status/current";

        var refusal = await Assert.CatchAsync<Wilco.Api.Exceptions.ApiException>(() => fix.ApplyAsync(context, CancellationToken.None));
        factory.FakePve2State.UnreadablePath = null;

        Assert.That(refusal!.Message, Does.StartWith($"db-01 à {lyon.Name} est illisible"));
        Assert.That(factory.FakePveState.Guest(VmId)!.Status, Is.EqualTo("stopped"));
        var audit = await client.GetDataAsync<AuditPage>($"/api/audit?action={AuditActions.FromPower(PowerAction.Start)}");
        Assert.That(audit.Items.Any(e => !e.Success && e.Details!.Contains("illisible", StringComparison.Ordinal)), Is.True, "the refusal is audited, like that of the button");
    }

    [Test]
    public async Task Power_WhenTheMoveWasCutAndItsCopyRuns_ShouldNotStartTheOriginal()
    {
        var (factory, client, paris, lyon) = await DirectAsync(start: false);
        // wilco stopped during the copy, Proxmox finished it alone: the copy runs, the move is known as failed.
        await CopyByHandAsync(factory);
        await AddRowAsync(factory, paris, lyon, RelocationState.Running);
        await client.GetDataAsync<IReadOnlyList<RelocationDto>>("/api/relocations/job/gone");
        var guests = factory.Services.GetRequiredService<Wilco.Api.Services.IGuestOperationsService>();
        await guests.PowerAsync(lyon.Id, VmId, PowerAction.Start, Wilco.Api.Auth.AppUser.System, CancellationToken.None);
        for (var i = 0; i < 100 && (await GuestAsync(factory.CreateFakePve2Client(), VmId)).Status != "running"; i++)
            await Task.Delay(50);

        var refusal = await Assert.CatchAsync<Wilco.Api.Exceptions.ApiException>(() => guests.PowerAsync(paris.Id, VmId, PowerAction.Start, Wilco.Api.Auth.AppUser.System, CancellationToken.None));

        Assert.That(refusal!.Message, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Relocation_Error_TwinRuns, "db-01", lyon.Name, paris.Name)));
        Assert.That((await GuestAsync(factory.CreateFakePveClient(), VmId)).Status, Is.EqualTo("stopped"));
    }

    [Test]
    public async Task Plan_WhenTheVmHasASnapshotOrJustStopped_ShouldRefuseItAndShowItsLiveState()
    {
        var (factory, client, paris, lyon) = await DirectAsync();
        var plan = new RelocationPlanRequest { Targets = Request(paris, lyon).Targets, DestinationId = lyon.Id };
        var running = (await client.PostDataAsync<RelocationPlanDto>("/api/relocations/plan", plan)).Guests.Single();
        var guest = factory.FakePveState.Guest(VmId)!;
        guest.Status = "stopped";
        guest.Snapshots.Add(new FakeSnapshot("before", null, 0, false, null));
        guest.Config["parent"] = "before";

        var stopped = (await client.PostDataAsync<RelocationPlanDto>("/api/relocations/plan", plan)).Guests.Single();

        Assert.That((running.Running, running.Refusal), Is.EqualTo((true, (string?)null)));
        Assert.That((stopped.Running, stopped.Refusal), Is.EqualTo((false, Messages.Relocation_Refusal_Snapshots)), "read from the VM, not from the list kept a few seconds");
    }

    [Test]
    public async Task HalfCopy_WhenTheNodeOfTheOriginalWasCut_ShouldNeverPassForTheVmThatRuns()
    {
        var (factory, client, paris, lyon) = await DirectAsync(start: false);
        // The node of the original went down during the live copy: Proxmox lists what arrived as running, it only waits for the rest.
        await CopyByHandAsync(factory);
        factory.FakePve2State.Guest(VmId)!.Status = "inmigrate";
        await AddRowAsync(factory, paris, lyon, RelocationState.Running);
        await client.GetDataAsync<IReadOnlyList<RelocationDto>>("/api/relocations/job/gone");
        var guests = factory.Services.GetRequiredService<Wilco.Api.Services.IGuestOperationsService>();

        var plan = await client.PostDataAsync<GuestDeletePlanDto>("/api/guests/delete-plan",
            new GuestDeleteRequest { Targets = [new GuestTarget { DatacenterId = paris.Id, VmId = VmId }] });
        var again = await client.PostAsJsonAsync("/api/relocations", Request(paris, lyon), ApiFactory.Json);
        var started = await guests.PowerAsync(paris.Id, VmId, PowerAction.Start, Wilco.Api.Auth.AppUser.System, CancellationToken.None);

        Assert.Multiple(async () =>
        {
            Assert.That(plan.Guests.Single().Refusal, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.GuestDelete_HalfCopy, "db-01", lyon.Name)));
            Assert.That(await again.Content.ReadAsStringAsync(), Does.Contain(lyon.Name).And.Not.Contains("laquelle des deux tourne"));
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(started.Upid, Is.Not.Null, "the only whole VM starts");
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Answer_WhenTheNodeOfTheOriginalFellDuringTheCopy_ShouldMoveItOnceTheHalfCopyIsDeleted(bool resume)
    {
        var (factory, client, paris, lyon) = await DirectAsync(copy: TimeSpan.FromSeconds(2));
        foreach (var node in new[] { "lyon-pve-01", "lyon-pve-02", "lyon-pve-03" })
            Assert.That((await client.PostDataAsync<NodeSshTestDto>($"/api/node-ssh/test/{lyon.Id}/{node}", new { })).Success, Is.True, node);
        await ConfigureAsync(factory.CreateFakePveClient(), "onboot", "1");
        var job = await CutDuringTheCopyAsync(factory, client, paris, lyon);
        Assert.That(job.Steps[0].Message, Does.Contain(string.Format(CultureInfo.CurrentCulture, Messages.Relocation_Error_HalfCopy, "db-01", lyon.Name, paris.Name)));

        // What the message asks for: both locks, then the half copy. The original serves again meanwhile.
        foreach (var datacenter in new[] { paris, lyon })
            await client.PostDataAsync<OperationResult>($"/api/datacenters/{datacenter.Id}/guests/{VmId}/unlock", new { });
        Assert.That((await GuestAsync(factory.CreateFakePveClient(), VmId)).Config.GetValueOrDefault("onboot"), Is.EqualTo("1"), "a half copy never runs: the original still starts with its node");
        await factory.Services.GetRequiredService<Wilco.Api.Services.IGuestOperationsService>()
            .PowerAsync(paris.Id, VmId, PowerAction.Start, Wilco.Api.Auth.AppUser.System, CancellationToken.None);
        for (var i = 0; i < 100 && (await GuestAsync(factory.CreateFakePveClient(), VmId)).Status != "running"; i++)
            await Task.Delay(50);
        var deleted = await client.PollJobAsync((await client.PostDataAsync<JobDto>("/api/guests/delete", Loss.Delete(lyon))).Id, 60, j => j.IsFinished);
        Assert.That(deleted.State, Is.EqualTo(JobState.Ok), Steps(deleted));

        using (var answered = await client.PostAsJsonAsync($"/api/relocations/job/{job.Id}/steps/0/answer", new RelocationAnswerRequest { Resume = resume }, ApiFactory.Json))
            Assert.That(answered.IsSuccessStatusCode, Is.True, await answered.Content.ReadAsStringAsync());
        var finished = await client.PollJobAsync(job.Id, 60, j => j.IsFinished);
        if (!resume)
        {
            Assert.That(factory.FakePve2State.GuestExists(VmId), Is.False, "given up: nothing is copied");
            finished = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations", Request(paris, lyon))).Id);
        }

        Assert.That(finished.State, Is.EqualTo(JobState.Ok), Steps(finished));
        var (original, copy) = (await GuestAsync(factory.CreateFakePveClient(), VmId), await GuestAsync(factory.CreateFakePve2Client(), VmId));
        Assert.That((original.Status, original.Lock, copy.Status, copy.Lock), Is.EqualTo(("stopped", "migrate", "running", (string?)null)), "one VM runs, the original is kept");
        Assert.That((await RowAsync(client, finished)).State, Is.EqualTo(RelocationState.Done));
    }

    [Test]
    public async Task Delete_WhenTheFollowUpOfTheMoveWasLost_ShouldKeepTheCopyThatRuns()
    {
        var (factory, client, paris, lyon) = await DirectAsync();
        factory.FakePveState.HideCopyTasks(true);
        var moving = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations", Request(paris, lyon))).Id);
        var copy = factory.FakePve2State.Guest(VmId)!;
        for (var i = 0; i < 100 && (copy.Lock is not null || copy.Status != "running"); i++)
        {
            await Task.Delay(100);
            await GuestAsync(factory.CreateFakePve2Client(), VmId);
        }

        Assert.That((moving.IsWaiting, copy.Status, copy.Lock), Is.EqualTo((true, "running", (string?)null)), "Proxmox ended the move alone: " + Steps(moving));
        factory.Services.GetRequiredService<Wilco.Api.Services.IInventoryService>().Invalidate(lyon.Id);

        Assert.That(await Loss.DeleteRefusalAsync(client, lyon), Is.EqualTo(Loss.Moving(lyon)), "running: the right VM, with the latest data");
        copy.Status = "inmigrate";
        Assert.That(await Loss.DeleteRefusalAsync(client, lyon), Is.Null, "it only waits for its end");
        factory.FakePve2State.UnreadablePath = $"/qemu/{VmId}/status/current";
        Assert.That(await Loss.DeleteRefusalAsync(client, lyon), Is.EqualTo(Loss.Moving(lyon)), "unreadable: in doubt, it stays");
        factory.FakePve2State.UnreadablePath = null;

        // The deletion waits for a lock; the copy runs meanwhile.
        var done = await DeletedAfterALockAsync(client, lyon, factory.FakePve2State, () => copy.Status = "running");

        Assert.That(done.State, Is.Not.EqualTo(JobState.Ok), Steps(done));
        Assert.That(Steps(done), Does.Contain(Loss.Moving(lyon)));
        Assert.That(factory.FakePve2State.GuestExists(VmId), Is.True);
    }

    [Test]
    public async Task Delete_WhenTheArrivalOfACutMoveDoesNotAnswer_ShouldKeepTheOriginal()
    {
        var (factory, client, paris, lyon) = await DirectAsync();
        await CopyByHandAsync(factory);
        await AddRowAsync(factory, paris, lyon, RelocationState.Failed);
        var arrival = factory.FakePve2State;
        var unread = string.Format(CultureInfo.CurrentCulture, Messages.GuestDelete_CopyUnread, "db-01", lyon.Name);
        Assert.That(await Loss.DeleteRefusalAsync(client, paris), Is.Null, "a stopped copy says so");

        foreach (var path in new[] { $"/qemu/{VmId}/status/current", "/cluster/resources" })
        {
            arrival.UnreadablePath = path;
            Assert.That(await Loss.DeleteRefusalAsync(client, paris), Is.EqualTo(unread), path);
        }

        arrival.UnreadablePath = $"/qemu/{VmId}/status/current";
        using (var again = await client.PostAsJsonAsync("/api/relocations", Request(paris, lyon), ApiFactory.Json))
            Assert.That(await again.Content.ReadAsStringAsync(), Does.Contain("laquelle des deux tourne"), "the move keeps its own message");
        arrival.UnreadablePath = null;

        // The deletion waits for a lock; the arrival goes silent meanwhile.
        var done = await DeletedAfterALockAsync(client, paris, factory.FakePveState, () => arrival.UnreadablePath = $"/qemu/{VmId}/status/current");

        Assert.That(done.State, Is.Not.EqualTo(JobState.Ok), Steps(done));
        Assert.That(Steps(done), Does.Contain(unread));
        Assert.That(factory.FakePveState.GuestExists(VmId), Is.True);

        // No copy any more in a datacenter that answers: nothing keeps the original.
        arrival.UnreadablePath = null;
        arrival.Forget(VmId);
        Assert.That(await Loss.DeleteRefusalAsync(client, paris), Is.Null);
    }

    /// <summary>Deletion of a running VM locked as soon as it is stopped, released once <paramref name="meanwhile" /> is done.</summary>
    private static async Task<JobDto> DeletedAfterALockAsync(HttpClient client, DatacenterDto datacenter, FakePveState state, Action meanwhile)
    {
        using var poll = await client.PutAsJsonAsync($"/api/settings/{OperationsSettings.LockWaitPollSeconds.Key}", new SettingUpdateRequest { Value = "1" }, ApiFactory.Json);
        state.Guest(VmId)!.LockOnceStopped = "backup";
        var job = await client.PostDataAsync<JobDto>("/api/guests/delete", Loss.Delete(datacenter));
        var waiting = await client.PollJobAsync(job.Id, 60, j => j.IsFinished || j.Steps.Any(s => s.Watch is not null));
        Assert.That(waiting.IsFinished, Is.False, Steps(waiting));
        meanwhile();
        state.SetLock(VmId, null);
        return await client.PollJobAsync(job.Id, 60, j => j.IsFinished);
    }

    [Test]
    public async Task DeleteKept_WhenTheCopyRanAgainSinceTheReturn_ShouldKeepIt()
    {
        var (factory, client, paris, lyon) = await ThroughPbsAsync();
        var moved = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations", Request(paris, lyon))).Id);
        var row = await RowAsync(client, moved);
        var back = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations/return", new RelocationIdsRequest { Ids = [row.Id] })).Id);
        Assert.That(back.State, Is.EqualTo(JobState.Ok), Steps(back));
        await Task.Delay(1100);
        using var pve = factory.CreateFakePve2Client();
        foreach (var (action, status) in new[] { ("start", "running"), ("stop", "stopped") })
        {
            var node = (await GuestAsync(pve, VmId)).Node;
            Assert.That((await pve.PostAsync($"api2/json/nodes/{node}/qemu/{VmId}/status/{action}", null)).IsSuccessStatusCode, Is.True, action);
            for (var i = 0; i < 100 && (await GuestAsync(pve, VmId)).Status != status; i++)
                await Task.Delay(100);
        }

        factory.Services.GetRequiredService<Wilco.Api.Services.IInventoryService>().Invalidate(lyon.Id);
        var delete = await client.PostAsJsonAsync("/api/relocations/delete-kept", new RelocationIdsRequest { Ids = [row.Id] }, ApiFactory.Json);

        Assert.That(delete.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), await delete.Content.ReadAsStringAsync());
        Assert.That(factory.FakePve2State.GuestExists(VmId), Is.True);
    }

    [Test]
    public async Task Keep_WhenTheKeptVmIsMissingFromOneReading_ShouldNotForgetIt()
    {
        var (factory, client, paris, lyon) = await DirectAsync(start: false);
        await CopyByHandAsync(factory);
        var id = await AddRowAsync(factory, paris, lyon, RelocationState.Done);
        var inventory = factory.Services.GetRequiredService<Wilco.Api.Services.IInventoryService>();
        factory.FakePveState.Unlist(VmId, true);
        inventory.Invalidate(paris.Id);
        var missing = await client.PostAsJsonAsync("/api/relocations/keep", new RelocationIdsRequest { Ids = [id] }, ApiFactory.Json);
        factory.FakePveState.Unlist(VmId, false);
        inventory.Invalidate(paris.Id);

        var kept = await client.GetDataAsync<IReadOnlyList<RelocationDto>>("/api/relocations/kept");

        Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(kept.Select(r => r.Id), Is.EqualTo(new[] { id }));
    }

    [Test]
    public async Task DeleteKept_WhenTheVmIsOnlyGivenAsATemplateToClone_ShouldNotFindIt()
    {
        var (factory, client, paris, lyon) = await DirectAsync(start: false);
        await CopyByHandAsync(factory);
        var id = await AddRowAsync(factory, paris, lyon, RelocationState.Done);
        var group = await client.PostDataAsync<ObjectGroupDto>("/api/rights/objects/groups", new ObjectGroupUpsertRequest
        {
            Name = "templates-" + Guid.NewGuid().ToString("N")[..6],
            Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.Template, Id = AccessRules.VmScopeId(paris.Id, VmId), Label = "db-01" }]
        });
        var key = await client.PostDataAsync<ApiTokenCreatedDto>("/api/me/tokens", new ApiTokenCreateRequest
        {
            Name = "templates-" + Guid.NewGuid().ToString("N")[..6], Days = 1, Scope = ApiTokenScopes.WriteAll, Perimeter = [group.Id]
        });
        using var narrowed = factory.CreateClient();
        narrowed.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key.Token);

        var delete = await narrowed.PostAsJsonAsync("/api/relocations/delete-kept", new RelocationIdsRequest { Ids = [id] }, ApiFactory.Json);

        Assert.That(delete.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), await delete.Content.ReadAsStringAsync());
    }

    // ------------------------------------------------------------------ setup

    /// <summary>Two clusters that reach each other; the VM is in Paris.</summary>
    private async Task<(ApiFactory Factory, HttpClient Client, DatacenterDto Paris, DatacenterDto Lyon)> DirectAsync(bool replaceVlan30 = true, bool start = true,
        bool ssh = true, TimeSpan? copy = null)
    {
        var factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await factory.InitializeTwoFakePvesAsync(o => o with { CopyDuration = copy });
        var client = factory.CreateClient();
        await PrepareAsync(factory, replaceVlan30, start);
        var (paris, lyon) = await DatacentersAsync(client);
        if (ssh)
            await SshAsync(client, paris.Id);
        return (factory, client, paris, lyon);
    }

    /// <summary>Two clusters without a direct link, sharing a PBS; the VM runs in Paris.</summary>
    private async Task<(ApiFactory Factory, HttpClient Client, DatacenterDto Paris, DatacenterDto Lyon)> ThroughPbsAsync()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeTwoFakePvesAsync(o => o with { PbsNamespace = "commun" },
            o => o with { PbsNamespace = "commun", DeniedPrivileges = [RelocationRulesPrivilege] });
        var client = factory.CreateClient();
        await PrepareAsync(factory);
        var (paris, lyon) = await DatacentersAsync(client);
        return (factory, client, paris, lyon);
    }

    private static async Task<JobDto> StoppedOnRestoreAsync(ApiFactory factory, HttpClient client, DatacenterDto paris, DatacenterDto lyon)
    {
        factory.FakePve2State.FailNextRestoreHalfway();
        var job = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations", Request(paris, lyon))).Id);
        Assert.That(job.IsWaiting, Is.True, Steps(job));
        return job;
    }

    /// <summary>
    ///     A live move whose node of departure goes down during the copy, then comes back: the original is stopped, and what arrived waits for the rest.
    ///     Both stay locked.
    /// </summary>
    private static async Task<JobDto> CutDuringTheCopyAsync(ApiFactory factory, HttpClient client, DatacenterDto paris, DatacenterDto lyon)
    {
        var (departure, arrival) = (factory.FakePveState, factory.FakePve2State);
        // However slow the test is, neither side reaches the end of the copy.
        departure.EndsAs["qmigrate"] = arrival.EndsAs["qmtunnel"] = "interrupted by signal";
        var started = await client.PostDataAsync<JobDto>("/api/relocations", Request(paris, lyon));
        for (var i = 0; i < 200 && departure.Guest(VmId)!.Lock is null; i++)
            await Task.Delay(50);
        arrival.Guest(VmId)!.Status = "inmigrate";
        using var pve = factory.CreateFakePveClient();
        var node = (await GuestAsync(pve, VmId)).Node;
        using var down = await pve.PostAsync($"api2/json/nodes/{node}/status", new FormUrlEncodedContent(new Dictionary<string, string> { ["command"] = "shutdown" }));
        Assert.That(down.IsSuccessStatusCode, Is.True, await down.Content.ReadAsStringAsync());
        departure.SetLock(VmId, "migrate");
        departure.PowerOn(node);
        // The fake starts it with its node again; Proxmox does not start a locked VM.
        departure.Guest(VmId)!.Status = "stopped";
        var job = await WaitForJobAsync(client, started.Id);
        Assert.That(job.IsWaiting, Is.True, Steps(job));
        for (var i = 0; i < 100 && arrival.Tasks(null, VmId, 1, "qmtunnel").Any(t => !t.ContainsKey("endtime")); i++)
            await Task.Delay(50);
        Assert.That((arrival.Guest(VmId)!.Status, arrival.Guest(VmId)!.Lock), Is.EqualTo(("inmigrate", "migrate")), "half a copy");
        departure.EndsAs.Clear();
        arrival.EndsAs.Clear();
        return job;
    }

    private static async Task<JobDto> ResumeAsync(HttpClient client, JobDto job)
    {
        var answered = await client.PostAsJsonAsync($"/api/relocations/job/{job.Id}/steps/0/answer", new RelocationAnswerRequest { Resume = true }, ApiFactory.Json);
        Assert.That(answered.IsSuccessStatusCode, Is.True, await answered.Content.ReadAsStringAsync());
        return await client.PollJobAsync(job.Id, 60, j => j.IsFinished);
    }

    private static async Task<RelocationDto> RowAsync(HttpClient client, JobDto job) =>
        (await client.GetDataAsync<IReadOnlyList<RelocationDto>>($"/api/relocations/job/{job.Id}")).Single();

    private static RelocateRequest Request(DatacenterDto paris, DatacenterDto lyon) => new()
    {
        Targets = [new GuestTarget { DatacenterId = paris.Id, VmId = VmId }], DestinationId = lyon.Id, Storage = "ceph-vm", Nics = _Nics
    };

    /// <summary>The copy of the VM as a move leaves it on arrival: same number, same identifier, same network card.</summary>
    private static async Task CopyByHandAsync(ApiFactory factory)
    {
        using var paris = factory.CreateFakePveClient();
        var original = (await GuestAsync(paris, VmId)).Config;
        await CreateAsync(factory.CreateFakePve2Client(), "lyon-pve-01", VmId, "db-01", "vnet40", $"ip={NewIp}/24", "BC:24:11:AA:00:01", original.GetValueOrDefault("smbios1"));
    }

    private static async Task CreateAsync(HttpClient pve, string node, int vmId, string name, string network, string ip, string mac = "BC:24:11:BB:00:01",
        string? smbios = null)
    {
        using (pve)
        {
            var form = new Dictionary<string, string>
            {
                ["vmid"] = vmId.ToString(CultureInfo.InvariantCulture), ["name"] = name, ["memory"] = "2048", ["cores"] = "2", ["scsi0"] = "ceph-vm:8",
                ["ide2"] = "ceph-vm:cloudinit", ["net0"] = $"virtio={mac},bridge={network}", ["ipconfig0"] = ip
            };
            if (smbios is not null)
                form["smbios1"] = smbios;
            var created = await pve.PostAsync($"api2/json/nodes/{node}/qemu", new FormUrlEncodedContent(form));
            Assert.That(created.IsSuccessStatusCode, Is.True, await created.Content.ReadAsStringAsync());
            for (var i = 0; i < 100 && (await GuestAsync(pve, vmId)).Lock is not null; i++)
                await Task.Delay(100);
        }
    }

    /// <summary>A move of the VM as it was left in the database, by a job that no longer exists.</summary>
    private static async Task<long> AddRowAsync(ApiFactory factory, DatacenterDto paris, DatacenterDto lyon, RelocationState state)
    {
        await using var db = await factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var row = new RelocationRow
        {
            JobId = "gone", UserId = "somebody", SourceId = paris.Id, SourceName = paris.Name, VmId = VmId, Name = "db-01", Type = GuestType.Qemu, DestinationId = lyon.Id,
            DestinationName = lyon.Name, Mode = RelocationMode.Direct, State = state, StartedAt = DateTimeOffset.UtcNow,
            FinishedAt = state == RelocationState.Done ? DateTimeOffset.UtcNow : null
        };
        db.Relocations.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    }

    /// <summary>VMs that wilco noted as stopped by it and not started again.</summary>
    private static async Task<IReadOnlyList<(string DatacenterId, int VmId)>> StopsAsync(ApiFactory factory) =>
        [.. (await factory.Services.GetRequiredService<IGuestStopStore>().PendingAsync(CancellationToken.None)).Select(s => (s.DatacenterId, s.VmId))];

    private static async Task<(string? Original, string? Copy)> OnbootAsync(ApiFactory factory) =>
        ((await GuestAsync(factory.CreateFakePveClient(), VmId)).Config.GetValueOrDefault("onboot"),
            (await GuestAsync(factory.CreateFakePve2Client(), VmId)).Config.GetValueOrDefault("onboot"));

    private static async Task ConfigureAsync(HttpClient pve, string key, string value)
    {
        using (pve)
        {
            var guest = await GuestAsync(pve, VmId);
            var response = await pve.PutAsync($"api2/json/nodes/{guest.Node}/qemu/{VmId.ToString(CultureInfo.InvariantCulture)}/config",
                new FormUrlEncodedContent(new Dictionary<string, string> { [key] = value }));
            Assert.That(response.IsSuccessStatusCode, Is.True, await response.Content.ReadAsStringAsync());
        }
    }

    private static string Steps(JobDto job) => string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}"));
}
