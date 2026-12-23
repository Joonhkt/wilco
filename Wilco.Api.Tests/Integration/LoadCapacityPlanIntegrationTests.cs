using System.Net;
using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

[TestFixture]
public sealed class LoadCapacityPlanIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private static readonly AppUser _User = new("user:jules", "jules@example.com", [], null, null);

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

    private static LoadDatacenterDto Block(DatacenterDto dc, double cpu) => new()
    {
        DatacenterId = dc.Id, DatacenterName = dc.Name,
        Capacity = new LoadCapacityDto
        {
            Axes = [new LoadFillDto { Axis = LoadAxis.Cpu, P95 = cpu }],
            Concurrency = [new LoadConcurrencyDto { Node = null, Threads = 32, HostThreadsP95 = 16 }, new LoadConcurrencyDto { Node = "pve-node-01", Threads = 32, HostThreadsP95 = 16 }],
            Health = [new LoadNodeHealthDto { Node = "pve-node-01" }]
        }
    };

    [Test]
    public async Task SaveReferenceAsync_WhenSavedTwice_ShouldReplaceActiveAndKeepHistory()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var store = _Factory.Services.GetRequiredService<ILoadCapacityPlanStore>();

        await store.SaveReferenceAsync(Block(dc, 60), "month", "MAX", _User, CancellationToken.None);
        await store.SaveReferenceAsync(Block(dc, 40), "week", "MAX", _User, CancellationToken.None);
        var report = await store.ApplyAsync(new LoadReportDto { Datacenters = [Block(dc, 30)] }, CancellationToken.None);

        var reference = report.Datacenters.Single().Capacity!.Reference!;
        var cpu = reference.Rows.Single(r => r.Node is null && r.Measure == Messages.Load_Reference_Cpu);
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var rows = await db.LoadReferences.Where(r => r.DatacenterId == dc.Id).ToListAsync();
        Assert.Multiple(() =>
        {
            Assert.That((cpu.Reference, cpu.Current), Is.EqualTo(((double?)40, (double?)30)));
            Assert.That(reference.Timeframe, Is.EqualTo("week"));
            Assert.That(rows, Has.Count.EqualTo(2), "l'ancienne reste dans l'historique");
            Assert.That(rows.Count(r => r.Active), Is.EqualTo(1));
        });

        await store.RemoveReferenceAsync(dc.Id, _User, CancellationToken.None);
        var after = await store.ApplyAsync(new LoadReportDto { Datacenters = [Block(dc, 30)] }, CancellationToken.None);
        Assert.That(after.Datacenters.Single().Capacity!.Reference, Is.Null);
    }

    [Test]
    public void Controller_WhenRefreshing_ShouldHaveStrictRateLimitAndNotRefreshOnNormalGet()
    {
        var refresh = typeof(LoadReportController).GetMethod(nameof(LoadReportController.RefreshAsync))!;
        var get = typeof(LoadReportController).GetMethod(nameof(LoadReportController.GetAsync))!;
        Assert.Multiple(() =>
        {
            Assert.That(refresh.GetCustomAttributes(typeof(EnableRateLimitingAttribute), false).Cast<EnableRateLimitingAttribute>().Single().PolicyName, Is.EqualTo("strict"));
            Assert.That(get.GetParameters().Select(p => p.Name), Does.Not.Contain("refresh"));
        });
    }

    [Test]
    public async Task SaveReferenceAsync_WhenMoreThanSetting_ShouldKeepExactlyThatManyIncludingActive()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var store = _Factory.Services.GetRequiredService<ILoadCapacityPlanStore>();

        for (var i = 0; i < 8; i++)
            await store.SaveReferenceAsync(Block(dc, 10 + i), "month", "MAX", _User, CancellationToken.None);
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var rows = await db.LoadReferences.Where(r => r.DatacenterId == dc.Id).ToListAsync();

        Assert.Multiple(() =>
        {
            Assert.That(rows, Has.Count.EqualTo(5), "réglage par défaut : 5, l'active comprise");
            Assert.That(rows.Count(r => r.Active), Is.EqualTo(1));
        });
    }

    [Test]
    public async Task SaveTargetAsync_WhenNodeNotInDatacenter_ShouldBeRefused()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var response = await _Client.PutAsJsonAsync($"/api/reports/load/{dc.Id}/targets/fantome", new LoadCpuTargetRequest { Model = "EPYC", Cores = 8, Threads = 16 });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task SaveTargetAsync_WhenSaved_ShouldFillTargetsAndProjection()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var response = await _Client.PutAsJsonAsync($"/api/reports/load/{dc.Id}/targets/pve-node-01", new LoadCpuTargetRequest { Model = "EPYC 7543P", Cores = 32, Threads = 64 });
        var report = await _Factory.Services.GetRequiredService<ILoadCapacityPlanStore>().ApplyAsync(new LoadReportDto { Datacenters = [Block(dc, 30)] }, CancellationToken.None);

        var capacity = report.Datacenters.Single().Capacity!;
        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(capacity.CpuTargets.Single().Model, Is.EqualTo("EPYC 7543P"));
            Assert.That(capacity.Health.Single().CpuTarget, Is.EqualTo("EPYC 7543P"));
            Assert.That(capacity.Projection?.TargetPercent, Is.EqualTo(25).Within(0.01), "16 threads sur 64");
        });
    }

    [Test]
    public async Task SaveTargetAsync_WhenThreadsBelowCores_ShouldBeRefused()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var response = await _Client.PutAsJsonAsync($"/api/reports/load/{dc.Id}/targets/pve-node-01", new LoadCpuTargetRequest { Model = "EPYC", Cores = 32, Threads = 16 });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task SaveTargetAsync_WhenModelHasAHiddenCharacter_ShouldBeRefused()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var response = await _Client.PutAsJsonAsync($"/api/reports/load/{dc.Id}/targets/pve-node-01", new LoadCpuTargetRequest { Model = "EPYC\u202E", Cores = 8, Threads = 16 });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("invisible"));
    }

    [Test]
    public async Task SaveTargetAsync_WhenCoresOutOfRange_ShouldNameTheFieldInFrench()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var response = await _Client.PutAsJsonAsync($"/api/reports/load/{dc.Id}/targets/pve-node-01", new LoadCpuTargetRequest { Model = "EPYC", Cores = 0, Threads = 0 });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        var text = await response.Content.ReadAsStringAsync();
        Assert.That(text, Does.Contain("« Cœurs »").And.Not.Contain("« Cores »"));
    }

    [Test]
    public async Task Writes_WhenNotAdmin_ShouldBeForbidden()
    {
        await using var support = new ApiFactory(UserRoles.Support);
        using var client = support.CreateClient();

        var target = await client.PutAsJsonAsync("/api/reports/load/dc1/targets/pve-node-01", new LoadCpuTargetRequest { Model = "EPYC", Cores = 8, Threads = 16 });
        var reference = await client.PostAsync("/api/reports/load/dc1/reference", null);
        var remove = await client.DeleteAsync("/api/reports/load/dc1/reference");

        Assert.Multiple(() =>
        {
            Assert.That(target.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(reference.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(remove.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }
}
