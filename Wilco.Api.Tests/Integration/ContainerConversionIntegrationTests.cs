using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Privileged ↔ unprivileged conversion of a container against the fake Proxmox, in its own test set (success renames and
///     stops the original): refusal before any action, failure of the first step without touching the original, full chain (backup, restore under
///     a new number in the opposite mode, check, name switch), audit of each action.
/// </summary>
[TestFixture]
public sealed class ContainerConversionIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;
    private GuestSummary _Ct = null!;
    private GuestSummary _Vm = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client);
        await _Client.ArmAsync(_Datacenter.Id);
        var guests = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={_Datacenter.Id}", ApiFactory.Json))!.Data!.Guests;
        _Ct = guests.First(g => g is { Type: GuestType.Lxc, IsTemplate: false } && _Factory.FakePveState.Guest(g.Node, "lxc", g.VmId).Config.ContainsKey("rootfs"));
        _Vm = guests.First(g => g is { Type: GuestType.Qemu, IsTemplate: false });
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    private string Root(GuestSummary g) => $"/api/datacenters/{_Datacenter.Id}/guests/{g.VmId}";

    private static string BodyOf(HttpResponseMessage response) => response.Content.ReadAsStringAsync().Result;

    private async Task<string> AuditAsync(string action) => await _Client.GetStringAsync($"/api/audit?action={action}&datacenterId={_Datacenter.Id}");

    private Task<JobDto> WaitJobAsync(string id) => _Client.PollJobAsync(id, 60);

    private async Task<string> BackupStorageAsync() =>
        (await _Client.GetFromJsonAsync<ApiResponse<GuestBackupsDto>>($"{Root(_Ct)}/backups", ApiFactory.Json))!.Data!.Storages.First(s => s.Type != "pbs").Storage;

    private async Task<IReadOnlyList<GuestSummary>> ContainersAsync() =>
        (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={_Datacenter.Id}", ApiFactory.Json))!.Data!.Guests.Where(g => g.Type == GuestType.Lxc).ToList();

    [Test]
    public async Task ConvertContainer_ShouldRefuseThenFailWithoutTouchingTheOriginalThenSucceed()
    {
        // A single container of the test: refusal, then failure of the first step, then success, in this order (success renames the original).
        await RulesRefuseAsync();
        await FirstStepFailsAsync();
        await AllGoesWellAsync();
    }

    private async Task RulesRefuseAsync()
    {
        var storage = await BackupStorageAsync();
        var fake = _Factory.FakePveState.Guest(_Ct.Node, "lxc", _Ct.VmId);
        var before = new Dictionary<string, string>(fake.Config);
        var request = new ConvertContainerRequest { ConfirmName = _Ct.Name, BackupStorage = storage, StopFirst = true };

        // Running container without the consent to stop it: refused before anything, nothing is stopped.
        var wasRunning = fake.Status == "running";
        using var running = await _Client.PostAsJsonAsync($"{Root(_Ct)}/container/convert", request with { StopFirst = false }, ApiFactory.Json);
        using var wrongName = await _Client.PostAsJsonAsync($"{Root(_Ct)}/container/convert", request with { ConfirmName = "autre" }, ApiFactory.Json);
        using var vm = await _Client.PostAsJsonAsync($"{Root(_Vm)}/container/convert", new ConvertContainerRequest { ConfirmName = _Vm.Name, BackupStorage = storage }, ApiFactory.Json);
        using var noStorage = await _Client.PostAsJsonAsync($"{Root(_Ct)}/container/convert", request with { BackupStorage = "nulle-part" }, ApiFactory.Json);
        fake.Config["protection"] = "1";
        using var protectedCt = await _Client.PostAsJsonAsync($"{Root(_Ct)}/container/convert", request, ApiFactory.Json);
        fake.Config.Remove("protection");
        fake.Config["mp9"] = "local-lvm:vm-1-disk-9,mp=/srv/nosave,size=1G";
        using var unsaved = await _Client.PostAsJsonAsync($"{Root(_Ct)}/container/convert", request, ApiFactory.Json);
        fake.Config.Remove("mp9");
        fake.Config["mp9"] = "/srv/host,mp=/srv/bind";
        using var bind = await _Client.PostAsJsonAsync($"{Root(_Ct)}/container/convert", request, ApiFactory.Json);
        fake.Config.Remove("mp9");
        fake.Snapshots.Add(new FakeSnapshot("avant-essai", null, 0, false, null));
        fake.Config["parent"] = "avant-essai";
        using var snapshots = await _Client.PostAsJsonAsync($"{Root(_Ct)}/container/convert", request, ApiFactory.Json);
        fake.Snapshots.Clear();
        fake.Config.Remove("parent");
        var jobs = (await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<JobDto>>>("/api/jobs", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(running.StatusCode, wasRunning ? Is.EqualTo(HttpStatusCode.Conflict) : Is.Not.Null, "en marche : arrêt non accordé");
            Assert.That(fake.Status, Is.EqualTo(wasRunning ? "running" : fake.Status), "rien arrêté");
            Assert.That(wrongName.StatusCode, Is.Not.EqualTo(HttpStatusCode.OK), "nom non retapé");
            Assert.That(vm.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "une VM ne se convertit pas");
            Assert.That(noStorage.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "stockage de sauvegarde absent du nœud");
            Assert.That(protectedCt.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), BodyOf(protectedCt));
            Assert.That(unsaved.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "montage hors sauvegarde : ses données ne suivraient pas");
            Assert.That(BodyOf(unsaved), Does.Contain("mp9"));
            Assert.That(bind.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "montage d'un dossier de l'hôte");
            Assert.That(snapshots.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "snapshots perdus par la restauration");
            Assert.That(fake.Config, Is.EquivalentTo(before), "rien touché");
            Assert.That(jobs.Any(j => j.Tool == ToolIds.ContainerConvert), Is.False, "aucun job lancé");
        });
        Assert.That(await AuditAsync(AuditActions.ContainerConvert), Does.Contain(AuditActions.ContainerConvert), "chaque refus est audité");
    }

    private async Task FirstStepFailsAsync()
    {
        var storage = await BackupStorageAsync();
        var fake = _Factory.FakePveState.Guest(_Ct.Node, "lxc", _Ct.VmId);
        var before = new Dictionary<string, string>(fake.Config);
        var count = (await ContainersAsync()).Count;
        // Proxmox lock set: the step 1 backup is refused by the application, the original is not touched.
        fake.Lock = "backup";
        HttpResponseMessage response;
        JobDto? job = null;
        try
        {
            response = await _Client.PostAsJsonAsync($"{Root(_Ct)}/container/convert", new ConvertContainerRequest { ConfirmName = _Ct.Name, BackupStorage = storage }, ApiFactory.Json);
            var started = response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json) : null;
            job = started?.Data?.Job is { } j ? await WaitJobAsync(j.Id) : null;
        }
        finally
        {
            fake.Lock = null;
        }

        using (response)
        {
            Assert.Multiple(() =>
            {
                Assert.That(response.IsSuccessStatusCode && job is not null ? job.State != JobState.Ok : response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.Locked,
                    Is.True, $"{response.StatusCode} {BodyOf(response)}");
                Assert.That(fake.Config["hostname"], Is.EqualTo(before["hostname"]), "l'original garde son nom");
                Assert.That(fake.Config.GetValueOrDefault("unprivileged"), Is.EqualTo(before.GetValueOrDefault("unprivileged")));
            });
        }

        Assert.That(await ContainersAsync(), Has.Count.EqualTo(count), "aucun nouveau conteneur");
    }

    private async Task AllGoesWellAsync()
    {
        var storage = await BackupStorageAsync();
        var fake = _Factory.FakePveState.Guest(_Ct.Node, "lxc", _Ct.VmId);
        var wasUnprivileged = fake.Config.GetValueOrDefault("unprivileged") == "1";
        var name = fake.Config["hostname"];
        var known = (await ContainersAsync()).Select(c => c.VmId).ToHashSet();

        using var response = await _Client.PostAsJsonAsync($"{Root(_Ct)}/container/convert", new ConvertContainerRequest { ConfirmName = _Ct.Name, BackupStorage = storage, StopFirst = true }, ApiFactory.Json);
        var started = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        var job = await WaitJobAsync(started!.Data!.Job!.Id);
        var created = (await ContainersAsync()).First(c => !known.Contains(c.VmId));
        var copy = _Factory.FakePveState.Guest(created.Node, "lxc", created.VmId).Config;
        var audit = await AuditAsync(AuditActions.ContainerConvert);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), BodyOf(response));
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join("; ", job.Steps.Select(s => $"{s.Label}: {s.State} {s.Message}")));
            Assert.That(job.Steps.Count(s => s.State == JobState.Ok), Is.GreaterThanOrEqualTo(4), "sauvegarde, restauration, vérification, bascule");
            Assert.That(copy.GetValueOrDefault("unprivileged") == "1", Is.EqualTo(!wasUnprivileged), "le mode est inversé");
            Assert.That(copy["hostname"], Is.EqualTo(name), "le nouveau garde le nom");
            Assert.That(copy.GetValueOrDefault("net0"), Is.EqualTo(fake.Config.GetValueOrDefault("net0")), "mêmes cartes, mêmes adresses MAC");
            Assert.That(fake.Config["hostname"], Does.StartWith(name).And.EndWith("-ancien"), "l'original est renommé");
            Assert.That(fake.Config["onboot"], Is.EqualTo("0"), "et ne démarre plus au boot");
            Assert.That(fake.Status, Is.EqualTo("stopped"), "arrêté, jamais supprimé");
            Assert.That(audit, Does.Contain("1/4").And.Contain("2/4").And.Contain("4/4"), "chaque geste de la chaîne est audité");
        });
    }
}
