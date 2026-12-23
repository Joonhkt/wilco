using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "Force stop" of a VM under HA during a clean shutdown: Proxmox refuses the "overrule-shutdown" option for an HA resource
///     (400, "Parameter verification failed. — overrule-shutdown : Not applicable for HA resources"); the fake Proxmox does the same, and
///     the application never sends it under HA: the forced stop succeeds.
/// </summary>
[TestFixture]
public sealed class ForceStopHaIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp() => _Factory = new ApiFactory();

    // One API per class: database reset and fake Proxmox rebuilt before each test, without restart.
    [SetUp]
    public Task SetUp() => _Factory.ResetAsync();

    [TearDown]
    public void TearDown()
    {
        _Client?.Dispose();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Factory.DisposeAsync();

    [Test]
    public async Task ForceStop_WhenTheVmIsUnderHaDuringACleanShutdown_ShouldSucceedWithoutTheOverruleOption()
    {
        // Clean shutdown long enough to still be running when the forced stop is sent.
        await _Factory.InitializeFakePveAsync(pve => pve with { TaskDuration = TimeSpan.FromSeconds(4) });
        _Client = _Factory.CreateClient();
        var state = _Factory.FakePveState;
        var vm = state.Resources().Where(r => r["type"] is "qemu" && r["status"] is "running" && r["template"] is 0 && !r.ContainsKey("hastate"))
            .Select(r => (int)r["vmid"]!).First();
        state.SetHa($"vm:{vm}", "started", null, create: true);
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var power = $"/api/datacenters/{dc.Id}/guests/{vm}/power";

        var shutdown = await _Client.PostAsJsonAsync(power, new PowerRequest { Action = PowerAction.Shutdown }, ApiFactory.Json);
        var forced = await _Client.PostAsJsonAsync(power, new PowerRequest { Action = PowerAction.Stop }, ApiFactory.Json);
        var body = await forced.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(shutdown.StatusCode, Is.EqualTo(HttpStatusCode.OK), "arrêt propre lancé");
            Assert.That(forced.StatusCode, Is.EqualTo(HttpStatusCode.OK), body?.Error?.Message);
            Assert.That(body?.Data?.Upid, Does.StartWith("UPID:"), "l'arrêt forcé est une tâche, pas un refus 400 de Proxmox");
        });
    }

    [Test]
    public void Power_WhenAnHaResourceGetsTheOverruleOption_ShouldRefuseWithTheRealErrorOfProxmox()
    {
        var state = new FakePveState(new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.FromMinutes(5) });
        var running = state.Resources().Where(r => r["type"] is "qemu" && r["status"] is "running" && r["template"] is 0 && !r.ContainsKey("hastate"))
            .Select(r => ((string)r["node"]!, (int)r["vmid"]!)).Take(2).ToList();
        var (underHa, plain) = (state.Guest(running[0].Item1, "qemu", running[0].Item2), state.Guest(running[1].Item1, "qemu", running[1].Item2));
        state.SetHa(underHa.Sid, "started", null, create: true);

        var refused = Assert.Throws<FakePveException>(() => state.Power(underHa, "stop", 180, overruleShutdown: true))!;

        Assert.Multiple(() =>
        {
            Assert.That(refused.Status, Is.EqualTo(400));
            Assert.That(refused.Message, Is.EqualTo("Parameter verification failed."));
            Assert.That(refused.Errors, Is.EqualTo(new Dictionary<string, string> { ["overrule-shutdown"] = "Not applicable for HA resources" }));
            Assert.That(() => state.Power(underHa, "stop", 180, overruleShutdown: false), Throws.Nothing, "sans l'option, l'arrêt d'une VM sous HA passe");
            Assert.That(() => state.Power(plain, "stop", 180, overruleShutdown: true), Throws.Nothing, "hors HA, l'option est permise (Proxmox 8.1)");
        });
    }
}
