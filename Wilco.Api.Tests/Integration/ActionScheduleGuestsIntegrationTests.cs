using System.Net.Http.Json;
using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Reused VM number (security): a schedule never targets the new VM that takes the number of a deleted VM. The deleted VM is
///     removed from the schedules (audit, author's bell; an emptied schedule is disabled and says why), and the run rechecks
///     the creation of each VM (FakePve + PostgreSQL).
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed class ActionScheduleGuestsIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task Schedules_WhenAVmIsDeletedAndANewVmTakesItsNumber_ShouldNoLongerTargetTheNumber()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var (deleted, other) = await TwoVmsAsync(client, dc.Id);
        var both = await CreateAsync(client, dc.Id, "Nuit", deleted.VmId, other.VmId);
        var alone = await CreateAsync(client, dc.Id, "Seule", deleted.VmId);

        Destroy(factory, deleted);
        await UntilAsync(async () => !(await GetAsync<DashboardDto>(client, $"/api/dashboard?datacenterId={dc.Id}&refresh=true")).Guests.Any(g => g.VmId == deleted.VmId)
                                     && (await GetAsync<ActionScheduleDto>(client, $"/api/action-planner/{alone.Id}")).VmIds.Count == 0);
        // A new VM takes the number: no schedule targets it.
        factory.FakePveState.CreateVm(deleted.Node, deleted.VmId, new Dictionary<string, string> { ["name"] = "alma-neuve", ["ostype"] = "l26", ["memory"] = "1024" });
        await UntilAsync(async () => (await GetAsync<DashboardDto>(client, $"/api/dashboard?datacenterId={dc.Id}&refresh=true")).Guests.Any(g => g.VmId == deleted.VmId));
        var kept = await GetAsync<ActionScheduleDto>(client, $"/api/action-planner/{both.Id}");
        var emptied = await GetAsync<ActionScheduleDto>(client, $"/api/action-planner/{alone.Id}");
        var updates = await client.GetStringAsync($"/api/audit?action={AuditActions.ActionScheduleUpdate}");
        var pauses = await client.GetStringAsync($"/api/audit?action={AuditActions.ActionSchedulePause}");
        var bell = (await GetAsync<BellDto>(client, "/api/bell")).Items.Where(i => i.Key.StartsWith("tasks:plan-guest:", StringComparison.Ordinal)).Select(i => i.Title).ToList();
        var resume = await client.PostAsync($"/api/action-planner/{alone.Id}/resume", null);
        var label = $"{deleted.Name} ({deleted.VmId})";

        Assert.Multiple(async () =>
        {
            Assert.That(kept.VmIds, Is.EqualTo(new[] { other.VmId }), "VM supprimée retirée, l'autre gardée");
            Assert.That(kept.Active, Is.True, "il lui reste une VM : toujours active");
            Assert.That(emptied.VmIds, Is.Empty);
            Assert.That(emptied.Active, Is.False, "plus aucune VM : désactivée, pas supprimée");
            Assert.That(emptied.NextRunAt, Is.Null);
            Assert.That(emptied.LastOutcome, Is.EqualTo(ActionRunOutcome.Refused));
            Assert.That(emptied.LastMessage, Is.EqualTo(Messages.ActionPlanner_Disabled_NoVm), "elle dit pourquoi");
            Assert.That(updates, Does.Contain(string.Format(CultureInfo.CurrentCulture, Messages.ActionPlanner_Audit_GuestRemoved, label, "Nuit")).And.Contain(AuditOrigins.System));
            Assert.That(pauses, Does.Contain(string.Format(CultureInfo.CurrentCulture, Messages.ActionPlanner_Audit_Emptied, "Seule")));
            Assert.That(bell, Does.Contain(string.Format(CultureInfo.CurrentCulture, Messages.ActionPlanner_Audit_GuestRemoved, label, "Nuit"))
                .And.Contain(string.Format(CultureInfo.CurrentCulture, Messages.ActionPlanner_Audit_Emptied, "Seule")), "cloche de l'auteur");
            Assert.That(resume.IsSuccessStatusCode, Is.False, "reprise refusée tant qu'aucune VM n'est choisie : " + await resume.Content.ReadAsStringAsync());
        });
    }

    // Token of the datacenter with fewer rights: Proxmox answers a shorter list without an error, every schedule lost its VMs and was disabled.
    [Test]
    public async Task Schedules_WhenTheTokenNoLongerSeesTheVms_ShouldKeepTheirVms()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var (hidden, other) = await TwoVmsAsync(client, dc.Id);
        var both = await CreateAsync(client, dc.Id, "Nuit", hidden.VmId, other.VmId);
        var alone = await CreateAsync(client, dc.Id, "Seule", hidden.VmId);
        var lives = factory.Services.GetRequiredService<GuestLives>();

        factory.FakePveState.HiddenGuests[hidden.VmId] = 0;
        try
        {
            await UntilAsync(async () => !(await GetAsync<DashboardDto>(client, $"/api/dashboard?datacenterId={dc.Id}&refresh=true")).Guests.Any(g => g.VmId == hidden.VmId));
            await UntilAsync(() => Task.FromResult(lives.IsHidden(dc.Id, hidden.VmId)));
            var kept = await GetAsync<ActionScheduleDto>(client, $"/api/action-planner/{both.Id}");
            var single = await GetAsync<ActionScheduleDto>(client, $"/api/action-planner/{alone.Id}");

            Assert.Multiple(() =>
            {
                Assert.That(lives.IsHidden(dc.Id, hidden.VmId), Is.True, "vue comme cachée au jeton, pas comme supprimée");
                Assert.That(kept.VmIds, Is.EquivalentTo(new[] { hidden.VmId, other.VmId }));
                Assert.That(single.VmIds, Is.EqualTo(new[] { hidden.VmId }));
                Assert.That(single.Active, Is.True, "elle partira comme prévu");
            });
        }
        finally
        {
            factory.FakePveState.HiddenGuests.Clear();
        }
    }

    [Test]
    public async Task ForgetGuests_WhenTheTargetsWereChosenAfterTheEnd_ShouldKeepThem()
    {
        // Deletion task of the old VM reread at restart: the schedule made since on the new VM of the number keeps it.
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var (vm, _) = await TwoVmsAsync(client, dc.Id);
        var schedule = await CreateAsync(client, dc.Id, "Neuve", vm.VmId);
        var keeper = factory.Services.GetServices<IGuestStateKeeper>().OfType<ActionScheduleGuests>().Single();

        await keeper.ForgetGuestsAsync(dc.Id, [vm.VmId], DateTimeOffset.UtcNow.AddHours(-1), CancellationToken.None);
        var after = await GetAsync<ActionScheduleDto>(client, $"/api/action-planner/{schedule.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(after.VmIds, Is.EqualTo(new[] { vm.VmId }));
            Assert.That(after.Active, Is.True);
        });
    }

    [Test]
    public async Task RetainGuests_WhenANumberLeftWhileWilcoWasStopped_ShouldRemoveItAndDisableADockerScheduleOfIt()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var (gone, other) = await TwoVmsAsync(client, dc.Id);
        var schedule = await CreateAsync(client, dc.Id, "Nuit", gone.VmId, other.VmId);
        var docker = await InsertDockerAsync(factory, dc.Id, gone.VmId);
        var keeper = factory.Services.GetServices<IGuestStateKeeper>().OfType<ActionScheduleGuests>().Single();

        await keeper.RetainGuestsAsync(dc.Id, new HashSet<int> { other.VmId }, CancellationToken.None);
        var after = await GetAsync<ActionScheduleDto>(client, $"/api/action-planner/{schedule.Id}");
        var host = await GetAsync<ActionScheduleDto>(client, $"/api/action-planner/{docker}");

        Assert.Multiple(() =>
        {
            Assert.That(after.VmIds, Is.EqualTo(new[] { other.VmId }));
            Assert.That(after.Active, Is.True);
            Assert.That(host.Active, Is.False, "hôte Docker parti : désactivée");
            Assert.That(host.TargetId, Is.EqualTo(gone.VmId.ToString(CultureInfo.InvariantCulture)), "jamais supprimée ni vidée");
            Assert.That(host.LastMessage, Does.Contain(gone.VmId.ToString(CultureInfo.InvariantCulture)));
        });
    }

    [Test]
    public async Task RunChain_WhenANewVmTookTheNumberUnseen_ShouldSkipItAndLeaveItUntouched()
    {
        // Defense in depth: even if the removal did not happen, the run rereads the VM's creation and does not touch the new VM.
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var (old, _) = await TwoVmsAsync(client, dc.Id);
        var chosenAt = DateTimeOffset.UtcNow.AddHours(-1);
        Destroy(factory, old);
        await UntilAsync(async () => !(await GetAsync<DashboardDto>(client, $"/api/dashboard?datacenterId={dc.Id}&refresh=true")).Guests.Any(g => g.VmId == old.VmId));
        factory.FakePveState.CreateVm(old.Node, old.VmId, new Dictionary<string, string> { ["name"] = "alma-neuve", ["ostype"] = "l26", ["memory"] = "1024" });
        await UntilAsync(async () => (await GetAsync<DashboardDto>(client, $"/api/dashboard?datacenterId={dc.Id}&refresh=true")).Guests.Any(g => g.VmId == old.VmId));
        var runner = (ActionPlanRunner)factory.Services.GetRequiredService<IActionPlanRunner>();
        var user = new AppUser("alice", "alice@x", [], null, null) { Automated = true };
        ActionPlanRun Run(DateTimeOffset at) => new(1, "Nuit", dc.Id, [old.VmId], [new ActionStepDto { Kind = ActionStepKind.Start }], DateTimeOffset.UtcNow,
            DatacenterProtection.Test, user, new AccessInputs("alice", "alice@x", [], []), TargetsSetAt: at);
        var messages = new List<string>();

        await runner.RunChainAsync(Run(chosenAt), user, old.VmId, "t", new JobStepContext("job1", 0, m =>
        {
            messages.Add(m);
            return Task.CompletedTask;
        }, _ => Task.CompletedTask), CancellationToken.None);
        var chosenNow = await runner.ReplacedAsync(Run(DateTimeOffset.UtcNow), old.VmId, CancellationToken.None);
        var status = factory.FakePveState.Guest(old.Node, "qemu", old.VmId).Status;

        Assert.Multiple(() =>
        {
            Assert.That(messages, Is.EqualTo(new[] { Messages.ActionPlanner_Vm_Replaced }), "VM neuve : ignorée, avec la raison");
            Assert.That(status, Is.EqualTo("stopped"), "VM neuve jamais démarrée");
            Assert.That(chosenNow, Is.False, "cibles choisies après sa création : c'est bien elle");
        });
    }

    /// <summary>Two VMs (QEMU, not templates) of the fake Proxmox, after the first inventory reading and its omissions.</summary>
    private static async Task<(GuestSummary First, GuestSummary Second)> TwoVmsAsync(HttpClient client, string dc)
    {
        var guests = (await GetAsync<DashboardDto>(client, $"/api/dashboard?datacenterId={dc}&refresh=true")).Guests
            .Where(g => g is { Type: GuestType.Qemu, IsTemplate: false }).OrderBy(g => g.VmId).ToList();
        return (guests[0], guests[1]);
    }

    private static void Destroy(ApiFactory factory, GuestSummary guest)
    {
        var fake = factory.FakePveState.Guest(guest.Node, "qemu", guest.VmId);
        fake.Config.Remove("protection");
        fake.Status = "stopped";
        factory.FakePveState.Destroy(fake);
    }

    private static async Task<ActionScheduleDto> CreateAsync(HttpClient client, string dc, string name, params int[] vmIds)
    {
        var response = await client.PostAsJsonAsync("/api/action-planner", new ActionScheduleRequest
        {
            DatacenterId = dc, Name = name, VmIds = vmIds, Steps = [new ActionStepDto { Kind = ActionStepKind.Reboot }],
            When = new ActionScheduleWhen { Repeat = ActionRepeat.Daily, Time = new TimeOnly(3, 0) }
        }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<ActionScheduleDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private static async Task<int> InsertDockerAsync(ApiFactory factory, string dc, int host)
    {
        await using var db = await factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var at = DateTimeOffset.UtcNow.AddDays(-1);
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var row = new ActionScheduleRow
        {
            DatacenterId = dc, Name = "Piles", VmIdsJson = "[]", TargetKind = PlanTargetKind.Docker, TargetId = host.ToString(CultureInfo.InvariantCulture),
            StepsJson = JsonSerializer.Serialize(new[] { new ActionStepDto { Kind = ActionStepKind.DockerRestart } }, json),
            WhenJson = JsonSerializer.Serialize(new ActionScheduleWhen { Repeat = ActionRepeat.Daily, Time = new TimeOnly(3, 0) }, json), Active = true,
            NextRunAt = at.AddDays(2), CreatedAt = at, UpdatedAt = at, TargetsSetAt = at, Protection = DatacenterProtection.Test, UserId = "alice", UserEmail = "alice@x",
            UserRolesJson = "[]", AccessJson = JsonSerializer.Serialize(new AccessInputs("alice", "alice@x", [], []), json)
        };
        db.ActionSchedules.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    }

    private static async Task UntilAsync(Func<Task<bool>> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!await done() && DateTime.UtcNow < deadline)
            await Task.Delay(200);
    }

    private static Task<T> GetAsync<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);
}
