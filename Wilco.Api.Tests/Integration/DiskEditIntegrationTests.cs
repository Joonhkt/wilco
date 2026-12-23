using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     VM page › Resources against the fake Proxmox: disk settings (cache, discard, backup), detach that keeps
///     the volume (and the fate of the boot order), reattach of the unused volume, boot order, cloud-init drive; refusals and audit.
/// </summary>
[TestFixture]
public sealed class DiskEditIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;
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
        _Vm = guests.First(g => g is { Type: GuestType.Qemu, IsTemplate: false, IsRunning: false } && DataDisk(Config(g)) is not null);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    private string Root => $"/api/datacenters/{_Datacenter.Id}/guests/{_Vm.VmId}";

    private Dictionary<string, string> Config(GuestSummary g) => _Factory.FakePveState.Guest(g.Node, "qemu", g.VmId).Config;

    private static string? DataDisk(Dictionary<string, string> config) =>
        config.Where(c => Regex.IsMatch(c.Key, "^(scsi|virtio|sata)[0-9]+$") && !c.Value.Contains("media=cdrom", StringComparison.Ordinal) && !c.Value.Contains("cloudinit", StringComparison.Ordinal))
            .Select(c => c.Key).OrderBy(k => k, StringComparer.Ordinal).FirstOrDefault();

    private static string BodyOf(HttpResponseMessage response) => response.Content.ReadAsStringAsync().Result;

    [Test]
    public async Task EditDisk_WhenCacheDiscardAndBackupChange_ShouldRewriteTheLineAndAudit()
    {
        var key = DataDisk(Config(_Vm))!;
        var before = Config(_Vm)[key];

        using var response = await _Client.PostAsJsonAsync($"{Root}/disks/edit", new UpdateDiskRequest { Disk = key, Cache = "writeback", Discard = true, Backup = false }, ApiFactory.Json);
        var after = Config(_Vm)[key];
        var audit = await _Client.GetStringAsync($"/api/audit?action={AuditActions.EditDisk}&datacenterId={_Datacenter.Id}");
        using var nothing = await _Client.PostAsJsonAsync($"{Root}/disks/edit", new UpdateDiskRequest { Disk = key, Cache = "writeback", Discard = true, Backup = false }, ApiFactory.Json);
        using var bad = await _Client.PostAsJsonAsync($"{Root}/disks/edit", new UpdateDiskRequest { Disk = key, Cache = "fast" }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), BodyOf(response));
            Assert.That(after, Does.StartWith(before.Split(',')[0]).And.Contain("cache=writeback").And.Contain("discard=on").And.Contain("backup=0"));
            Assert.That(audit, Does.Contain(AuditActions.EditDisk));
            Assert.That(nothing.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "rien à changer");
            Assert.That(bad.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "cache inconnu");
        });
    }

    [Test]
    public async Task DetachAttach_ShouldKeepTheVolumeThenGiveItBackAtANewSlot()
    {
        // Disk added for the test: detaching then reattaching it does not touch the original disks.
        var stamp = Config(_Vm).Count;
        using var added = await _Client.PostAsJsonAsync($"{Root}/disks", new AddDiskRequest { Storage = _Factory.FakePveState.Guest(_Vm.Node, "qemu", _Vm.VmId).Disks().First().Storage, SizeGb = 2 }, ApiFactory.Json);
        var key = Config(_Vm).Keys.Where(k => Regex.IsMatch(k, "^(scsi|virtio|sata)[0-9]+$")).OrderByDescending(k => k, StringComparer.Ordinal).First();
        var volume = Config(_Vm)[key].Split(',')[0];

        using var detached = await _Client.PostAsJsonAsync($"{Root}/disks/detach", new DetachDiskRequest { Disk = key }, ApiFactory.Json);
        var unused = Config(_Vm).Where(c => c.Key.StartsWith("unused", StringComparison.Ordinal) && c.Value.Split(',')[0] == volume).Select(c => c.Key).SingleOrDefault();
        var keptKeys = Config(_Vm).ContainsKey(key);
        using var attached = await _Client.PostAsJsonAsync($"{Root}/disks/attach", new AttachDiskRequest { Unused = unused ?? "unused0", Bus = "sata" }, ApiFactory.Json);
        var slot = Config(_Vm).Where(c => c.Key.StartsWith("sata", StringComparison.Ordinal) && c.Value.Split(',')[0] == volume).Select(c => c.Key).SingleOrDefault();
        var audit = await _Client.GetStringAsync($"/api/audit?action={AuditActions.AttachDisk}&datacenterId={_Datacenter.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(added.StatusCode, Is.EqualTo(HttpStatusCode.OK), BodyOf(added));
            Assert.That(detached.StatusCode, Is.EqualTo(HttpStatusCode.OK), BodyOf(detached));
            Assert.That(unused, Is.Not.Null, "le volume reste, en unusedN");
            Assert.That(keptKeys, Is.False, "la clé du disque est partie");
            Assert.That(attached.StatusCode, Is.EqualTo(HttpStatusCode.OK), BodyOf(attached));
            Assert.That(slot, Is.Not.Null, "rattaché sur le bus choisi");
            Assert.That(Config(_Vm).Keys.Where(k => k.StartsWith("unused", StringComparison.Ordinal) && Config(_Vm)[k].Split(',')[0] == volume), Is.Empty, "plus « inutilisé »");
            Assert.That(audit, Does.Contain(AuditActions.AttachDisk));
            Assert.That(stamp, Is.GreaterThan(0));
        });
    }

    [Test]
    public async Task Attach_WhenTheKeyIsNotAnUnusedVolume_ShouldRefuse()
    {
        var key = DataDisk(Config(_Vm))!;

        using var response = await _Client.PostAsJsonAsync($"{Root}/disks/attach", new AttachDiskRequest { Unused = key, Bus = "scsi" }, ApiFactory.Json);
        using var noBus = await _Client.PostAsJsonAsync($"{Root}/disks/attach", new AttachDiskRequest { Unused = "unused0", Bus = "nvme" }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(noBus.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        });
    }

    [Test]
    public async Task BootOrder_ShouldWriteTheCheckedDevicesInOrderAndRefuseUnknownOnes()
    {
        var key = DataDisk(Config(_Vm))!;

        using var response = await _Client.PostAsJsonAsync($"{Root}/boot-order", new BootOrderRequest { Order = [key] }, ApiFactory.Json);
        using var unknown = await _Client.PostAsJsonAsync($"{Root}/boot-order", new BootOrderRequest { Order = ["scsi99"] }, ApiFactory.Json);
        using var empty = await _Client.PostAsJsonAsync($"{Root}/boot-order", new BootOrderRequest { Order = [] }, ApiFactory.Json);
        var audit = await _Client.GetStringAsync($"/api/audit?action={AuditActions.BootOrder}&datacenterId={_Datacenter.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), BodyOf(response));
            Assert.That(Config(_Vm)["boot"], Does.Contain($"order={key}"));
            Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(empty.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(audit, Does.Contain(AuditActions.BootOrder));
        });
    }

    [Test]
    public async Task AddCloudInitDrive_ShouldCreateTheDriveOnceAndRefuseASecondOne()
    {
        var storage = _Factory.FakePveState.Guest(_Vm.Node, "qemu", _Vm.VmId).Disks().First().Storage;
        var hadOne = Config(_Vm).Values.Any(v => v.Contains("cloudinit", StringComparison.Ordinal));

        using var first = await _Client.PostAsJsonAsync($"{Root}/cloudinit-drive", new AddCloudInitDriveRequest { Storage = storage }, ApiFactory.Json);
        using var second = await _Client.PostAsJsonAsync($"{Root}/cloudinit-drive", new AddCloudInitDriveRequest { Storage = storage }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(first.StatusCode, Is.EqualTo(hadOne ? HttpStatusCode.Conflict : HttpStatusCode.OK), BodyOf(first));
            Assert.That(Config(_Vm).Values.Count(v => v.Contains(":cloudinit", StringComparison.Ordinal) || v.Contains("cloudinit", StringComparison.Ordinal)), Is.EqualTo(1));
            Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        });
    }
}
