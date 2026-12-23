using System.Diagnostics;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Settings;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Slow datacenter (fake Proxmox slowed down, FAKEPVE_LATENCY_MS): beyond "Wait for a datacenter before calling it slow", the
///     reads across several datacenters say "slow, not read" and show the others without waiting for it; its read continues in the background; a
///     write, however, is never cut off.
/// </summary>
[TestFixture]
public sealed class SlowDatacenterIntegrationTests
{
    private static readonly TimeSpan _Latency = TimeSpan.FromSeconds(3);

    /// <summary>Maximum wait for a read that must not depend on the silent datacenter: beyond that, it was waiting for it.</summary>
    private static readonly TimeSpan _Patience = TimeSpan.FromSeconds(60);

    [Test]
    public async Task MultiDatacenterReads_WhenOneIsSlow_ShouldShowTheOthersAndNeverCutAWrite()
    {
        await using var factory = new ApiFactory();
        await factory.InitializeTwoFakePvesAsync();
        using var client = factory.CreateClient();
        var paris = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var lyon = await DataAsync<DatacenterDto>(await client.PostAsJsonAsync("/api/datacenters", ApiFactory.FakeDatacenter2(), ApiFactory.Json));
        var stopped = (await DataAsync<DashboardDto>(await client.GetAsync($"/api/dashboard?datacenterId={lyon.Id}&refresh=true"))).Guests
            .First(g => g is { IsRunning: false, IsTemplate: false, Type: GuestType.Qemu });
        (await client.PutAsJsonAsync($"/api/settings/{ProxmoxSettings.SlowSeconds.Key}", new SettingUpdateRequest { Value = "1" })).EnsureSuccessStatusCode();
        // Silent datacenter, without a clock: it answers nothing until released. A read that returns has therefore returned without
        // waiting for it, whatever the machine load; a read that waited for it would not return.
        factory.FakePve2State.Hold();
        DashboardDto dashboard;
        IReadOnlyList<TaskDto> tasks;
        IReadOnlyList<CephDatacenterDto> ceph;
        try
        {
            dashboard = await DataAsync<DashboardDto>(await client.GetAsync("/api/dashboard?refresh=true").WaitAsync(_Patience));
            tasks = await DataAsync<IReadOnlyList<TaskDto>>(await client.GetAsync("/api/tasks").WaitAsync(_Patience));
            ceph = await DataAsync<IReadOnlyList<CephDatacenterDto>>(await client.GetAsync("/api/ceph/datacenters").WaitAsync(_Patience));
        }
        finally
        {
            factory.FakePve2State.Release();
        }

        var slow = dashboard.Datacenters.Single(d => d.Datacenter.Id == lyon.Id);

        // Read left in the background: the datacenter appears on a later read, without "Refresh".
        DashboardDto later;
        var deadline = Stopwatch.StartNew();
        do
            later = await DataAsync<DashboardDto>(await client.GetAsync("/api/dashboard"));
        while (!later.Datacenters.Single(d => d.Datacenter.Id == lyon.Id).Reachable && deadline.Elapsed < TimeSpan.FromSeconds(30));

        // Write longer than the "slow" delay (each request waits 3 s): never cut off.
        factory.FakePve2State.Latency = _Latency;
        var watch = Stopwatch.StartNew();
        var start = await client.PostAsJsonAsync($"/api/datacenters/{lyon.Id}/guests/{stopped.VmId}/power", new PowerRequest { Action = PowerAction.Start });
        var startTime = watch.Elapsed;
        var started = await start.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That((slow.Reachable, slow.Slow, slow.Error?.Code), Is.EqualTo((false, true, SlowReads.Code)), "accueil et Inventaire rendus sans le datacenter lent");
            Assert.That(slow.Error?.Message, Does.Contain("lent, non lu").And.Contain(lyon.Name));
            Assert.That(dashboard.Datacenters.Single(d => d.Datacenter.Id == paris.Id).Reachable, Is.True, "les autres s'affichent");
            Assert.That(dashboard.Nodes.Select(n => n.DatacenterId).Distinct(), Is.EqualTo(new[] { paris.Id }));
            Assert.That(tasks.Any(t => t.DatacenterId == lyon.Id), Is.False, "tâches de tous les datacenters");
            Assert.That(ceph.Select(c => c.Datacenter.Id), Is.EquivalentTo(new[] { paris.Id, lyon.Id }));
            Assert.That(later.Datacenters.Single(d => d.Datacenter.Id == lyon.Id).Reachable, Is.True, "lu en fond, servi ensuite");
            Assert.That(started?.Success, Is.True, started?.Error?.Message);
            Assert.That(startTime, Is.GreaterThan(_Latency), "l'écriture a bien attendu le datacenter lent");
        });
    }

    private static async Task<T> DataAsync<T>(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        return body!.Data!;
    }
}
