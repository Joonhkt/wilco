using System.Net.Http.Json;
using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Schedules stopped by a departure on PostgreSQL: grouping by former author was not translatable by EF Core
///     (never seen by the unit tests), and the Health item that feeds on it fell into "check not possible".
/// </summary>
[TestFixture]
public sealed class DepartedTasksIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    [OneTimeSetUp]
    public async Task SetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
    }

    [OneTimeTearDown]
    public async Task TearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [SetUp]
    public async Task Reset()
    {
        await using var db = await Db();
        await db.ActionSchedules.ExecuteDeleteAsync();
    }

    [Test]
    public async Task StopAsyncThenStoppedAsync_WhenSeveralAuthorsLeft_ShouldCountTheStoppedSchedulesPerAuthor()
    {
        await Insert("alice", "alice@x");
        await Insert("alice", "alice@x");
        await Insert("bob", "bob@x");
        await Insert("carol", "carol@x");
        var departed = _Factory.Services.GetRequiredService<IDepartedTasks>();

        var stoppedAlice = await departed.StopAsync("alice", _Datacenter.Id, CancellationToken.None);
        await departed.StopAsync("bob", _Datacenter.Id, CancellationToken.None);
        var stopped = await departed.StoppedAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(stoppedAlice, Is.EqualTo(2));
            Assert.That(stopped, Is.EqualTo(new[] { new StoppedTasksDto("alice@x", 2), new StoppedTasksDto("bob@x", 1) }), "carol est restée active");
        });
    }

    [Test]
    public async Task StoppedAsync_WhenNobodyLeft_ShouldBeEmpty()
    {
        await Insert("alice", "alice@x");

        var stopped = await _Factory.Services.GetRequiredService<IDepartedTasks>().StoppedAsync(CancellationToken.None);

        Assert.That(stopped, Is.Empty);
    }

    [Test]
    public async Task Refresh_WhenTasksWereStoppedByADeparture_ShouldRaiseThePointWithoutAnImpossibleCheck()
    {
        await Insert("alice", "alice@x");
        await _Factory.Services.GetRequiredService<IDepartedTasks>().StopAsync("alice", _Datacenter.Id, CancellationToken.None);

        var response = await _Client.PostAsync("/api/health/refresh", null);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<HealthReportDto>>(ApiFactory.Json))!;

        Assert.That(body.Success, Is.True, body.Error?.Message);
        Assert.Multiple(() =>
        {
            Assert.That(body.Data!.Findings.Select(f => f.Title), Has.Some.Contain("alice@x"), "le point des programmations arrêtées");
            Assert.That(body.Data.Skipped.Where(s => s.Contains("tasks-stopped", StringComparison.OrdinalIgnoreCase)), Is.Empty);
        });
    }

    [Test]
    public async Task GetAsync_OnEtatWilcoService_ShouldReadThePostgresBannerAndStart()
    {
        var etat = await _Factory.Services.GetRequiredService<IEtatWilcoService>().GetAsync(CancellationToken.None);

        var database = etat.Pieces.Single(p => p.Kind == EtatPieceKind.Database);
        Assert.Multiple(() =>
        {
            Assert.That(database.Version, Is.Not.Null.And.Not.Empty);
            Assert.That(database.UptimeSeconds, Is.GreaterThan(0));
        });
    }

    private async Task<WilcoDbContext> Db() =>
        await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();

    private async Task Insert(string userId, string email)
    {
        await using var db = await Db();
        var now = DateTimeOffset.UtcNow;
        db.ActionSchedules.Add(new ActionScheduleRow
        {
            DatacenterId = _Datacenter.Id, Name = "Nuit", VmIdsJson = "[100]", StepsJson = "[]", WhenJson = "{}", Active = true, NextRunAt = now.AddHours(6),
            CreatedAt = now, UpdatedAt = now, Protection = DatacenterProtection.Test, UserId = userId, UserEmail = email, UserRolesJson = "[]", AccessJson = "{}"
        });
        await db.SaveChangesAsync();
    }
}
