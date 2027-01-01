using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>"Align the MTU" from Health on the fake Proxmox: a node whose bridge differs, answers of its script set by the test.</summary>
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class MtuFixIntegrationTests
{
    private const string Node = "pve-node-02";
    private const string Bridge = "vmbr1";

    [TestCase(5, "réseau occupé", "le nœud revient seul à")]
    [TestCase(6, "", "pas encore en service")]
    public async Task Apply_WhenTheNodeIsStillPuttingItsNetworkBack_ShouldNotSayItIsBack(int exit, string answered, string said)
    {
        var (factory, client, url) = await SetUpAsync();
        await using var _ = factory;
        using var __ = client;
        factory.FakePveState.SshAnswers[(Node, "net-apply")] = () => new FakeShellAnswer(0, []);
        factory.FakePveState.SshAnswers[(Node, "net-revert")] = () => new FakeShellAnswer(exit, [answered]);

        var (status, error) = await ApplyAsync(client, url);

        Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(error, Does.Contain(said).And.Contain(Node).And.Contain(answered).And.Not.Contain("ancienne configuration remise"));
    }

    [TestCase("nouveau réseau en cours d'application sur pve-node-02", 2, HttpStatusCode.OK)]
    [TestCase("nouveau réseau mal appliqué sur pve-node-02 : l'ancien va revenir", 1, HttpStatusCode.Conflict)]
    public async Task Apply_WhenTheNodeCannotKeepYet_ShouldTryAgainOnlyWhileItIsApplying(string answered, int tries, HttpStatusCode expected)
    {
        var (factory, client, url) = await SetUpAsync();
        await using var _ = factory;
        using var __ = client;
        var pve = factory.FakePveState;
        pve.SshAnswers[(Node, "net-apply")] = () =>
        {
            pve.SetNetworkForTest(Node, Bridge, "mtu", 9000);
            return new FakeShellAnswer(0, []);
        };
        var asked = 0;
        pve.SshAnswers[(Node, "net-keep")] = () => ++asked == 1 ? new FakeShellAnswer(3, []) { Errors = [answered] } : new FakeShellAnswer(0, ["kept=1"]);

        var (status, error) = await ApplyAsync(client, url);

        Assert.That((status, asked), Is.EqualTo((expected, tries)), error);
    }

    [Test]
    public async Task Apply_WhenTheBridgeHasAFixedIpv6Address_ShouldNotRefuse()
    {
        var (factory, client, url) = await SetUpAsync();
        await using var _ = factory;
        using var __ = client;
        var pve = factory.FakePveState;
        pve.SetNetworkForTest(Node, Bridge, "cidr6", "fd00::12/64");
        pve.SshAnswers[(Node, "net-apply")] = () =>
        {
            pve.SetNetworkForTest(Node, Bridge, "mtu", 9000);
            return new FakeShellAnswer(0, []);
        };
        pve.SshAnswers[(Node, "net-keep")] = () => new FakeShellAnswer(0, ["kept=1"]);

        var (status, error) = await ApplyAsync(client, url);

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), error);
    }

    [Test]
    public async Task Diagnose_WhenTheBridgeHasAnAutomaticIpv6Address_ShouldRefuseAndSendNothing()
    {
        var (factory, client, url) = await SetUpAsync();
        await using var _ = factory;
        using var __ = client;
        factory.FakePveState.SetNetworkForTest(Node, Bridge, "method6", "auto");

        var shown = (await client.GetFromJsonAsync<ApiResponse<HealthFixDto>>(url, ApiFactory.Json))!.Data!;
        var response = await client.PostAsJsonAsync(url, new HealthFixRequest { Shown = shown.Shown }, ApiFactory.Json);

        Assert.That(shown.Blocker, Does.Contain("IPv6").And.Contain(Bridge).And.Contain(Node));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
    }

    private static async Task<(ApiFactory Factory, HttpClient Client, string Url)> SetUpAsync()
    {
        var factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await factory.InitializeFakePveAsync();
        factory.FakePveState.SetNetworkForTest(Node, Bridge, "mtu", 1500);
        // A node that carries VMs under HA refuses any change of its network.
        factory.FakePveState.ClearHaForTest();
        var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Production);
        await client.PostAsync("/api/node-ssh/key", null);
        await client.PostAsync($"/api/node-ssh/test/{dc.Id}/{Node}", null);
        await client.GetAsync("/api/health?refresh=true");
        await client.ArmAsync(dc.Id);
        return (factory, client, $"/api/health/fix/{HealthCheckIds.BridgeMtu}/{Bridge}?target={dc.Id}");
    }

    private static async Task<(HttpStatusCode Status, string Error)> ApplyAsync(HttpClient client, string url)
    {
        var shown = (await client.GetFromJsonAsync<ApiResponse<HealthFixDto>>(url, ApiFactory.Json))!.Data!;
        Assert.That(shown.Blocker, Is.Null);
        var response = await client.PostAsJsonAsync(url, new HealthFixRequest { Shown = shown.Shown }, ApiFactory.Json);
        return (response.StatusCode, (await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!.Error?.Message ?? "");
    }
}
