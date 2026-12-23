using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Checkbox filters end to end: the audit (modules, actions, types) and the job history (tools, states, datacenters)
///     as well as the notification journal (channels, statuses) accept several values as repeated parameters, the old single-value
///     parameters remain valid and add to them, and the API refuses an oversized filter; the search threshold of the lists is a public setting.
/// </summary>
[TestFixture]
public sealed class ListFiltersIntegrationTests
{
    // All the audit entries of the test carry this user: the startup writes do not enter the counts.
    private const string User = "user=listes";

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    [SetUp]
    public Task SetUp() => _Factory.ResetAsync();

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Audit_WhenSeveralValuesArePassed_ShouldKeepTheEntriesCarryingAnyOfThem()
    {
        var audit = _Factory.Services.GetRequiredService<IAuditRepository>();
        foreach (var (action, type) in new[]
                 {
                     (AuditActions.Start, AuditEntityTypes.VirtualMachine), (AuditActions.Stop, AuditEntityTypes.VirtualMachine),
                     (AuditActions.Reboot, AuditEntityTypes.Container), (AuditActions.SnapshotCreate, AuditEntityTypes.VirtualMachine),
                     (AuditActions.Arm, AuditEntityTypes.Datacenter), (AuditActions.SettingUpdate, AuditEntityTypes.Setting)
                 })
            await audit.InsertAsync(Entry(action, type), CancellationToken.None);

        var security = Uri.EscapeDataString("Sécurité");
        var export = await _Client.GetStringAsync($"/api/audit/export?{User}&actions=Start&actions=Stop");

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(await ActionsAsync("actions=Start&actions=Reboot"), Is.EquivalentTo(new[] { "Start", "Reboot" }));
            Assert.That(await ActionsAsync("action=Start"), Is.EqualTo(new[] { "Start" }), "ancien paramètre à une valeur");
            Assert.That(await ActionsAsync("action=Start&actions=Stop"), Is.EquivalentTo(new[] { "Start", "Stop" }), "ancien et nouveau se cumulent");
            Assert.That(await ActionsAsync($"modules=Snapshots&modules={security}"), Is.EquivalentTo(new[] { "SnapshotCreate", "Arm" }));
            Assert.That(await ActionsAsync("modules=Snapshots&actions=Start"), Is.EqualTo(new[] { "Start" }), "les actions précisent les modules");
            Assert.That(await ActionsAsync("modules=Inconnu"), Has.Length.EqualTo(6), "un module inconnu ne filtre rien");
            Assert.That(await ActionsAsync("entityTypes=Container&entityTypes=Datacenter"), Is.EquivalentTo(new[] { "Reboot", "Arm" }));
            Assert.That(await ActionsAsync("entityType=Setting&entityTypes=Container"), Is.EquivalentTo(new[] { "SettingUpdate", "Reboot" }));
            Assert.That(await ActionsAsync("actions=Start&actions=Stop&entityTypes=Container"), Is.Empty, "filtres différents : tous à la fois");
            Assert.That(export.Split("\r\n", StringSplitOptions.RemoveEmptyEntries), Has.Length.EqualTo(3), "export : en-tête, Start et Stop");
        });
    }

    /// <summary>
    ///     Beyond the cap, the export kept the most recent entries without saying so, and was not traced. The file says so on
    ///     its first line, the header gives it to the page, the export is in the audit.
    /// </summary>
    [Test]
    public async Task AuditExport_WhenMoreEntriesThanTheCap_ShouldSayItIsTruncatedAndBeAudited()
    {
        var audit = _Factory.Services.GetRequiredService<IAuditRepository>();
        for (var i = 0; i < 101; i++)
            await audit.InsertAsync(Entry(AuditActions.Start, AuditEntityTypes.VirtualMachine) with { UserId = "user:plafond", UserEmail = "plafond@example.com" },
                CancellationToken.None);
        var cap = await _Client.PutAsJsonAsync($"/api/settings/{AuditSettings.ExportMaxEntries.Key}", new SettingUpdateRequest { Value = "100" });

        using var truncated = await _Client.GetAsync("/api/audit/export?user=plafond");
        var lines = (await truncated.Content.ReadAsStringAsync()).TrimStart('﻿').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        using var whole = await _Client.GetAsync($"/api/audit/export?{User}");
        var traced = await GetAsync<AuditPage>($"/api/audit?actions={AuditActions.AuditExport}");

        Assert.Multiple(() =>
        {
            Assert.That(cap.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(truncated.Headers.GetValues(Controllers.AuditController.ExportLimitHeader), Is.EqualTo(new[] { "100" }));
            Assert.That(lines[0], Does.StartWith("Export limité aux 100 entrées les plus récentes"));
            Assert.That(lines, Has.Length.EqualTo(102), "note, en-tête et 100 entrées");
            Assert.That(whole.Headers.Contains(Controllers.AuditController.ExportLimitHeader), Is.False, "sous le plafond : rien à signaler");
            Assert.That(traced.Items.Select(e => e.Details), Has.Some.Contains("100 entrées, plafond de 100 atteint").And.Some.Contains("utilisateur plafond"));
        });
    }

    [Test]
    public async Task Audit_WhenSeveralDatacentersArePassed_ShouldKeepTheEntriesOfAnyOfThem()
    {
        var audit = _Factory.Services.GetRequiredService<IAuditRepository>();
        foreach (var (action, datacenter) in new[]
                 {
                     (AuditActions.Start, "dc-listes-a"), (AuditActions.Stop, "dc-listes-b"), (AuditActions.Reboot, "pbs-listes"),
                     (AuditActions.SettingUpdate, (string?)null)
                 })
            await audit.InsertAsync(Entry(action, AuditEntityTypes.VirtualMachine) with { DatacenterId = datacenter, DatacenterName = datacenter },
                CancellationToken.None);

        var export = await _Client.GetStringAsync($"/api/audit/export?{User}&datacenterIds=dc-listes-a&datacenterIds=pbs-listes");

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(await ActionsAsync("datacenterIds=dc-listes-a&datacenterIds=pbs-listes"), Is.EquivalentTo(new[] { "Start", "Reboot" }));
            Assert.That(await ActionsAsync("datacenterId=dc-listes-b"), Is.EqualTo(new[] { "Stop" }), "ancien paramètre à une valeur");
            Assert.That(await ActionsAsync("datacenterId=dc-listes-b&datacenterIds=dc-listes-a"), Is.EquivalentTo(new[] { "Start", "Stop" }),
                "ancien et nouveau se cumulent");
            Assert.That(await ActionsAsync("datacenterIds=inconnu"), Is.Empty);
            Assert.That(await ActionsAsync("datacenterIds=dc-listes-a&actions=Stop"), Is.Empty, "filtres différents : tous à la fois");
            Assert.That(export.Split("\r\n", StringSplitOptions.RemoveEmptyEntries), Has.Length.EqualTo(3), "export : en-tête, Start et Reboot");
        });
    }

    [Test]
    public async Task AuditDatacenters_ShouldListTheDatacentersOfTheJournalWithTheirLatestName()
    {
        var audit = _Factory.Services.GetRequiredService<IAuditRepository>();
        foreach (var (datacenter, name) in new[] { ("dc-renomme", "Paris"), ("pbs-listes", "PBS Lyon"), ("dc-renomme", "Paris Nord") })
            await audit.InsertAsync(Entry(AuditActions.Start, AuditEntityTypes.VirtualMachine) with { DatacenterId = datacenter, DatacenterName = name },
                CancellationToken.None);

        var datacenters = await GetAsync<IReadOnlyList<AuditDatacenterDto>>("/api/audit/datacenters");
        var ours = datacenters.Where(d => d.Id is "dc-renomme" or "pbs-listes").ToList();

        Assert.Multiple(() =>
        {
            Assert.That(ours.Select(d => (d.Id, d.Name)), Is.EqualTo(new[] { ("dc-renomme", "Paris Nord"), ("pbs-listes", "PBS Lyon") }),
                "un datacenter par identifiant, avec le nom de son entrée la plus récente, par nom");
            Assert.That(datacenters.Select(d => d.Id), Is.Unique);
        });
    }

    [Test]
    public async Task Audit_WhenAFilterHasTooManyValues_ShouldRefuseWithAFrenchMessage()
    {
        var tooMany = string.Join("&", Enumerable.Range(0, HistoryValidator.MaxFilterValues + 1).Select(i => $"actions=Action{i}"));

        var response = await _Client.GetAsync($"/api/audit?{tooMany}");
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<AuditPage>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body!.Error!.Message, Does.StartWith("Trop de valeurs cochées"));
        });
    }

    [Test]
    public async Task Audit_WhenPageAndExportLimitsAreLowered_ShouldApplyThem()
    {
        var audit = _Factory.Services.GetRequiredService<IAuditRepository>();
        for (var i = 0; i < 105; i++)
            await audit.InsertAsync(Entry(AuditActions.Start, AuditEntityTypes.VirtualMachine), CancellationToken.None);
        using var page = await _Client.PutAsJsonAsync($"/api/settings/{AuditSettings.PageMaxEntries.Key}", new SettingUpdateRequest { Value = "10" });
        using var export = await _Client.PutAsJsonAsync($"/api/settings/{AuditSettings.ExportMaxEntries.Key}", new SettingUpdateRequest { Value = "100" });

        var first = await GetAsync<AuditPage>($"/api/audit?{User}&pageSize=100");
        var csv = await _Client.GetStringAsync($"/api/audit/export?{User}");

        Assert.Multiple(() =>
        {
            Assert.That((page.StatusCode, export.StatusCode), Is.EqualTo((HttpStatusCode.OK, HttpStatusCode.OK)));
            Assert.That(first.Items, Has.Count.EqualTo(10), "page ramenée au maximum du paramètre");
            Assert.That(first.NextCursor, Is.Not.Null, "la suite reste lisible");
            Assert.That(csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries), Has.Length.EqualTo(102), "note du plafond, en-tête et 100 entrées");
        });
    }

    [Test]
    public async Task Audit_WhenFirstPageIsRead_ShouldCountTheFilteredEntriesUpToTheCountLimit()
    {
        var audit = _Factory.Services.GetRequiredService<IAuditRepository>();
        for (var i = 0; i < 120; i++)
            await audit.InsertAsync(Entry(i % 4 == 0 ? AuditActions.Stop : AuditActions.Start, AuditEntityTypes.VirtualMachine), CancellationToken.None);

        var first = await GetAsync<AuditPage>($"/api/audit?{User}&pageSize=10");
        var filtered = await GetAsync<AuditPage>($"/api/audit?{User}&actions=Stop&pageSize=10");
        var next = await GetAsync<AuditPage>($"/api/audit?{User}&pageSize=10&before={first.NextCursor}");
        using var lowered = await _Client.PutAsJsonAsync($"/api/settings/{AuditSettings.CountMaxEntries.Key}", new SettingUpdateRequest { Value = "100" });
        var capped = await GetAsync<AuditPage>($"/api/audit?{User}&pageSize=10");

        Assert.Multiple(() =>
        {
            Assert.That((first.Total, first.TotalCapped), Is.EqualTo(((long?)120, false)), "toutes les entrées du filtre, pas la seule page");
            Assert.That(filtered.Total, Is.EqualTo(30), "le compte suit les filtres");
            Assert.That(next.Total, Is.Null, "compté sur la première page seulement");
            Assert.That(lowered.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((capped.Total, capped.TotalCapped), Is.EqualTo(((long?)100, true)), "au-delà du plafond : « 100+ »");
        });
    }

    [Test]
    public async Task JobHistory_WhenSeveralValuesArePassed_ShouldKeepTheJobsCarryingAnyOfThem()
    {
        var day = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(-1), TimeSpan.Zero);
        var store = _Factory.Services.GetRequiredService<IJobRepository>();
        foreach (var job in new[]
                 {
                     Job("j01", ToolIds.Evacuate, JobState.Ok, day.AddHours(1), "dc-a"),
                     Job("j02", ToolIds.Evacuate, JobState.Warning, day.AddHours(2), "dc-a"),
                     Job("j03", ToolIds.ReturnGuests, JobState.Error, day.AddHours(3), "dc-b"),
                     Job("j04", "labo", JobState.Interrupted, day.AddHours(4), "dc-b"),
                     Job("j05", "labo", JobState.Ok, day.AddHours(5), "dc-c")
                 })
            await store.SaveAsync(job, CancellationToken.None);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(await IdsAsync("states=Ok&states=Interrupted"), Is.EqualTo(new[] { "j05", "j04", "j01" }));
            Assert.That(await IdsAsync($"tools={ToolIds.Evacuate}&tools=labo"), Is.EqualTo(new[] { "j05", "j04", "j02", "j01" }));
            Assert.That(await IdsAsync("datacenterIds=dc-a&datacenterIds=dc-c"), Is.EqualTo(new[] { "j05", "j02", "j01" }));
            Assert.That(await IdsAsync("state=Warning&states=Interrupted"), Is.EqualTo(new[] { "j04", "j02" }), "ancien et nouveau se cumulent");
            Assert.That(await IdsAsync("tool=labo"), Is.EqualTo(new[] { "j05", "j04" }), "ancien paramètre à une valeur");
            Assert.That(await IdsAsync("tools=labo&states=Ok&states=Error"), Is.EqualTo(new[] { "j05" }), "filtres différents : tous à la fois");
            Assert.That((await _Client.GetAsync("/api/jobs/history?states=Ok&states=Bidon")).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest),
                "état inconnu");
        });
    }

    [Test]
    public async Task JobHistory_WhenReadsNotIncluded_ShouldHideThemExceptFailedOnes()
    {
        // Report reads in Tasks: hidden by default, except on failure; "Report reads" ticked (includeReads) or the chosen
        // tool shows them all. Separate period: the background reads at startup do not enter the counts.
        var day = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(-10), TimeSpan.Zero);
        var store = _Factory.Services.GetRequiredService<IJobRepository>();
        foreach (var job in new[]
                 {
                     Job("r01", ToolIds.ReportRead, JobState.Ok, day.AddHours(1), JobRules.AllDatacentersId),
                     Job("r02", ToolIds.ReportRead, JobState.Error, day.AddHours(2), JobRules.AllDatacentersId),
                     Job("r03", ToolIds.ReportRead, JobState.Warning, day.AddHours(3), JobRules.AllDatacentersId),
                     Job("r04", ToolIds.ReportRead, JobState.Running, day.AddHours(4), JobRules.AllDatacentersId),
                     Job("r05", ToolIds.Evacuate, JobState.Ok, day.AddHours(5), "dc-a")
                 })
            await store.SaveAsync(job, CancellationToken.None);
        var period = $"from={Uri.EscapeDataString(day.ToString("O", System.Globalization.CultureInfo.InvariantCulture))}&to={Uri.EscapeDataString(day.AddDays(1).ToString("O", System.Globalization.CultureInfo.InvariantCulture))}";

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(await IdsAsync(period), Is.EqualTo(new[] { "r05", "r03", "r02" }), "relectures réussies ou en cours masquées, échecs gardés");
            Assert.That(await IdsAsync($"{period}&includeReads=true"), Is.EqualTo(new[] { "r04", "r05", "r03", "r02", "r01" }),
                "« Relectures » coché : toutes (en cours d'abord)");
            Assert.That(await IdsAsync($"{period}&tools={ToolIds.ReportRead}"), Is.EqualTo(new[] { "r04", "r03", "r02", "r01" }),
                "outil « Relecture d'un rapport » choisi : toutes");
            Assert.That(await IdsAsync($"{period}&states=Ok"), Is.EqualTo(new[] { "r05" }));
        });
    }

    [Test]
    public async Task JobHistory_WhenAFilterHasTooManyValues_ShouldRefuse()
    {
        var tooMany = string.Join("&", Enumerable.Range(0, HistoryValidator.MaxFilterValues + 1).Select(i => $"datacenterIds=dc-{i}"));

        var response = await _Client.GetAsync($"/api/jobs/history?{tooMany}");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task Notifications_WhenSeveralValuesArePassed_ShouldKeepTheLinesCarryingAnyOfThem()
    {
        var journal = _Factory.Services.GetRequiredService<INotificationLog>();
        foreach (var (channel, status, subject) in new[]
                 {
                     (NotificationChannel.Email, NotificationStatus.Sent, "Liste 1"), (NotificationChannel.Teams, NotificationStatus.Failed, "Liste 2"),
                     (NotificationChannel.Odoo, NotificationStatus.Disabled, "Liste 3")
                 })
            await journal.AddAsync(new NotificationDto { CreatedAt = DateTimeOffset.UtcNow, Channel = channel, Status = status, Subject = subject });

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(await SubjectsAsync("channels=Email&channels=Odoo"), Is.EquivalentTo(new[] { "Liste 1", "Liste 3" }));
            Assert.That(await SubjectsAsync("status=Failed&statuses=Disabled"), Is.EquivalentTo(new[] { "Liste 2", "Liste 3" }),
                "ancien et nouveau se cumulent");
            Assert.That(await SubjectsAsync("channels=Teams&statuses=Sent"), Is.Empty, "filtres différents : tous à la fois");
            Assert.That(await SubjectsAsync("channel=Teams"), Is.EqualTo(new[] { "Liste 2" }), "ancien paramètre à une valeur");
        });
    }

    [Test]
    public async Task Notifications_WhenPeriodInvertedOrFilterTooLarge_ShouldRefuseLikeTheInterface()
    {
        var from = Uri.EscapeDataString("2026-10-03T00:00:00+00:00");
        var to = Uri.EscapeDataString("2026-10-02T00:00:00+00:00");
        var tooMany = string.Join("&", Enumerable.Range(0, HistoryValidator.MaxFilterValues + 1).Select(_ => "channels=Email"));

        using var inverted = await _Client.GetAsync($"/api/notifications?from={from}&to={to}");
        using var tooLong = await _Client.GetAsync("/api/notifications?search=" + new string('a', HistoryValidator.MaxTextLength + 1));
        using var tooManyValues = await _Client.GetAsync($"/api/notifications?{tooMany}");

        Assert.Multiple(() =>
        {
            Assert.That(inverted.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(tooLong.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(tooManyValues.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        });
    }

    [Test]
    public async Task SearchThreshold_ShouldBeReadableByTheInterfaceAndAdjustable()
    {
        var key = ListSettings.SearchThreshold.Key;
        var before = await PublicAsync();
        using var saved = await _Client.PutAsJsonAsync($"/api/settings/{key}", new SettingUpdateRequest { Value = "3" });
        var after = await PublicAsync();
        using var invalid = await _Client.PutAsJsonAsync($"/api/settings/{key}", new SettingUpdateRequest { Value = "-1" });

        Assert.Multiple(() =>
        {
            Assert.That(before[key], Is.EqualTo("8"));
            Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after[key], Is.EqualTo("3"));
            Assert.That(invalid.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "0 au moins");
        });
    }

    // ------------------------------------------------------------------------------------------------

    private static AuditRecord Entry(string action, string entityType) => new()
    {
        Timestamp = DateTimeOffset.UtcNow,
        UserId = "user:listes",
        UserEmail = "listes@example.com",
        Action = action,
        EntityType = entityType,
        EntityId = "100",
        Success = true
    };

    private static JobDto Job(string id, string tool, JobState state, DateTimeOffset startedAt, string datacenterId) => new()
    {
        Id = id,
        Tool = tool,
        Title = "Job " + id,
        DatacenterId = datacenterId,
        DatacenterName = "Paris " + datacenterId,
        RequestedBy = "tester@example.com",
        RequestedById = "user:tester",
        StartedAt = startedAt,
        EndedAt = startedAt.AddMinutes(3),
        State = state,
        Steps = [new JobStepDto { Index = 0, Label = "VM 101", State = JobState.Ok }]
    };

    private async Task<string[]> ActionsAsync(string query) =>
        (await GetAsync<AuditPage>($"/api/audit?{User}&{query}")).Items.Select(e => e.Action).ToArray();

    private async Task<string[]> IdsAsync(string query) => (await GetAsync<JobPage>("/api/jobs/history?" + query)).Items.Select(j => j.Id).ToArray();

    private async Task<string[]> SubjectsAsync(string query) =>
        (await GetAsync<NotificationPage>($"/api/notifications?search=Liste&{query}")).Items.Select(n => n.Subject).ToArray();

    private async Task<Dictionary<string, string>> PublicAsync() => await GetAsync<Dictionary<string, string>>("/api/settings/public");

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);
}
