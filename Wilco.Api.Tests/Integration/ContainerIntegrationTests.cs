using System.Net;
using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     CT page against the fake Proxmox: options (swap, DNS, IPv6, features), mount points, growing the main
///     disk, and privileged ↔ unprivileged conversion (chain backup, restore, check, switch; refusal; failure without touching
///     the original; audit).
/// </summary>
[TestFixture]
public sealed class ContainerIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;
    private GuestSummary _Ct = null!;
    private GuestSummary _Vm = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: ApiFactory.NodeShell);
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

    private Dictionary<string, string> Config(GuestSummary g) => _Factory.FakePveState.Guest(g.Node, g.Type == GuestType.Lxc ? "lxc" : "qemu", g.VmId).Config;

    /// <summary>Current configuration plus what waits for the next start (running container: features, console and mounts).</summary>
    private Dictionary<string, string> WithPending(GuestSummary g)
    {
        var fake = _Factory.FakePveState.Guest(g.Node, "lxc", g.VmId);
        var merged = new Dictionary<string, string>(fake.Config);
        foreach (var (key, value) in fake.Pending.Where(p => p.Value is not null))
            merged[key] = value!;
        return merged;
    }

    private static string BodyOf(HttpResponseMessage response) => response.Content.ReadAsStringAsync().Result;

    private async Task<string> AuditAsync(string action) => await _Client.GetStringAsync($"/api/audit?action={action}&datacenterId={_Datacenter.Id}");

    [Test]
    public async Task UpdateContainerOptions_WhenSettingsChange_ShouldWriteOnlyThemKeepNet0AndAudit()
    {
        var net0 = Config(_Ct).GetValueOrDefault("net0");
        Config(_Ct)["unprivileged"] = "1";
        Config(_Ct).Remove("features");
        // keyctl and fuse are reserved to root@pam by Proxmox: an API token is refused before any send.
        using var keyctl = await _Client.PutAsJsonAsync($"{Root(_Ct)}/container/options", new UpdateContainerOptionsRequest { Features = ["nesting", "keyctl"] }, ApiFactory.Json);
        var afterKeyctl = WithPending(_Ct);
        using var response = await _Client.PutAsJsonAsync($"{Root(_Ct)}/container/options", new UpdateContainerOptionsRequest
        {
            SwapMb = 2048, Nameserver = "10.0.0.2 1.1.1.1", Searchdomain = "lab.example.org", Features = ["nesting"], Ip6Mode = net0 is null ? null : "dhcp", Console = "shell"
        }, ApiFactory.Json);
        var config = WithPending(_Ct);
        using var again = await _Client.PutAsJsonAsync($"{Root(_Ct)}/container/options", new UpdateContainerOptionsRequest
        {
            SwapMb = 2048, Nameserver = "10.0.0.2 1.1.1.1", Searchdomain = "lab.example.org", Features = ["nesting"], Ip6Mode = net0 is null ? null : "dhcp", Console = "shell"
        }, ApiFactory.Json);
        var detail = (await _Client.GetFromJsonAsync<ApiResponse<GuestDetailDto>>(Root(_Ct), ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), BodyOf(response));
            Assert.That(config["swap"], Is.EqualTo("2048"));
            Assert.That(config["nameserver"], Is.EqualTo("10.0.0.2 1.1.1.1"));
            Assert.That(config["searchdomain"], Is.EqualTo("lab.example.org"));
            Assert.That(keyctl.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), BodyOf(keyctl));
            Assert.That(BodyOf(keyctl), Does.Contain("keyctl"));
            Assert.That(afterKeyctl.ContainsKey("features"), Is.False, "rien d'envoyé");
            Assert.That(config["features"], Is.EqualTo("nesting=1"));
            Assert.That(config["cmode"], Is.EqualTo("shell"));
            if (net0 is not null)
                Assert.That(config["net0"], Does.StartWith(net0.Split(',')[0]).And.Contain("ip6=dhcp"));
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "rien à changer");
            Assert.That(detail.Container?.SwapMb, Is.EqualTo(2048), "la fiche relit les options");
            Assert.That(detail.Container?.Features, Is.EqualTo(new[] { "nesting" }));
        });
        Assert.That(await AuditAsync(AuditActions.ContainerOptions), Does.Contain(AuditActions.ContainerOptions));
    }

    [Test]
    public async Task Options_WhenAFeatureNeedsRootAndTheKeyIsReady_ShouldWriteItByTheKeyArmedAndAudited()
    {
        // Separate datacenter: the key is reached there (the other cases of the file stay without key).
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        await _Factory.JoinNodesAsync(_Client, dc.Id);
        var fake = _Factory.FakePveState.Guest(_Ct.Node, "lxc", _Ct.VmId);
        var saved = new Dictionary<string, string>(fake.Config);
        var url = $"/api/datacenters/{dc.Id}/guests/{_Ct.VmId}/container/options";
        try
        {
            fake.Config.Remove("unprivileged");
            fake.Config.Remove("features");
            fake.Config["features"] = "mount=cifs";
            using var unarmed = await _Client.PutAsJsonAsync(url, new UpdateContainerOptionsRequest { Features = ["nfs"] }, ApiFactory.Json);
            var afterUnarmed = WithPending(_Ct)["features"];
            await _Client.ArmAsync(dc.Id);
            using var armed = await _Client.PutAsJsonAsync(url, new UpdateContainerOptionsRequest { Features = ["nfs"], SwapMb = 1024 }, ApiFactory.Json);
            var afterArmed = WithPending(_Ct);
            fake.Config["unprivileged"] = "1";
            fake.Config["features"] = "nesting=1";
            using var unprivileged = await _Client.PutAsJsonAsync(url, new UpdateContainerOptionsRequest { Features = ["nesting", "nfs"] }, ApiFactory.Json);
            var audit = await _Client.GetStringAsync($"/api/audit?action={AuditActions.ContainerOptions}&datacenterId={dc.Id}");

            Assert.Multiple(() =>
            {
                Assert.That(unarmed.StatusCode, Is.Not.EqualTo(HttpStatusCode.OK), "datacenter non armé : refusé");
                Assert.That(afterUnarmed, Is.EqualTo("mount=cifs"), "rien d'écrit");
                Assert.That(armed.StatusCode, Is.EqualTo(HttpStatusCode.OK), BodyOf(armed));
                Assert.That(afterArmed["features"], Is.EqualTo("mount=cifs;nfs"), "cifs gardé, nfs ajouté, par la clé");
                Assert.That(afterArmed["swap"], Is.EqualTo("1024"), "le reste part au jeton");
                Assert.That(unprivileged.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "NFS : conteneur privilégié seulement");
                Assert.That(audit, Does.Contain(AuditActions.ContainerOptions), "geste audité sur le conteneur");
            });
        }
        finally
        {
            fake.Config.Clear();
            foreach (var (key, value) in saved)
                fake.Config[key] = value;
            fake.Pending.Clear();
        }
    }

    [Test]
    public async Task UpdateContainerOptions_WhenRefusedOrNotAContainer_ShouldChangeNothing()
    {
        var before = new Dictionary<string, string>(Config(_Ct));
        using var mount = await _Client.PutAsJsonAsync($"{Root(_Ct)}/container/options", new UpdateContainerOptionsRequest { Features = ["mount"] }, ApiFactory.Json);
        using var dns = await _Client.PutAsJsonAsync($"{Root(_Ct)}/container/options", new UpdateContainerOptionsRequest { Nameserver = "dns.example.org" }, ApiFactory.Json);
        using var vm = await _Client.PutAsJsonAsync($"{Root(_Vm)}/container/options", new UpdateContainerOptionsRequest { SwapMb = 1 }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(mount.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "mount : réservé au root");
            Assert.That(dns.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(vm.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "une VM n'a pas ces options");
            Assert.That(Config(_Ct), Is.EquivalentTo(before));
        });
    }

    [Test]
    public async Task AddMountPoint_WhenValid_ShouldCreateTheVolumeAtTheFirstFreeKeyAndAudit()
    {
        var storage = _Factory.FakePveState.Guest(_Ct.Node, "lxc", _Ct.VmId).Disks().First().Storage;
        using var response = await _Client.PostAsJsonAsync($"{Root(_Ct)}/container/mounts", new AddMountPointRequest { Storage = storage, SizeGb = 2, Path = "/srv/data", Acl = true }, ApiFactory.Json);
        var config = WithPending(_Ct);
        using var again = await _Client.PostAsJsonAsync($"{Root(_Ct)}/container/mounts", new AddMountPointRequest { Storage = storage, SizeGb = 2, Path = "/srv/data" }, ApiFactory.Json);
        var detail = (await _Client.GetFromJsonAsync<ApiResponse<GuestDetailDto>>(Root(_Ct), ApiFactory.Json))!.Data!;
        var mount = detail.Disks.First(d => d.MountPath == "/srv/data");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), BodyOf(response));
            Assert.That(config["mp0"], Does.StartWith($"{storage}:vm-{_Ct.VmId}-disk-").And.Contain("size=2G").And.Contain("mp=/srv/data").And.Contain("backup=1").And.Contain("acl=1"));
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "même chemin deux fois");
            Assert.That(mount, Has.Property("MountBackup").True.And.Property("Acl").True.And.Property("IsBind").False);
        });
        Assert.That(await AuditAsync(AuditActions.MountPointAdd), Does.Contain(AuditActions.MountPointAdd));
    }

    [Test]
    public async Task AddMountPoint_WhenAHostFolderASystemPathOrAnUnknownStorage_ShouldRefuseAndChangeNothing()
    {
        var before = new Dictionary<string, string>(Config(_Ct));
        var storage = _Factory.FakePveState.Guest(_Ct.Node, "lxc", _Ct.VmId).Disks().First().Storage;
        using var bind = await _Client.PostAsJsonAsync($"{Root(_Ct)}/container/mounts", new AddMountPointRequest { Storage = "/srv/host", SizeGb = 2, Path = "/srv/x" }, ApiFactory.Json);
        using var system = await _Client.PostAsJsonAsync($"{Root(_Ct)}/container/mounts", new AddMountPointRequest { Storage = storage, SizeGb = 2, Path = "/etc" }, ApiFactory.Json);
        using var unknown = await _Client.PostAsJsonAsync($"{Root(_Ct)}/container/mounts", new AddMountPointRequest { Storage = "nulle-part", SizeGb = 2, Path = "/srv/y" }, ApiFactory.Json);
        using var vm = await _Client.PostAsJsonAsync($"{Root(_Vm)}/container/mounts", new AddMountPointRequest { Storage = storage, SizeGb = 2, Path = "/srv/y" }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(bind.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "bind d'un dossier de l'hôte : jamais");
            Assert.That(system.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), BodyOf(system));
            Assert.That(BodyOf(system), Does.Contain("/etc"));
            Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(vm.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(Config(_Ct), Is.EquivalentTo(before));
        });
    }

    [Test]
    public async Task ResizeContainerDisk_WhenTheRootDiskGrows_ShouldAddToItsSizeAndAudit()
    {
        // Growing a container's disk had no test.
        var before = Config(_Ct)["rootfs"];
        var size = int.Parse(before.Split(',').First(p => p.StartsWith("size=", StringComparison.Ordinal))[5..^1], System.Globalization.CultureInfo.InvariantCulture);

        using var response = await _Client.PutAsJsonAsync($"{Root(_Ct)}/config", new GuestConfigUpdateRequest { DiskResizes = [new DiskResize { Disk = "rootfs", AddGb = 3, FromBytes = (long)size << 30 }] }, ApiFactory.Json);
        // Growth followed as a task: its end is awaited (15 s at most) rather than a fixed 700 ms pause, too short on a loaded machine.
        if (response.IsSuccessStatusCode)
            await ApiCalls.WaitUntilAsync(() => Task.FromResult(Config(_Ct)["rootfs"] != before), because: $"rootfs inchangé : {before}");
        var after = Config(_Ct)["rootfs"];

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), BodyOf(response));
            Assert.That(after, Does.Contain($"size={size + 3}G"));
            Assert.That(after.Split(',')[0], Is.EqualTo(before.Split(',')[0]), "même volume");
        });
        Assert.That(await AuditAsync(AuditActions.ResizeDisk), Does.Contain(AuditActions.ResizeDisk));
    }
}
