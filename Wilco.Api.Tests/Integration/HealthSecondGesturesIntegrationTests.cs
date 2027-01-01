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

    /// <summary>A VM that a cut operation left off: said by Health, started by its action, and no longer said once it runs.</summary>
    [Test]
    public async Task GuestLeftOff_WhenArmed_ShouldStartTheVmStoppedByACutOperation()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Production);
        var guest = (await GetAsync<DashboardDto>(client, $"/api/dashboard?datacenterId={dc.Id}&refresh=true")).Guests
            .First(g => g is { Type: GuestType.Qemu, IsTemplate: false, HaState: null, Status: "stopped" });
        var stops = factory.Services.GetRequiredService<Wilco.Api.Data.IGuestStopStore>();
        await stops.AddAsync(new Wilco.Api.Data.GuestStopRecord(dc.Id, guest.VmId, guest.Name, guest.Node, null, DateTimeOffset.UtcNow.AddHours(-1)), CancellationToken.None);
        Assert.That((await client.PostAsync("/api/health/refresh", null)).IsSuccessStatusCode, Is.True);
        var url = $"/api/health/fix/{HealthCheckIds.GuestLeftOff}/{guest.VmId}?target={dc.Id}";
        var fix = await GetAsync<HealthFixDto>(client, url);

        var locked = await client.PostAsJsonAsync(url, new HealthFixRequest(), ApiFactory.Json);
        var untouched = factory.FakePveState.Guest(guest.Node, "qemu", guest.VmId).Status;
        await client.ArmAsync(dc.Id);
        var done = await client.PostAsJsonAsync(url, new HealthFixRequest(), ApiFactory.Json);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline && (await GetAsync<DashboardDto>(client, $"/api/dashboard?datacenterId={dc.Id}&refresh=true")).Guests.First(g => g.VmId == guest.VmId).Status != "running")
            await Task.Delay(200);
        await client.PostAsync("/api/health/refresh", null);

        Assert.Multiple(async () =>
        {
            Assert.That(fix.LeftOff?.Name, Is.EqualTo(guest.Name), fix.Blocker ?? fix.Cause);
            Assert.That(fix.Gesture, Is.EqualTo("Démarrer"));
            Assert.That(locked.IsSuccessStatusCode, Is.False, "non armé : veto");
            Assert.That(untouched, Is.EqualTo("stopped"));
            Assert.That(done.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(factory.FakePveState.Guest(guest.Node, "qemu", guest.VmId).Status, Is.EqualTo("running"));
            Assert.That((await stops.PendingAsync(CancellationToken.None)).Where(s => s.DatacenterId == dc.Id), Is.Empty, "note oubliée une fois la VM en marche");
        });
    }

    /// <summary>Temporary storage of a cut restore, on a production: said by Health without its secret, removed by its action alone.</summary>
    [Test]
    public async Task TempStorageLeft_WhenArmed_ShouldRemoveItAndNothingElse()
    {
        const string left = "wilco-tmp-987", other = "wilco-tmp-988", secret = "s3cret-of-the-pbs";
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Production);
        using var pve = factory.CreateFakePveClient();
        foreach (var form in new Dictionary<string, string>[]
                 {
                     new() { ["storage"] = left, ["type"] = "pbs", ["server"] = "fake-pbs.test", ["datastore"] = "backups", ["username"] = "wilco@pbs!wilco", ["password"] = secret },
                     new() { ["storage"] = other, ["type"] = "nfs", ["server"] = "nas.test", ["export"] = "/x" }
                 })
        {
            using var content = new FormUrlEncodedContent(form);
            using var added = await pve.PostAsync("api2/json/storage", content);
            Assert.That(added.IsSuccessStatusCode, Is.True, await added.Content.ReadAsStringAsync());
        }

        await client.PostAsync("/api/health/refresh", null);
        var section = (await GetAsync<HealthReportDto>(client, "/api/health")).Sections.First(s => s.Id == dc.Id);
        var url = $"/api/health/fix/temp-storage-left/{left}?target={dc.Id}";
        var fix = await GetAsync<HealthFixDto>(client, url);

        var locked = await client.PostAsJsonAsync(url, new HealthFixRequest(), ApiFactory.Json);
        var untouched = Storages();
        await client.ArmAsync(dc.Id);
        var done = await client.PostAsJsonAsync(url, new HealthFixRequest(), ApiFactory.Json);
        var again = await client.PostAsJsonAsync(url, new HealthFixRequest(), ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(section.Findings.Where(f => f.Check == "temp-storage-left").Select(f => f.Subject), Is.EqualTo(new[] { left }), "only a PBS one");
            Assert.That(JsonSerializer.Serialize((section, fix)), Does.Not.Contain(secret));
            Assert.That((fix.Gesture, fix.Deletion, fix.Blocker), Is.EqualTo(("Retirer", true, (string?)null)));
            Assert.That(locked.IsSuccessStatusCode, Is.False, "non armé : veto");
            Assert.That(untouched, Is.EquivalentTo(new[] { left, other }));
            Assert.That(done.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(again.IsSuccessStatusCode, Is.False, "read again before it is removed");
            Assert.That(Storages(), Is.EqualTo(new[] { other }));
        });

        string[] Storages() =>
            [.. new[] { "pbs", "nfs" }.SelectMany(t => factory.FakePveState.StorageConfigs(t)).Select(s => (string)s["storage"]!).Where(id => id.StartsWith("wilco-tmp-", StringComparison.Ordinal))];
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
