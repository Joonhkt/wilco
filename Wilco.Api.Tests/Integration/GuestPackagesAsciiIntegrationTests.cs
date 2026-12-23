using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     SSH key script too old: the fake Proxmox makes the QEMU agent fail on an accented argument,
///     like Debian 13 ("got timeout", code 125). Updating a VM first installs an up-to-date script, in ASCII, then succeeds.
/// </summary>
[TestFixture]
public sealed class GuestPackagesAsciiIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;
    private List<GuestPackagesGuestDto> _Guests = [];

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync(pve: o => o with { SshScriptVersion = 25 });
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            await _Client.PostAsync($"/api/node-ssh/test/{_Datacenter.Id}/{node}", null);
        await _Factory.Services.GetRequiredService<IGuestServicesService>().RefreshAllAsync(onlyNew: false, CancellationToken.None);
        var running = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={_Datacenter.Id}", ApiFactory.Json))!.Data!.Guests
            .Where(g => g is { IsRunning: true, IsTemplate: false }).ToList();
        var plan = await _Client.PostAsJsonAsync("/api/guest-packages/plan",
            new GuestPackagesPlanRequest { Targets = [.. running.Select(g => new GuestTarget { DatacenterId = _Datacenter.Id, VmId = g.VmId })] }, ApiFactory.Json);
        _Guests = [.. (await plan.Content.ReadFromJsonAsync<ApiResponse<GuestPackagesPlanDto>>(ApiFactory.Json))!.Data!.Guests];
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Start_WhenTheNodeScriptIsVersion25_ShouldPutVersion26ThenUpdateWithoutTimeout()
    {
        var guest = _Guests.First(g => g is { Blocked: null, Manager: "apt", Type: GuestType.Qemu, Windows: false, Node: "pve-node-02" }
                                       && g.VmId % 10 != 3 && g.VmId % 9 != 4);
        var response = await _Client.PostAsJsonAsync("/api/guest-packages", new GuestPackagesRequest
        {
            Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = guest.VmId }], Mode = PackageUpdateMode.Security, Snapshot = false
        }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        var job = await WaitForJobAsync(body.Data!.Id);

        Assert.Multiple(() =>
        {
            Assert.That(job.Steps.Select(s => s.State), Has.None.EqualTo(JobState.Error), string.Join(" ; ", job.Steps.Select(s => s.Message)));
            Assert.That(job.Steps.Select(s => s.Message ?? ""), Has.None.Contains("got timeout"), "agent QEMU jamais tombé");
            Assert.That(_Factory.FakePveState.Shell("pve-node-02").Version, Is.EqualTo(NodeSshRules.ScriptVersion), "script mis à jour avant la commande");
        });
    }

    [Test]
    public async Task Read_WhenTheNodeScriptIsVersion25_ShouldRefuseAsOldScriptWithoutReachingTheGuest()
    {
        // A node other than the update's: its script stays old (a reading never updates it).
        var guest = _Guests.First(g => g is { Type: GuestType.Qemu, Windows: false, Node: "pve-node-03" });
        var datacenter = await _Factory.Services.GetRequiredService<IInventoryService>().GetDatacenterAsync(_Datacenter.Id, CancellationToken.None);
        var ssh = _Factory.Services.GetRequiredService<NodeSshService>();
        var status = await ssh.RunAsync(datacenter, guest.Node, NodeSshCommand.PkgStatus, AppUser.System, static _ => Task.CompletedTask, CancellationToken.None,
            PackageUpdateRules.StatusArgument(guest.VmId, "a1b2c3d4e5f6", 0));
        var pending = await ssh.RunAsync(datacenter, guest.Node, NodeSshCommand.PkgPending, AppUser.System, static _ => Task.CompletedTask, CancellationToken.None,
            NodeSshRules.ListenArgument([guest.VmId]));
        var expected = string.Format(CultureInfo.CurrentCulture, Messages.NodeSsh_ScriptOutdated, guest.Node, 25, NodeSshRules.PackagesAsciiSince);

        Assert.Multiple(() =>
        {
            Assert.That((status.Success, status.Error), Is.EqualTo((false, expected)), "« script ancien », rien lancé dans la VM");
            Assert.That((pending.Success, pending.Error), Is.EqualTo((false, expected)));
            Assert.That(_Factory.FakePveState.Shell(guest.Node).Version, Is.EqualTo(25));
        });
    }

    private Task<JobDto> WaitForJobAsync(string id) => _Client.PollJobAsync(id, 150);
}
