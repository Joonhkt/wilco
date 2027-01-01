using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Tests.Integration;

/// <summary>Stopped by wilco, a schedule goes on when it is saved with an approval that holds; switched off by a person, it stays off.</summary>
public sealed partial class ScheduleArmingIntegrationTests
{
    /// <summary>The window as a person opens and saves it, nothing touched but <paramref name="change" />.</summary>
    private static async Task<ActionScheduleDto> SaveFromTheWindowAsync(ActionPlannerService planner, int id, AppUser user, Func<ActionScheduleRequest, ActionScheduleRequest>? change = null,
        DateTimeOffset? now = null)
    {
        var form = ActionPlannerForm.From(await planner.GetAsync(id, CancellationToken.None), TimeZoneInfo.Local, now ?? DateTimeOffset.Now).ToRequest(TimeZoneInfo.Local);
        return await planner.UpdateAsync(id, change?.Invoke(form) ?? form, user, null, CancellationToken.None);
    }

    private static async Task AssertResumedAsync(Setup setup, int id, int launchesBefore, ActionPlannerService? planner = null)
    {
        var row = await setup.RowAsync(id);
        Assert.Multiple(() =>
        {
            Assert.That(row.Active, Is.True, "elle reprend");
            Assert.That(row.NextRunAt, Is.GreaterThan(setup.Clock.GetUtcNow()), "à sa prochaine heure");
            Assert.That((row.LastOutcome, row.LastMessage), Is.EqualTo(((ActionRunOutcome?)null, (string?)null)), "plus de message rouge");
        });
        await (planner ?? setup.Planner).RunDueAsync(CancellationToken.None);
        Assert.That(setup.Launches, Has.Count.EqualTo(launchesBefore), "rien ne part pour l'heure passée");
        await setup.RunAtNextAsync(id, planner);
        Assert.That(setup.Launches, Has.Count.EqualTo(launchesBefore + 1), (await setup.RowAsync(id)).LastMessage);
    }

    /// <summary>Case 1, one per way wilco stops a schedule that needs an approval.</summary>
    [TestCase("upgrade")]
    [TestCase("refused")]
    [TestCase("later")]
    [TestCase("production")]
    [TestCase("departure")]
    [TestCase("gone")]
    [TestCase("passkey")]
    public async Task Save_WhenWilcoStoppedIt_ShouldGoOnAtItsNextTimeOnly(string cause)
    {
        await using var setup = await SetupAsync();
        int id;
        switch (cause)
        {
            case "upgrade":
                id = await setup.InsertAsync("Nuit", _ => { });
                await setup.UpgradeAsync();
                break;
            case "production":
                id = (await setup.Planner.CreateAsync(setup.Request() with { DatacenterId = setup.Test.Id }, _Alice, null, CancellationToken.None)).Id;
                await using (var db = await setup.Contexts.CreateDbContextAsync())
                    await db.Endpoints.Where(e => e.Id == setup.Test.Id).ExecuteUpdateAsync(s => s.SetProperty(e => e.Protection, DatacenterProtection.Production));
                await setup.RunAtNextAsync(id);
                break;
            case "departure":
                id = await setup.CreateArmedAsync(setup.Request());
                await setup.Factory.Services.GetRequiredService<IDepartedTasks>().StopAsync("alice", setup.Production.Id, CancellationToken.None);
                break;
            case "gone":
                var absent = new AppUser(AccountRules.LocalPrefix + "parti", "parti@x", [UserRoles.DevOps], null, null);
                setup.Arming.Arm(absent.ArmingId, setup.Production);
                id = (await setup.Planner.CreateAsync(setup.Request(), absent, null, CancellationToken.None)).Id;
                await setup.RunAtNextAsync(id);
                break;
            case "passkey":
                id = await setup.CreateArmedAsync(setup.Request());
                await setup.SetAsync(id, row => setup.Seals.Seal(row, ScheduleArmedBy.Passkey));
                await setup.Proofs.SaveAsync($"plan:{id}", new PreuvePortee(new PorteePasskey("cle", setup.Production.Id, "alice", ["24"], [], 10, PorteePasskey.SansFin, $"plan:{id}"), "", "", ""),
                    CancellationToken.None);
                await using (var db = await setup.Contexts.CreateDbContextAsync())
                    await db.PasskeyJobScopes.Where(p => p.Reference == $"plan:{id}").ExecuteUpdateAsync(s => s.SetProperty(p => p.RevokedAt, DateTimeOffset.UtcNow));
                await setup.RunAtNextAsync(id);
                break;
            default:
                id = await setup.CreateArmedAsync(setup.Request());
                await setup.SetAsync(id, row => row.Arming = null);
                var first = id;
                if (cause == "later")
                {
                    // Stopped with the first one refused, before its own time.
                    id = await setup.CreateArmedAsync(setup.Request(new ActionScheduleWhen { Repeat = ActionRepeat.Daily, Time = new TimeOnly(5, 0) }) with { Name = "Aube" });
                    await setup.SetAsync(id, row => row.Arming = null);
                }

                await setup.RunAtNextAsync(first);
                break;
        }

        var waiting = await setup.RowAsync(id);
        Assert.That((waiting.Active, waiting.NextRunAt, setup.Launches.Count), Is.EqualTo((false, (DateTimeOffset?)null, 0)), "arrêtée par wilco");

        var user = cause == "gone" ? _Bob : _Alice;
        var datacenter = cause == "production" ? (await setup.Factory.Services.GetRequiredService<IDatacenterRepository>().GetAsync(setup.Test.Id, CancellationToken.None))! : setup.Production;
        setup.Arming.Arm(user.Id, datacenter);
        await SaveFromTheWindowAsync(setup.Planner, id, user);
        setup.Arming.Disarm(user.Id, datacenter);

        await AssertResumedAsync(setup, id, 0);
    }

    /// <summary>Case 2: off by hand, whatever it was waiting for.</summary>
    [TestCase("approved")]
    [TestCase("waiting")]
    [TestCase("refusedBefore")]
    [TestCase("stoppedThenOff")]
    [TestCase("duringItsRun")]
    [TestCase("earlierVersion")]
    [TestCase("lostItsVms")]
    public async Task Save_WhenThePersonSwitchedItOff_ShouldStayOff(string history)
    {
        await using var setup = await SetupAsync();
        var id = await setup.CreateArmedAsync(setup.Request());
        Task OffAsync() => setup.Planner.SetActiveAsync(id, false, _Alice, null, CancellationToken.None);
        switch (history)
        {
            case "waiting":
                await setup.SetAsync(id, row => row.Arming = null);
                await OffAsync();
                break;
            case "refusedBefore":
                await setup.SetAsync(id, row => (row.LastOutcome, row.LastMessage, row.Arming) = (ActionRunOutcome.Refused, "Heure dépassée.", null));
                await OffAsync();
                break;
            case "stoppedThenOff":
                await setup.SetAsync(id, row => row.Arming = null);
                await setup.RunAtNextAsync(id);
                await OffAsync();
                break;
            case "duringItsRun":
                setup.DuringLaunch = () =>
                {
                    setup.Clock.Advance(TimeSpan.FromSeconds(1));
                    OffAsync().GetAwaiter().GetResult();
                    throw ApiException.Validation("nœud éteint");
                };
                await setup.RunAtNextAsync(id);
                setup.DuringLaunch = null;
                break;
            case "earlierVersion":
                // Refused once, then switched off, before wilco cleared the refusal of a schedule switched off.
                await setup.SetAsync(id, row => (row.Active, row.NextRunAt, row.LastOutcome, row.LastMessage, row.Arming) = (false, null, ActionRunOutcome.Refused, "Heure dépassée.", null));
                await setup.UpgradeAsync();
                break;
            case "lostItsVms":
                await OffAsync();
                await ActivatorUtilities.CreateInstance<ActionScheduleGuests>(setup.Factory.Services)
                    .ForgetGuestsAsync(setup.Production.Id, [setup.VmIds[0]], DateTimeOffset.UtcNow.AddDays(9), CancellationToken.None);
                break;
            default:
                await OffAsync();
                break;
        }

        var opened = await setup.Planner.GetAsync(id, CancellationToken.None);
        setup.Arming.Arm("alice", setup.Production);
        await SaveFromTheWindowAsync(setup.Planner, id, _Alice, form => form with { VmIds = [setup.VmIds[1]] });

        var row = await setup.RowAsync(id);
        Assert.Multiple(() =>
        {
            Assert.That(opened.StoppedByWilco, Is.False);
            Assert.That((row.Active, row.NextRunAt), Is.EqualTo((false, (DateTimeOffset?)null)));
            Assert.That(row.LastOutcome, Is.Null);
        });
        // Its approval was given with the save: whoever switched it off switches it on again.
        await setup.Planner.SetActiveAsync(id, true, _Alice, null, CancellationToken.None);
        Assert.That((await setup.RowAsync(id)).Active, Is.True);
    }

    /// <summary>Its only time is over: saved with another one, it runs at that one. Paused since, it can still be resumed.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task Save_WhenItsOnlyTimeIsOver_ShouldRunAtTheNewOne(bool ran)
    {
        await using var setup = await SetupAsync();
        static ActionScheduleWhen At(DateTimeOffset at) => new() { Repeat = ActionRepeat.Once, RunAt = at };
        var id = await setup.CreateArmedAsync(setup.Request(At(setup.Clock.GetUtcNow().AddHours(1))));
        if (ran)
            await setup.RunAtNextAsync(id);
        else
            // As an import leaves it.
            await setup.SetAsync(id, row => (row.Active, row.NextRunAt, row.Arming) = (false, null, null));
        setup.Clock.Advance(TimeSpan.FromHours(3));
        var launches = setup.Launches.Count;

        setup.Arming.Arm("alice", setup.Production);
        await SaveFromTheWindowAsync(setup.Planner, id, _Alice, form => form with { When = At(setup.Clock.GetUtcNow().AddHours(1)) }, setup.Clock.GetUtcNow());
        Assert.That((await setup.RowAsync(id)).Active, Is.True, "programmée à sa nouvelle date");
        await setup.Planner.SetActiveAsync(id, false, _Alice, null, CancellationToken.None);
        Assert.That(ActionScheduleRules.CanToggleActive(await setup.Planner.GetAsync(id, CancellationToken.None)), Is.True, "en pause, pas « Faite »");
        await setup.Planner.SetActiveAsync(id, true, _Alice, null, CancellationToken.None);
        await setup.RunAtNextAsync(id);

        Assert.That(setup.Launches, Has.Count.EqualTo(launches + 1), (await setup.RowAsync(id)).LastMessage);
    }

    [Test]
    public async Task Save_WhenSentOffWhileItWaits_ShouldBeOffForGood()
    {
        await using var setup = await SetupAsync();
        var id = await setup.CreateArmedAsync(setup.Request());
        await setup.SetAsync(id, row => row.Arming = null);
        await setup.RunAtNextAsync(id);

        setup.Arming.Arm("alice", setup.Production);
        await SaveFromTheWindowAsync(setup.Planner, id, _Alice, form => form with { Active = false });
        await SaveFromTheWindowAsync(setup.Planner, id, _Alice);

        var row = await setup.RowAsync(id);
        Assert.That((row.Active, row.LastOutcome, row.LastMessage), Is.EqualTo((false, (ActionRunOutcome?)null, (string?)null)));
    }

    /// <summary>Case 3: the arming is refused or given up, nothing is written.</summary>
    [Test]
    public async Task Save_WhenItWaitsAndIsNotApproved_ShouldKeepWaitingWithItsMessage()
    {
        await using var setup = await SetupAsync();
        var id = await setup.CreateArmedAsync(setup.Request());
        await setup.SetAsync(id, row => row.Arming = null);
        await setup.RunAtNextAsync(id);
        setup.Arming.Disarm("alice", setup.Production);
        var before = await setup.RowAsync(id);

        await Assert.ThatAsync(() => SaveFromTheWindowAsync(setup.Planner, id, _Alice), Locked());
        await Assert.ThatAsync(() => SaveFromTheWindowAsync(setup.Planner, id, _Alice, form => form with { Name = "Autre nom" }), Locked());
        await Assert.ThatAsync(() => setup.Planner.SetActiveAsync(id, true, _Alice, null, CancellationToken.None), Locked());

        var row = await setup.RowAsync(id);
        Assert.That(JsonSerializer.Serialize(row), Is.EqualTo(JsonSerializer.Serialize(before)), "rien n'a changé");
        Assert.That((row.Active, row.LastOutcome, row.LastMessage), Is.EqualTo((false, (ActionRunOutcome?)ActionRunOutcome.Refused, Messages.ActionPlanner_Refused_ToSave)));
    }

    /// <summary>Case 4: stopped for another reason, it goes on once the reason is gone, never before.</summary>
    [Test]
    public async Task Save_WhenItsVmWasReplaced_ShouldGoOnOnlyWithAChosenVm()
    {
        await using var setup = await SetupAsync();
        var id = await setup.CreateArmedAsync(setup.Request());
        await ActivatorUtilities.CreateInstance<ActionScheduleGuests>(setup.Factory.Services)
            .ForgetGuestsAsync(setup.Production.Id, [setup.VmIds[0]], DateTimeOffset.UtcNow.AddDays(9), CancellationToken.None);
        setup.Arming.Arm("alice", setup.Production);

        await Assert.ThatAsync(() => SaveFromTheWindowAsync(setup.Planner, id, _Alice), Throws.InstanceOf<ApiException>());
        var refused = await setup.RowAsync(id);
        await SaveFromTheWindowAsync(setup.Planner, id, _Alice, form => form with { VmIds = [setup.VmIds[1]] });

        Assert.That((refused.Active, refused.LastMessage), Is.EqualTo((false, Messages.ActionPlanner_Disabled_NoVm)));
        await AssertResumedAsync(setup, id, 0);
    }

    [Test]
    public async Task Save_WhenAnotherMachineTookTheNumberOfItsDockerHost_ShouldNotGoOnThere()
    {
        await using var setup = await SetupAsync();
        var request = setup.Request() with
        {
            DatacenterId = setup.Test.Id, VmIds = [], TargetKind = PlanTargetKind.Docker, TargetId = setup.VmIds[0].ToString(CultureInfo.InvariantCulture),
            Steps = [new ActionStepDto { Kind = ActionStepKind.DockerRestart }]
        };
        var id = (await setup.Planner.CreateAsync(request, _Alice, null, CancellationToken.None)).Id;
        // The machine that holds the number today was born after it was chosen.
        await setup.SetAsync(id, row => row.TargetsSetAt = DateTimeOffset.UnixEpoch);
        await ActivatorUtilities.CreateInstance<ActionScheduleGuests>(setup.Factory.Services)
            .ForgetGuestsAsync(setup.Test.Id, [setup.VmIds[0]], DateTimeOffset.UtcNow, CancellationToken.None);
        var stopped = await setup.RowAsync(id);

        await SaveFromTheWindowAsync(setup.Planner, id, _Alice);
        var same = await setup.RowAsync(id);
        await SaveFromTheWindowAsync(setup.Planner, id, _Alice, form => form with { TargetId = setup.VmIds[1].ToString(CultureInfo.InvariantCulture) });
        var other = await setup.RowAsync(id);

        Assert.Multiple(() =>
        {
            Assert.That(stopped.Active, Is.False);
            Assert.That((same.Active, same.LastOutcome, same.LastMessage), Is.EqualTo((false, stopped.LastOutcome, stopped.LastMessage)), "la raison est toujours là");
            Assert.That((other.Active, other.LastOutcome), Is.EqualTo((true, (ActionRunOutcome?)null)), "un autre hôte est choisi");
        });
    }

    [Test]
    public async Task Save_WhenARightWasWithdrawn_ShouldGoOnOnlyOnceItIsBack()
    {
        await using var setup = await SetupAsync();
        var id = await setup.CreateArmedAsync(setup.Request(new ActionScheduleWhen { Repeat = ActionRepeat.Once, RunAt = setup.Clock.GetUtcNow().AddHours(1) }));
        var rights = setup.Grants;
        setup.Grants = [];
        await setup.RunAtNextAsync(id);
        var stopped = await setup.RowAsync(id);
        ActionScheduleRequest Tomorrow(ActionScheduleRequest form) => form with { When = form.When with { RunAt = setup.Clock.GetUtcNow().AddDays(1) } };
        setup.Arming.Arm("alice", setup.Production);

        setup.Allow(false);
        await Assert.ThatAsync(() => SaveFromTheWindowAsync(setup.Planner, id, _Alice, Tomorrow), Throws.InstanceOf<ApiException>());
        var refused = await setup.RowAsync(id);
        setup.Grants = rights;
        setup.Allow(true);
        await SaveFromTheWindowAsync(setup.Planner, id, _Alice, Tomorrow);

        Assert.That((stopped.Active, refused.Active, refused.LastMessage), Is.EqualTo((false, false, stopped.LastMessage)));
        await AssertResumedAsync(setup, id, 0);
    }

    [Test]
    public async Task SaveOrResume_WhenItsOnlyTimeHasPassed_ShouldAskForAnother()
    {
        await using var setup = await SetupAsync();
        var id = await setup.CreateArmedAsync(setup.Request(new ActionScheduleWhen { Repeat = ActionRepeat.Once, RunAt = setup.Clock.GetUtcNow().AddHours(1) }));
        await setup.SetAsync(id, row => row.Arming = null);
        await setup.RunAtNextAsync(id);
        setup.Arming.Disarm("alice", setup.Production);
        static NUnit.Framework.Constraints.IResolveConstraint Past() => Throws.InstanceOf<ApiException>().With.Message.EqualTo(Messages.ActionPlanner_Validation_PastDate);

        // Said before the arming is asked for nothing.
        await Assert.ThatAsync(() => SaveFromTheWindowAsync(setup.Planner, id, _Alice), Past());
        await Assert.ThatAsync(() => setup.Planner.SetActiveAsync(id, true, _Alice, null, CancellationToken.None), Past());

        setup.Arming.Arm("alice", setup.Production);
        await SaveFromTheWindowAsync(setup.Planner, id, _Alice, form => form with { When = form.When with { RunAt = setup.Clock.GetUtcNow().AddDays(1) } });
        await AssertResumedAsync(setup, id, 0);
    }

    [Test]
    public async Task Resume_WhenItWaitsForAnApproval_ShouldAskForItThenGoOnWithoutTheMessage()
    {
        await using var setup = await SetupAsync();
        var id = await setup.CreateArmedAsync(setup.Request());
        await setup.SetAsync(id, row => row.Arming = null);
        await setup.RunAtNextAsync(id);

        setup.Arming.Arm("alice", setup.Production);
        await setup.Planner.SetActiveAsync(id, true, _Alice, null, CancellationToken.None);
        setup.Arming.Disarm("alice", setup.Production);

        await AssertResumedAsync(setup, id, 0);
    }

    /// <summary>Its passkey was removed: the switch alone would only bring the same refusal at the next time.</summary>
    [Test]
    public async Task Resume_WhenItsPasskeyWasRemoved_ShouldAskForANewApproval()
    {
        await using var setup = await SetupAsync();
        var id = await setup.CreateArmedAsync(setup.Request());
        await setup.SetAsync(id, row => setup.Seals.Seal(row, ScheduleArmedBy.Passkey));
        await setup.Proofs.SaveAsync($"plan:{id}", new PreuvePortee(new PorteePasskey("cle", setup.Production.Id, "alice", ["24"], [], 10, PorteePasskey.SansFin, $"plan:{id}"), "", "", ""),
            CancellationToken.None);
        await using (var db = await setup.Contexts.CreateDbContextAsync())
            await db.PasskeyJobScopes.Where(p => p.Reference == $"plan:{id}").ExecuteUpdateAsync(s => s.SetProperty(p => p.RevokedAt, DateTimeOffset.UtcNow));
        await setup.RunAtNextAsync(id);
        setup.Arming.Disarm("alice", setup.Production);

        await Assert.ThatAsync(() => setup.Planner.SetActiveAsync(id, true, _Alice, null, CancellationToken.None), Locked());
        setup.Arming.Arm("alice", setup.Production);
        await setup.Planner.SetActiveAsync(id, true, _Alice, null, CancellationToken.None);

        await AssertResumedAsync(setup, id, 0);
    }

    /// <summary>A key armed on the server that became a production: resumed or saved, it runs under the arming of the key.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task ResumeOrSaveByAKey_WhenItsServerBecameAProduction_ShouldGoOn(bool resume)
    {
        await using var setup = await SetupAsync();
        var (key, inputs) = (_Alice with { TokenId = 7 }, new AccessInputs("alice", "alice@x", [], [], null, 7));
        setup.Arming.Arm(key.ArmingId, setup.Test);
        var id = (await setup.Planner.CreateAsync(setup.Request() with { DatacenterId = setup.Test.Id }, key, inputs, CancellationToken.None)).Id;
        await using (var db = await setup.Contexts.CreateDbContextAsync())
            await db.Endpoints.Where(e => e.Id == setup.Test.Id).ExecuteUpdateAsync(s => s.SetProperty(e => e.Protection, DatacenterProtection.Production));
        await setup.RunAtNextAsync(id);
        var stopped = await setup.Planner.GetAsync(id, CancellationToken.None);
        var production = (await setup.Factory.Services.GetRequiredService<IDatacenterRepository>().GetAsync(setup.Test.Id, CancellationToken.None))!;
        setup.Arming.Arm(key.ArmingId, production);

        if (resume)
            await setup.Planner.SetActiveAsync(id, true, key, inputs, CancellationToken.None);
        else
            await setup.Planner.UpdateAsync(id, setup.Request() with { DatacenterId = setup.Test.Id }, key, inputs, CancellationToken.None);
        setup.Clock.Advance(TimeSpan.FromSeconds(1));
        var row = await setup.RowAsync(id);

        Assert.Multiple(() =>
        {
            Assert.That((stopped.Active, stopped.StoppedByWilco), Is.EqualTo((false, true)), "la clé lit que c'est wilco");
            Assert.That((row.Active, row.Protection, row.LastMessage), Is.EqualTo((true, DatacenterProtection.Production, (string?)null)));
        });
    }

    [Test]
    public async Task Import_WhenTheFileSaysItWasRefused_ShouldArriveOffAsIfSwitchedOffByAPerson()
    {
        await using var setup = await SetupAsync();
        var id = await setup.CreateArmedAsync(setup.Request() with { Name = "Venue du fichier" });
        await setup.SetAsync(id, row => (row.LastOutcome, row.LastMessage, row.StoppedByDeparture) = (ActionRunOutcome.Refused, "Heure dépassée.", "parti@x"));
        using var client = setup.Factory.CreateClient();
        var export = await PostAsync<ConfigurationExportDto>("export", new ConfigurationExportRequest { Parts = [ConfigurationParts.Schedules], Secrets = ConfigurationSecrets.Excluded });
        await using (var db = await setup.Contexts.CreateDbContextAsync())
            await db.ActionSchedules.Where(s => s.Id == id).ExecuteDeleteAsync();

        var request = new ConfigurationImportRequest
        {
            ContentBase64 = export.ContentBase64, Modes = new Dictionary<string, ConfigurationImportMode> { [ConfigurationParts.Schedules] = ConfigurationImportMode.Merge }
        };
        var check = await PostAsync<ConfigurationImportReportDto>("verifier", request);
        await PostAsync<ConfigurationImportReportDto>("importer", request with { VerificationToken = check.VerificationToken });

        await using var read = await setup.Contexts.CreateDbContextAsync();
        var row = await read.ActionSchedules.SingleAsync(s => s.Name == "Venue du fichier");
        Assert.That((row.Active, row.IsStoppedByWilco()), Is.EqualTo((false, false)));

        async Task<T> PostAsync<T>(string path, object body)
        {
            var response = await client.PostAsJsonAsync("/api/configuration/" + path, body, ApiFactory.Json);
            Assert.That(response.IsSuccessStatusCode, Is.True, await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json))!.Data!;
        }
    }

    /// <summary>What a file or the bin brings back is off until somebody switches it on, one by one: an old refusal does not say wilco stopped it.</summary>
    [Test]
    public async Task HoldPlanned_WhenItsLastRunWasRefused_ShouldStayOffAfterASave()
    {
        await using var setup = await SetupAsync();
        var id = await setup.CreateArmedAsync(setup.Request());
        await setup.SetAsync(id, row => (row.LastOutcome, row.LastMessage) = (ActionRunOutcome.Refused, "Heure dépassée."));
        await using (var db = await setup.Contexts.CreateDbContextAsync())
            await DatabaseReplacement.HoldPlannedAsync(db, DateTimeOffset.UtcNow, CancellationToken.None);

        setup.Arming.Arm("alice", setup.Production);
        await SaveFromTheWindowAsync(setup.Planner, id, _Alice);

        Assert.That((await setup.RowAsync(id)).Active, Is.False);
    }
}
