using Entities.Constants;
using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Reused VM number (security): a put-back under HA noted for a VM (taken out of HA by a repair or a maintenance) is never
///     sent to the new VM that reused its number; the note is erased, the refusal audited (FakePve + PostgreSQL).
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed class HaPutBackReplacedIntegrationTests
{
    private static readonly AppUser _Admin = new("alice", "alice@x", [UserRoles.DevOps], null, null);

    [Test]
    public async Task PutBack_WhenANewVmTookTheNumberOfTheVmTakenOutOfHa_ShouldNotPutItUnderHaAndForgetTheNote()
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var vms = (await GetAsync<DashboardDto>(client, $"/api/dashboard?datacenterId={dc.Id}&refresh=true")).Guests
            .Where(g => g is { Type: GuestType.Qemu, IsTemplate: false, HaState: null }).OrderBy(g => g.VmId).ToList();
        var (old, same) = (vms[0], vms[1]);
        var store = factory.Services.GetRequiredService<IHaPutBackStore>();
        foreach (var vm in new[] { old, same })
            await store.SaveAsync(dc.Id, vm.VmId, new HaResourceOptions { Sid = $"vm:{vm.VmId}", State = "started" }, IHaPutBackStore.Maintenance, "alice@x", CancellationToken.None);
        // Taken out of HA one hour ago (the clock margin is one minute).
        await using (var db = await factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
            await db.HaPutBacks.Where(r => r.DatacenterId == dc.Id).ExecuteUpdateAsync(u => u.SetProperty(r => r.CreatedAt, DateTimeOffset.UtcNow.AddHours(-1)));
        var fake = factory.FakePveState.Guest(old.Node, "qemu", old.VmId);
        fake.Config.Remove("protection");
        fake.Status = "stopped";
        factory.FakePveState.Destroy(fake);
        await UntilAsync(async () => !(await GetAsync<DashboardDto>(client, $"/api/dashboard?datacenterId={dc.Id}&refresh=true")).Guests.Any(g => g.VmId == old.VmId));
        factory.FakePveState.CreateVm(old.Node, old.VmId, new Dictionary<string, string> { ["name"] = "alma-neuve", ["ostype"] = "l26", ["memory"] = "1024" });
        await UntilAsync(async () => (await GetAsync<DashboardDto>(client, $"/api/dashboard?datacenterId={dc.Id}&refresh=true")).Guests.Any(g => g.VmId == old.VmId));
        var guests = factory.Services.GetRequiredService<IGuestOperationsService>();
        var options = new HaResourceOptions { Sid = $"vm:{old.VmId}", State = "started" };

        ApiException? pending = null;
        try
        {
            await guests.PutBackPendingAsync(dc.Id, old.VmId, _Admin, CancellationToken.None);
        }
        catch (ApiException ex)
        {
            pending = ex;
        }

        var noteAfterRefusal = await store.GetAsync(dc.Id, old.VmId, CancellationToken.None);
        await store.SaveAsync(dc.Id, old.VmId, options, IHaPutBackStore.Maintenance, "alice@x", CancellationToken.None);
        await using (var db = await factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
            await db.HaPutBacks.Where(r => r.DatacenterId == dc.Id && r.VmId == old.VmId).ExecuteUpdateAsync(u => u.SetProperty(r => r.CreatedAt, DateTimeOffset.UtcNow.AddHours(-1)));
        var maintenance = await guests.PutBackUnderHaAsync(dc.Id, old.VmId, options, _Admin, CancellationToken.None);
        var otherType = await guests.PutBackUnderHaAsync(dc.Id, same.VmId, new HaResourceOptions { Sid = $"ct:{same.VmId}", State = "started" }, _Admin, CancellationToken.None);
        var underHa = factory.FakePveState.HaResources().Select(r => r["sid"]?.ToString()).ToList();
        var audit = await client.GetStringAsync($"/api/audit?action={AuditActions.HaAdd}&datacenterId={dc.Id}");

        Assert.Multiple(async () =>
        {
            Assert.That(pending?.Message, Does.Contain("alma-neuve").And.Contain($"vm:{old.VmId}"), "refus clair (Santé, reprise au démarrage)");
            Assert.That(noteAfterRefusal, Is.Null, "note de l'ancienne VM effacée");
            Assert.That(maintenance, Does.Contain("alma-neuve"), "ligne du job de maintenance : pas de remise");
            Assert.That(await store.GetAsync(dc.Id, old.VmId, CancellationToken.None), Is.Null);
            Assert.That(otherType, Is.Not.Null, "« ct:n° » noté, VM aujourd'hui : une autre");
            Assert.That(underHa, Has.None.EqualTo($"vm:{old.VmId}").And.None.EqualTo($"ct:{same.VmId}"), "rien écrit dans Proxmox");
            Assert.That(audit, Does.Contain("alma-neuve"), "refus audité");
        });
    }

    private static async Task UntilAsync(Func<Task<bool>> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!await done() && DateTime.UtcNow < deadline)
            await Task.Delay(200);
    }

    private static Task<T> GetAsync<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);
}
