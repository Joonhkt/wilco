using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>Packages of a host chosen from a vulnerability: updated alone by the in-place maintenance, or nothing at all.</summary>
[TestFixture]
public sealed class HostPackagesIntegrationTests
{
    private const string Node = "pve-node-01", Package = "pve-manager";

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    [SetUp]
    public async Task SetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync(o => o with { CephFlags = [], CephRecovery = TimeSpan.Zero });
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [TearDown]
    public async Task TearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Start_WhenAPackageIsChosen_ShouldUpdateItAlone()
    {
        await JoinAsync();
        _Factory.FakePveState.SshAnswers[(Node, "host-packages")] = () => new FakeShellAnswer(0, ["os=debian|13|Debian GNU/Linux 13 (trixie)", "pkgs=dpkg", $"pkg={Package}|9.9.9|{Package}|9.9.9"]);

        var started = await StartAsync([Package]);
        Assert.That(started.Success, Is.True, started.Error?.Message);
        var done = await _Client.WaitJobAsync(started.Data!.Id, 150);
        var read = _Factory.Services.GetRequiredService<IGuestSoftwareStore>().Get(_Datacenter.Id, HostSoftwareRules.NodeKey(Node))?.Read;

        Assert.Multiple(() =>
        {
            Assert.That(done.Failed, Is.Zero, string.Join(" ; ", done.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
            Assert.That(done.Title, Does.Contain(Package));
            Assert.That(read?.Packages.Single().Version, Is.EqualTo("9.9.9"), "the vulnerabilities follow without waiting for the night");
            Assert.That(done.Steps.Select(s => s.Label), Has.Member(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Step_GuardInPlace, Node)), "the host is not stopped");
            Assert.That(_Factory.FakePveState.PendingPackages(Node), Is.Not.Empty.And.No.Member(Package), "the others stay pending");
        });
    }

    [Test]
    public async Task Start_WhenAPackageWouldBeRemoved_ShouldInstallNothingAndNameIt()
    {
        await JoinAsync();
        _Factory.FakePveState.SshAnswers[(Node, "upgrade-only")] = () => new FakeShellAnswer(3, ["Remv proxmox-ve [9.0.0]", "packages would be removed: nothing installed"]);

        var started = await StartAsync([Package]);
        Assert.That(started.Success, Is.True, started.Error?.Message);
        var stopped = await _Client.WaitJobAsync(started.Data!.Id, 150, j => j.IsFinished || j.Steps.Any(s => s.Manual is not null));

        Assert.Multiple(() =>
        {
            Assert.That(stopped.Steps.Select(s => s.Manual?.Instruction ?? ""), Has.Some.Contains("proxmox-ve"));
            Assert.That(_Factory.FakePveState.PendingPackages(Node), Has.Member(Package));
        });
    }

    [Test]
    public async Task Start_WhenTheScriptIsOld_ShouldRefuseAPackageAloneAndKeepEverything()
    {
        _Factory.FakePveState.Shell(Node).Downgrade(NodeSshRules.UpgradeOnlySince - 1);
        await JoinAsync();

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/maintenance/{Node}/preview", Request([]), ApiFactory.Json);
        var preview = (await response.Content.ReadFromJsonAsync<ApiResponse<MaintenancePreviewDto>>(ApiFactory.Json))!.Data!;
        var refused = await StartAsync([Package]);

        Assert.Multiple(() =>
        {
            Assert.That(preview.PackagesBlocked, Does.Contain("1.0.0-beta.6"));
            Assert.That(preview.Blocked, Is.Null, "everything can still be updated");
            Assert.That(refused.Error?.Message, Does.Contain("1.0.0-beta.6"));
            Assert.That(_Factory.FakePveState.PendingPackages(Node), Has.Member(Package));
        });
    }

    private async Task JoinAsync() =>
        Assert.That((await _Client.PostAsync($"/api/node-ssh/test/{_Datacenter.Id}/{Node}", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));

    private static MaintenanceRequest Request(IReadOnlyList<string> packages) =>
        new() { Operations = MaintenancePlanner.UpdateOnly, UpdateInPlace = true, Packages = packages };

    private async Task<ApiResponse<JobDto>> StartAsync(IReadOnlyList<string> packages)
    {
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/maintenance/{Node}", Request(packages), ApiFactory.Json);
        return (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
    }
}
