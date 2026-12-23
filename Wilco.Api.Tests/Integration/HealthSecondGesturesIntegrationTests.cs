using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Health, second actions through the API on the fake Proxmox: "Enforce 2FA on the realm" and "Add the
///     node to the storage". Each one: refused without arming (nothing written), done once armed, audited.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class HealthSecondGesturesIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task RealmTwoFactor_WhenArmed_ShouldEnforceItOnTheRealmAndDisableTheCheckedNeverLoggedAccount()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Production);
        Assert.That((await client.PostAsync("/api/health/refresh", null)).IsSuccessStatusCode, Is.True);
        var fix = await GetAsync<HealthFixDto>(client, $"/api/health/fix/account-2fa/-?target={dc.Id}&shown=realm");
        var pam = await GetAsync<HealthFixDto>(client, $"/api/health/fix/account-2fa/-?target={dc.Id}&shown=realm:pam");
        var url = $"/api/health/fix/account-2fa/-?target={dc.Id}";
        var request = new HealthFixRequest { Shown = $"{fix.Shown}|never:{string.Join(',', fix.Realm?.Never ?? [])}" };
        var locked = await client.PostAsJsonAsync(url, request, ApiFactory.Json);
        var untouched = factory.FakePveState.RealmTwoFactor("pve");
        await client.ArmAsync(dc.Id);
        var done = await client.PostAsJsonAsync(url, request, ApiFactory.Json);
        var again = await GetAsync<HealthFixDto>(client, $"/api/health/fix/account-2fa/-?target={dc.Id}&shown=realm:pve");
        var audit = JsonSerializer.Serialize(await GetAsync<AuditPage>(client, $"/api/audit?datacenterId={dc.Id}&pageSize=200"));
        Assert.Multiple(() =>
        {
            Assert.That(fix.Realm?.Realm, Is.EqualTo("pve"), fix.Blocker ?? fix.Cause);
            Assert.That(fix.Realm?.Accounts, Is.EqualTo(new[] { "svc-backup@pve" }));
            Assert.That(fix.Realm?.Never, Is.EqualTo(new[] { "svc-backup@pve" }), "absent du journal de pvedaemon");
            Assert.That(fix.Blocker, Is.Null);
            Assert.That(pam.Blocker, Is.Not.Null, "pam refusé tant que root@pam n'a pas de 2FA");
            Assert.That(locked.IsSuccessStatusCode, Is.False, "non armé : veto");
            Assert.That(untouched, Is.Null, "rien d'écrit sans armement");
            Assert.That(done.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(factory.FakePveState.RealmTwoFactor("pve"), Is.EqualTo("type=oath"));
            Assert.That(factory.FakePveState.UserEnabled("svc-backup@pve"), Is.False, "case cochée");
            Assert.That(again.Blocker, Is.Not.Null, "2FA déjà imposée");
            Assert.That(audit, Does.Contain(AuditActions.ProxmoxRealmTfa).And.Contain(AuditActions.ProxmoxUserDisable));
        });
    }

    [Test]
    public async Task FleecingAddNode_WhenArmed_ShouldAddTheMissingNodeAndKeepTheStorage()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Production);
        var jobs = $"/api/datacenters/{dc.Id}/cluster-config/backup-jobs";
        var backup = (await GetAsync<BackupJobsDto>(client, jobs)).Storages[0];
        await client.ArmAsync(dc.Id);
        var created = await client.PostAsJsonAsync(jobs,
            new BackupJobRequest { Id = "nuit", Schedule = "02:00", Storage = backup, Selection = BackupSelection.All, FleecingStorage = "local-lvm" }, ApiFactory.Json);
        Assert.That(created.IsSuccessStatusCode, Is.True, await created.Content.ReadAsStringAsync());
        Assert.That((await client.DeleteAsync(ArmingHttp.DatacenterArming(dc.Id))).IsSuccessStatusCode, Is.True);
        factory.FakePveState.LimitStorage("local-lvm", "pve-node-01");
        factory.Services.GetRequiredService<IInventoryService>().Invalidate(dc.Id);
        Assert.That((await client.PostAsync("/api/health/refresh", null)).IsSuccessStatusCode, Is.True);
        var fix = await GetAsync<HealthFixDto>(client, $"/api/health/fix/backup-fleecing/nuit?target={dc.Id}&shown=add-node");
        var url = $"/api/health/fix/backup-fleecing/nuit?target={dc.Id}";
        var request = new HealthFixRequest { Shown = fix.Shown };
        var locked = await client.PostAsJsonAsync(url, request, ApiFactory.Json);
        var before = factory.FakePveState.StorageConfigText("local-lvm");
        await client.ArmAsync(dc.Id);
        var done = await client.PostAsJsonAsync(url, request, ApiFactory.Json);
        var audit = JsonSerializer.Serialize(await GetAsync<AuditPage>(client, $"/api/audit?action={AuditActions.StorageAdd}&datacenterId={dc.Id}"));
        Assert.Multiple(() =>
        {
            Assert.That(fix.StorageNodes?.Added, Is.EqualTo(new[] { "pve-node-02", "pve-node-03" }), fix.Blocker ?? fix.Cause);
            Assert.That(fix.Blocker, Is.Null);
            Assert.That(locked.IsSuccessStatusCode, Is.False, "non armé : veto");
            Assert.That(before, Does.Contain("\"nodes\":\"pve-node-01\""), "rien d'écrit sans armement");
            Assert.That(done.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(factory.FakePveState.StorageConfigText("local-lvm"), Does.Contain("\"nodes\":\"pve-node-01,pve-node-02,pve-node-03\""));
            Assert.That(audit, Does.Contain("pve-node-02"), "geste audité");
        });
    }

    private static Task<T> GetAsync<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);
}
