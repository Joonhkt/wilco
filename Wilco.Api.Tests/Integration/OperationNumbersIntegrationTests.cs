using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Operation numbers: month counter in the database (atomic increment, one per month), datacenter number given when added and never
///     reused, number returned at launch and searchable (journal, jobs).
/// </summary>
[TestFixture]
public sealed class OperationNumbersIntegrationTests
{
    private static readonly OperationCode _Reboot = new(OperationObjects.Vm, 13);

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        _Client = _Factory.CreateClient();
        await _Factory.InitializeFakePveAsync();
    }

    [SetUp]
    public Task SetUp() => _Factory.ResetAsync();

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    private static AuditRecord Entry(DateTimeOffset local, OperationCode? code = null, int datacenter = 1, string? preset = null) => new()
    {
        Timestamp = local, UserId = "u", UserEmail = "alice.martin@example.com", Action = AuditActions.Reboot, EntityType = AuditEntityTypes.VirtualMachine,
        EntityId = "104", EntityName = "compta2", Success = true, Code = code, DatacenterNumber = datacenter, LocalTime = local, OperationNumber = preset
    };

    [Test]
    public async Task InsertAsync_WhenCodeGiven_ShouldNumberInOrderAndRestartEachMonth()
    {
        var audit = _Factory.Services.GetRequiredService<IAuditRepository>();
        var october = new DateTimeOffset(2031, 10, 17, 22, 41, 0, TimeSpan.FromHours(2));

        var first = await audit.InsertAsync(Entry(october, _Reboot), CancellationToken.None);
        var second = await audit.InsertAsync(Entry(october, _Reboot, datacenter: 0), CancellationToken.None);
        var november = await audit.InsertAsync(Entry(october.AddMonths(1), _Reboot, datacenter: 12), CancellationToken.None);
        var none = await audit.InsertAsync(Entry(october), CancellationToken.None);
        var kept = await audit.InsertAsync(Entry(october, _Reboot, preset: first), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.EqualTo("11131.31A-1"));
            Assert.That(second, Is.EqualTo("11130.31A-2"));
            Assert.That(november, Is.EqualTo("111312.31B-1"));
            Assert.That(none, Is.Null, "action sans code : aucun n°");
            Assert.That(kept, Is.EqualTo(first), "n° déjà donné (fin d'un job) : repris, compteur inchangé");
        });
    }

    [Test]
    public async Task InsertAsync_WhenManyAtOnce_ShouldNeverGiveTheSameNumberTwice()
    {
        var audit = _Factory.Services.GetRequiredService<IAuditRepository>();
        var month = new DateTimeOffset(2032, 3, 1, 8, 0, 0, TimeSpan.Zero);

        var numbers = await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => audit.InsertAsync(Entry(month, _Reboot), CancellationToken.None)));

        Assert.That(numbers.Select(n => OperationNumber.TryParse(n, out var parsed) ? parsed.Sequence : 0).Order(), Is.EqualTo(Enumerable.Range(1, 30)));
    }

    [Test]
    public async Task QueryAsync_WhenSearchIsAShortOrFullNumber_ShouldFindThatOperationOnly()
    {
        var audit = _Factory.Services.GetRequiredService<IAuditRepository>();
        var month = new DateTimeOffset(2033, 10, 2, 9, 0, 0, TimeSpan.Zero);
        var numbers = new List<string?>();
        for (var i = 0; i < 12; i++)
            numbers.Add(await audit.InsertAsync(Entry(month, _Reboot), CancellationToken.None));

        var byShort = await audit.QueryAsync(new AuditQuery { Search = "33a-1" }, CancellationToken.None);
        var byFull = await audit.QueryAsync(new AuditQuery { Search = numbers[11] }, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(byShort.Items.Select(i => i.OperationNumber), Is.EqualTo(new[] { "11131.33A-1" }), "26A-1 ne trouve pas 26A-11");
            Assert.That(byFull.Items.Select(i => i.OperationNumber), Is.EqualTo(new[] { "11131.33A-12" }));
        });
    }

    [Test]
    public async Task QueryAsync_WhenSearchIsTheBareSequenceNumber_ShouldFindTheOperationEndingWithIt()
    {
        var audit = _Factory.Services.GetRequiredService<IAuditRepository>();
        var month = new DateTimeOffset(2034, 4, 2, 9, 0, 0, TimeSpan.Zero);
        var numbers = await Task.WhenAll(Enumerable.Range(0, 120).Select(_ => audit.InsertAsync(Entry(month, _Reboot), CancellationToken.None)));
        var target = numbers.Single(n => n!.EndsWith(".344-117", StringComparison.Ordinal));

        var found = await audit.QueryAsync(new AuditQuery { Search = "117" }, CancellationToken.None);
        var numbersFound = found.Items.Select(i => i.OperationNumber).ToList();

        // The text "117" also searches the other columns: only the number ending in 117 is required, and not those that prefix it.
        Assert.Multiple(() =>
        {
            Assert.That(numbersFound, Does.Contain(target), "117 trouve 344-117");
            Assert.That(numbersFound, Does.Not.Contain(numbers.Single(n => n!.EndsWith(".344-11", StringComparison.Ordinal))));
        });
    }

    [Test]
    public async Task CreateDatacenter_WhenOneIsDeletedThenAnotherAdded_ShouldNeverReuseItsNumber()
    {
        var first = await ApiFactory.CreateDatacenterAsync(_Client);
        var second = await ApiFactory.CreateDatacenterAsync(_Client);
        (await _Client.DeleteAsync($"/api/datacenters/{second.Id}")).EnsureSuccessStatusCode();
        var third = await ApiFactory.CreateDatacenterAsync(_Client);
        var listed = await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<DatacenterDto>>>("/api/datacenters", ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(first.Number, Is.GreaterThan(0));
            Assert.That(second.Number, Is.EqualTo(first.Number + 1));
            Assert.That(third.Number, Is.EqualTo(second.Number + 1), "le n° d'un datacenter supprimé n'est jamais redonné");
            Assert.That(listed!.Data!.Single(d => d.Id == third.Id).Number, Is.EqualTo(third.Number));
        });
    }

    [Test]
    public async Task SetOnboot_WhenArmed_ShouldReturnTheNumberGivenToTheAuditEntry()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        await _Client.ArmAsync(dc.Id);

        var response = await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/guests/100/onboot", new OnbootRequest { Enabled = true });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        var number = body.Data!.OperationNumber;
        var audit = await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?search={Uri.EscapeDataString(OperationNumber.ShortOf(number)!)}",
            ApiFactory.Json);
        var operations = await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<AuditEntryDto>>>($"/api/audit/guests/{dc.Id}/100",
            ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(OperationNumber.TryParse(number, out var parsed), Is.True, number);
            Assert.That(parsed.Code, Is.EqualTo(new OperationCode(OperationObjects.Vm, 18)), "démarrage auto d'une VM : 1118");
            Assert.That(parsed.Datacenter, Is.EqualTo(dc.Number));
            Assert.That(audit!.Data!.Items.Single().Action, Is.EqualTo(AuditActions.SetOnboot));
            Assert.That(operations!.Data!.Select(o => o.OperationNumber), Does.Contain(number));
        });
    }

    [Test]
    public async Task BulkPower_WhenSeveralVms_ShouldGiveEveryVmTheLaunchNumber()
    {
        // A bulk action, one number (OperationScope): each VM, its task and its audit entry reuse that of the launch.
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var request = new BulkPowerRequest
        {
            Action = PowerAction.Reboot,
            Targets = [await ApiFactory.TargetAsync(_Client, dc.Id, 100), await ApiFactory.TargetAsync(_Client, dc.Id, 101)]
        };

        var response = await _Client.PostAsJsonAsync("/api/guests/bulk-power", request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<BulkPowerResult>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        var number = body.Data!.OperationNumber;
        var spaced = OperationNumber.ShortOf(number)!.Replace("-", " ", StringComparison.Ordinal);
        var audit = await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?search={Uri.EscapeDataString(spaced)}", ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(OperationNumber.TryParse(number, out var parsed), Is.True, number);
            Assert.That(parsed.Code, Is.EqualTo(new OperationCode(OperationObjects.Vm, 97)), "job groupé : 1197");
            Assert.That(body.Data.Items.Where(i => i.Task is not null).Select(i => i.Task!.OperationNumber), Is.All.EqualTo(number));
            Assert.That(audit!.Data!.Items.Select(i => i.OperationNumber).Distinct(), Is.EqualTo(new[] { number }), "« 26A 5 » cherché avec une espace");
            Assert.That(audit.Data.Items.Select(i => i.EntityId), Is.SupersetOf(new[] { "100", "101" }), "une entrée par VM, sous ce n°");
        });
    }

    [Test]
    public async Task JobHistory_WhenSearchIsANumberOrAVmName_ShouldFindTheJob()
    {
        var store = _Factory.Services.GetRequiredService<IJobRepository>();
        var started = DateTimeOffset.UtcNow.AddMinutes(-5);
        JobDto Job(string id, string number, string step) => new()
        {
            Id = id, Tool = ToolIds.BulkPower, Title = "Démarrer : 1 VM", DatacenterId = "dc-a", DatacenterName = "Paris", RequestedBy = "alice.martin@example.com",
            StartedAt = started, EndedAt = started.AddMinutes(1), State = JobState.Ok, OperationNumber = number,
            Steps = [new JobStepDto { Index = 0, Label = step, State = JobState.Ok }]
        };
        await store.SaveAsync(Job("n5", "11971.35A-5", "compta2 (104)"), CancellationToken.None);
        await store.SaveAsync(Job("n42", "11971.35A-42", "web-front (105)"), CancellationToken.None);

        async Task<string[]> SearchAsync(string text)
        {
            var page = await _Client.GetFromJsonAsync<ApiResponse<JobPage>>($"/api/jobs/history?search={Uri.EscapeDataString(text)}", ApiFactory.Json);
            return page!.Data!.Items.Select(j => j.Id).ToArray();
        }

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(await SearchAsync("35a 5"), Is.EqualTo(new[] { "n5" }), "espace, casse ; pas 35A-42");
            Assert.That(await SearchAsync("35A5"), Is.EqualTo(new[] { "n5" }), "sans tiret");
            Assert.That(await SearchAsync("11971.35A-42"), Is.EqualTo(new[] { "n42" }), "n° complet");
            Assert.That(await SearchAsync("web-front"), Is.EqualTo(new[] { "n42" }), "un job groupé par le nom d'une de ses VM");
        });
    }
}
