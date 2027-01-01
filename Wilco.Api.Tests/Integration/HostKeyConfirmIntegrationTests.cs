using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;
using Wilco.Connecteur.Ssh;
using Wilco.Demo;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     SSH fingerprint kept at the first contact: read-only until a person has compared it, once per server (node, PBS, Docker host).
/// </summary>
[TestFixture]
public sealed class HostKeyConfirmIntegrationTests
{
    private const string Node = "pve-node-01";
    private const string Kept = "SHA256:cle-du-noeud";
    private const string Password = "s3cret-root";

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private NodeShell _Shell = null!;

    [TearDown]
    public async Task TearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    // ------------------------------------------------------------------ nodes

    [Test]
    public async Task UpdateScript_WhenTheFingerprintIsNotConfirmed_ShouldSendNothingUntilItIs()
    {
        var dc = await StartAsync();
        await TestAsync(dc.Id);
        var waiting = await HostAsync();
        var key = await StoredAsync();

        var refused = await UpdateScriptAsync(dc.Id);
        var before = _Shell.Commands.ToList();
        using var other = await ConfirmAsync(dc.Id, "SHA256:autre");
        using var confirmed = await ConfirmAsync(dc.Id, $" {Kept} ");
        using var again = await ConfirmAsync(dc.Id, Kept);
        var done = await UpdateScriptAsync(dc.Id);
        var audit = await GetAsync($"/api/audit?action={AuditActions.NodeSshKey}");

        Assert.Multiple(() =>
        {
            Assert.That(waiting.GetProperty("unconfirmed").GetBoolean(), Is.True);
            Assert.That(key, Is.EqualTo(("systeme.ssh.a-confirmer." + TextRules.Sha256Hex($"{dc.Id}/{Node}"), Kept)), "même ligne que l'autre cœur");
            Assert.That(refused.GetProperty("success").GetBoolean(), Is.False);
            Assert.That(refused.GetProperty("message").GetString(), Does.Contain(Kept).And.Contain("Intégrations › Nœuds Proxmox"));
            Assert.That(before, Is.All.EqualTo("check"), "rien n'est écrit sur le nœud");
            Assert.That((other.StatusCode, confirmed.StatusCode, again.StatusCode), Is.EqualTo((HttpStatusCode.Conflict, HttpStatusCode.OK, HttpStatusCode.OK)));
            Assert.That(_Shell.Commands, Does.Contain("self-update"));
            Assert.That(done.GetProperty("success").GetBoolean(), Is.True);
            Assert.That(audit.GetProperty("items").EnumerateArray().Count(i => i.GetProperty("details").GetString()!.Contains($"confirmée : {Kept}", StringComparison.Ordinal)),
                Is.EqualTo(1), "une confirmation, une ligne d'audit");
        });
        Assert.That((await HostAsync()).TryGetProperty("unconfirmed", out _), Is.False, "champ absent une fois confirmée");
        Assert.That(await StoredAsync(), Is.EqualTo(default((string, string))));
    }

    [Test]
    public async Task Run_WhenAModifyingCommandIsTheFirstContact_ShouldOnlyReadAndKeepTheFingerprint()
    {
        var dc = await StartAsync();

        var run = await RunAsync(dc.Id, NodeSshCommand.SelfUpdate);

        Assert.That((run.Success, string.Join(",", _Shell.Commands)), Is.EqualTo((false, "check")));
        Assert.That(run.Error, Does.Contain(Kept));
    }

    [Test]
    public async Task Run_WhenTheFingerprintWasKeptBeforeTheUpdate_ShouldWriteWithoutAsking()
    {
        var dc = await StartAsync();
        await using (var db = await DbAsync())
        {
            db.NodeSshHosts.Add(new NodeSshHostRow { DatacenterId = dc.Id, Node = Node, Address = "10.0.0.1", Fingerprint = Kept, PinnedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        Assert.That((await RunAsync(dc.Id, NodeSshCommand.SelfUpdate)).Success, Is.True);
    }

    [Test]
    public async Task Confirm_WhenTheHostIsForgottenThenSeenAgain_ShouldWaitAgain()
    {
        var dc = await StartAsync();
        await TestAsync(dc.Id);
        using var confirmed = await ConfirmAsync(dc.Id, Kept);
        using var forgotten = await _Client.DeleteAsync($"/api/node-ssh/hosts/{dc.Id}/{Node}");
        _Shell.HostKey = "SHA256:reinstalle";
        await TestAsync(dc.Id);
        using var old = await ConfirmAsync(dc.Id, Kept);

        Assert.That((confirmed.StatusCode, forgotten.StatusCode, old.StatusCode), Is.EqualTo((HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.Conflict)));
        Assert.That((await UpdateScriptAsync(dc.Id)).GetProperty("message").GetString(), Does.Contain("SHA256:reinstalle"));
    }

    [Test]
    public async Task Confirm_WhenAskedByAnApiKey_ShouldRefuse()
    {
        var dc = await StartAsync();
        await TestAsync(dc.Id);
        using var token = await TokenAsync();

        using var node = await ConfirmAsync(dc.Id, Kept, token);
        using var join = await token.PostAsJsonAsync($"/api/datacenters/{dc.Id}/node-join/host-key", new { name = Node, address = "10.0.0.1", hostKey = Kept });

        Assert.That((node.StatusCode, join.StatusCode), Is.EqualTo((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)));
        Assert.That(await node.Content.ReadAsStringAsync(), Does.Contain("empreinte SSH"));
        Assert.That((await HostAsync()).GetProperty("unconfirmed").GetBoolean(), Is.True);
    }

    /// <summary>The connector outside the stack keeps its own key of the node: what it saw is compared with the one kept here, before a change.</summary>
    [Test]
    public async Task Run_WhenTheRemoteConnectorSeesAnotherKey_ShouldSendNoChange()
    {
        var dc = await StartAsync(remote: true);
        await TestAsync(dc.Id);
        using var confirmed = await ConfirmAsync(dc.Id, Kept);
        _Shell.HostKey = "SHA256:autre";
        _Shell.Commands.Clear();

        var run = await RunAsync(dc.Id, NodeSshCommand.SelfUpdate);

        Assert.That((run.Success, string.Join(",", _Shell.Commands)), Is.EqualTo((false, "check")));
        Assert.That(run.Error, Does.Contain("changée").And.Contain("SHA256:autre").And.Contain(Kept));
    }

    /// <summary>The connector outside the stack has its own maintenance key: that of wilco is not needed.</summary>
    [Test]
    public async Task Test_WhenTheConnectorIsRemote_ShouldNotNeedTheKeyOfWilco()
    {
        var dc = await StartAsync(remote: true, withKey: false);

        Assert.That((await TestAsync(dc.Id)).GetProperty("success").GetBoolean(), Is.True);
        Assert.That(_Shell.Commands, Is.EqualTo(new[] { "check" }));
    }

    // ------------------------------------------------------------------ new node

    [Test]
    public async Task Join_WhenTheFingerprintIsNotGiven_ShouldNotSendThePassword()
    {
        _Factory = new ApiFactory(settings: ApiFactory.NodeShell) { AsksForHostKeys = true };
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        await _Client.PostAsync("/api/node-ssh/key", null);
        var url = $"/api/datacenters/{dc.Id}/node-join";
        var (name, address, link1) = (_Factory.FakePveState.SpareNode, _Factory.FakePveState.SpareAddress, "172.27.1.4");

        var preview = await DataAsync(await _Client.PostAsJsonAsync($"{url}/preview", new { name, address, link1 }));
        var hostKey = preview.GetProperty("hostKey").GetString();
        using var without = await _Client.PostAsJsonAsync(url, new { name, address, link1, password = Password });
        using var wrong = await _Client.PostAsJsonAsync($"{url}/host-key", new { name, address, hostKey = "SHA256:autre" });
        using var confirmed = await _Client.PostAsJsonAsync($"{url}/host-key", new { name, address, hostKey });
        using var joined = await _Client.PostAsJsonAsync(url, new { name, address, link1, password = Password, hostKey });

        Assert.Multiple(() =>
        {
            Assert.That(hostKey, Does.StartWith("SHA256:"));
            Assert.That((without.StatusCode, wrong.StatusCode, confirmed.StatusCode, joined.StatusCode),
                Is.EqualTo((HttpStatusCode.Conflict, HttpStatusCode.Conflict, HttpStatusCode.OK, HttpStatusCode.OK)));
        });
        Assert.That(await without.Content.ReadAsStringAsync(), Does.Contain(hostKey));
    }

    // ------------------------------------------------------------------ Docker

    [Test]
    public async Task Docker_WhenTheFingerprintIsNotConfirmed_ShouldReadButNotActUntilAPersonTicksIt()
    {
        var (dc, vm) = await DockerAsync();
        var url = $"/api/datacenters/{dc.Id}/guests/{vm.VmId}/docker";
        var request = new Dictionary<string, object?> { ["address"] = vm.Address, ["user"] = "wilco", ["port"] = 22, ["stacksDir"] = "/opt/stacks" };

        var saved = await DataAsync(await _Client.PutAsJsonAsync(url, request));
        var key = request["hostKey"] = saved.GetProperty("hostKey").GetString();
        var stored = await StoredAsync();
        var read = await GetAsync($"{url}/read");
        var refused = await StopAsync(url, read);
        request["hostKeyConfirmed"] = true;
        using var token = await TokenAsync();
        var byToken = await DataAsync(await token.PutAsJsonAsync(url, request));
        var ticked = await DataAsync(await _Client.PutAsJsonAsync(url, request));
        var done = await StopAsync(url, await GetAsync($"{url}/read"));
        var audit = await GetAsync($"/api/audit?action={AuditActions.DockerHost}");

        Assert.Multiple(() =>
        {
            Assert.That(saved.GetProperty("hostKeyUnconfirmed").GetBoolean(), Is.True);
            Assert.That(stored, Is.EqualTo(("systeme.docker.a-confirmer." + TextRules.Sha256Hex($"{dc.Id}/{vm.VmId}"), key)));
            Assert.That(read.GetProperty("containers").GetArrayLength(), Is.Positive, "la lecture passe");
            Assert.That(refused, Does.Contain("à confirmer").And.Contain((string)key!));
            Assert.That(byToken.GetProperty("hostKeyUnconfirmed").GetBoolean(), Is.True, "une clé d'API ne compare rien");
            Assert.That(ticked.TryGetProperty("hostKeyUnconfirmed", out _), Is.False);
            Assert.That(done, Does.Not.Contain("à confirmer"));
            Assert.That(audit.GetProperty("items").EnumerateArray().Count(i => i.GetProperty("details").GetString()!.Contains("empreinte confirmée", StringComparison.Ordinal)),
                Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Docker_WhenTheConnectionIsForgotten_ShouldForgetWhatWaited()
    {
        var (dc, vm) = await DockerAsync();
        var url = $"/api/datacenters/{dc.Id}/guests/{vm.VmId}/docker";
        await DataAsync(await _Client.PutAsJsonAsync(url, new { address = vm.Address, user = "wilco", port = 22, stacksDir = "/opt/stacks" }));
        var before = await StoredAsync();

        await DataAsync(await _Client.DeleteAsync(url));

        Assert.That((before.Key, (await StoredAsync()).Key), Is.EqualTo(("systeme.docker.a-confirmer." + TextRules.Sha256Hex($"{dc.Id}/{vm.VmId}"), (string?)null)));
    }

    [Test]
    public async Task Docker_WhenAnUnconfirmedHostIsImportedInAnEmptyDatabase_ShouldNotActUntilItIsConfirmed()
    {
        var (dc, vm) = await DockerAsync();
        var url = $"/api/datacenters/{dc.Id}/guests/{vm.VmId}/docker";
        var saved = await DataAsync(await _Client.PutAsJsonAsync(url, new { address = vm.Address, user = "wilco", port = 22, stacksDir = "/opt/stacks" }));
        var file = await ExportAsync();
        _Client.Dispose();
        await _Factory.DisposeAsync();
        await DockerFactoryAsync();

        await ImportAsync(file);

        Assert.That(await StoredAsync(), Is.EqualTo(("systeme.docker.a-confirmer." + TextRules.Sha256Hex($"{dc.Id}/{vm.VmId}"), saved.GetProperty("hostKey").GetString())));
        Assert.That(await StopAsync(url, await GetAsync($"{url}/read")), Does.Contain("à confirmer"));
    }

    [Test]
    public async Task Docker_WhenAConfirmedHostIsImportedAgain_ShouldWaitOnlyForAnotherMachine()
    {
        var (dc, vm) = await DockerAsync();
        var url = $"/api/datacenters/{dc.Id}/guests/{vm.VmId}/docker";
        var request = new Dictionary<string, object?> { ["address"] = vm.Address, ["user"] = "wilco", ["port"] = 22, ["stacksDir"] = "/opt/stacks" };
        request["hostKey"] = (await DataAsync(await _Client.PutAsJsonAsync(url, request))).GetProperty("hostKey").GetString();
        request["hostKeyConfirmed"] = true;
        await DataAsync(await _Client.PutAsJsonAsync(url, request));
        var file = await ExportAsync();

        async Task<bool> WaitsAfterAsync(Action<DockerHostRow> change)
        {
            await using (var db = await DbAsync())
            {
                change(await db.DockerHosts.SingleAsync());
                await db.AppSettings.Where(s => s.Key.StartsWith("systeme.docker.a-confirmer.")).ExecuteDeleteAsync();
                await db.SaveChangesAsync();
            }

            await ImportAsync(file);
            return (await StoredAsync()).Value == (string?)request["hostKey"];
        }

        Assert.Multiple(async () =>
        {
            Assert.That(await WaitsAfterAsync(_ => { }), Is.False, "unchanged");
            Assert.That(await WaitsAfterAsync(h => h.StacksDir = "/srv"), Is.False, "same machine");
            Assert.That(await WaitsAfterAsync(h => h.HostKey = "SHA256:other"), Is.True, "fingerprint");
            Assert.That(await WaitsAfterAsync(h => h.Address = "192.0.2.9"), Is.True, "address");
            Assert.That(await WaitsAfterAsync(h => h.Port = 2222), Is.True, "port");
        });
    }

    // ------------------------------------------------------------------ help

    /// <summary>Datacenters and SSH keys, with their secrets.</summary>
    private async Task<string> ExportAsync() => (await DataAsync(await _Client.PostAsJsonAsync("/api/configuration/export",
        new ConfigurationExportRequest { Parts = [ConfigurationParts.Datacenters, ConfigurationParts.Integrations], Secrets = ConfigurationSecrets.Encrypted, Password = "mot-de-passe-export" },
        ApiFactory.Json))).GetProperty("contentBase64").GetString()!;

    private async Task ImportAsync(string file)
    {
        var request = new ConfigurationImportRequest
        {
            ContentBase64 = file, Password = "mot-de-passe-export",
            Modes = new Dictionary<string, ConfigurationImportMode>
            {
                [ConfigurationParts.Datacenters] = ConfigurationImportMode.Merge, [ConfigurationParts.Integrations] = ConfigurationImportMode.Merge
            }
        };
        var verified = await DataAsync(await _Client.PostAsJsonAsync("/api/configuration/verifier", request, ApiFactory.Json));
        await DataAsync(await _Client.PostAsJsonAsync("/api/configuration/importer",
            request with { VerificationToken = verified.GetProperty("verificationToken").GetString() }, ApiFactory.Json));
    }

    private async Task<DatacenterDto> StartAsync(bool remote = false, bool withKey = true)
    {
        _Shell = new NodeShell();
        _Factory = new ApiFactory(extraServices: services =>
        {
            services.AddSingleton<INodeShell>(_Shell);
            if (!remote)
                return;
            var real = services.Last(d => d.ServiceType == typeof(IProxmoxClientFactory));
            services.AddSingleton(sp => RemoteFactory.Of((IProxmoxClientFactory)(real.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, real.ImplementationType!))));
            services.AddSingleton<IPbsProvisioningAccessFactory>(sp => (ProxmoxClientFactory)RemoteFactory.RealOf(sp));
            services.AddSingleton<IProvisioningAccessFactory>(sp => (ProxmoxClientFactory)RemoteFactory.RealOf(sp));
        }) { AsksForHostKeys = true };
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        if (withKey)
            Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        return await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
    }

    private async Task DockerFactoryAsync()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true", ["Wilco:SimulatedDocker"] = "true" }) { AsksForHostKeys = true };
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    private async Task<(DatacenterDto Datacenter, DockerCandidateDto Vm)> DockerAsync()
    {
        await DockerFactoryAsync();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        await _Factory.JoinNodesAsync(_Client, dc.Id);
        await _Factory.Services.GetRequiredService<INetworkService>().RefreshAllAsync(CancellationToken.None);
        await _Factory.Services.GetRequiredService<IGuestServicesService>().RefreshAllAsync(onlyNew: false, CancellationToken.None);
        await using (var db = await DbAsync())
            await db.AppSettings.Where(s => s.Key.StartsWith("systeme.ssh.a-confirmer.")).ExecuteDeleteAsync();
        var overview = await _Client.GetFromJsonAsync<ApiResponse<DockerOverviewDto>>("/api/docker", ApiFactory.Json);
        return (dc, overview!.Data!.Candidates.First(c => SimulatedDockerShell.SeedsWebStacks(c.Address)));
    }

    /// <summary>"Stop" of the first container: what its job says once finished.</summary>
    private async Task<string> StopAsync(string url, JsonElement read)
    {
        var name = read.GetProperty("containers").EnumerateArray().First(c => c.GetProperty("isRunning").GetBoolean()).GetProperty("name").GetString()!;
        var job = await DataAsync(await _Client.PostAsJsonAsync($"{url}/power",
            new DockerActionRequest { Kind = DockerTargetKind.Container, Name = name, Action = DockerAction.Stop }, ApiFactory.Json));
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (!job.GetProperty("isFinished").GetBoolean() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100);
            job = await GetAsync($"/api/jobs/{job.GetProperty("id").GetString()}");
        }

        return job.ToString();
    }

    private async Task<HttpClient> TokenAsync()
    {
        var created = await DataAsync(await _Client.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = "essai", Days = 7, Scope = ApiTokenScopes.WriteAll }));
        var client = _Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", created.GetProperty("token").GetString());
        return client;
    }

    private async Task<JsonElement> TestAsync(string dcId) => await DataAsync(await _Client.PostAsync($"/api/node-ssh/test/{dcId}/{Node}", null));

    private async Task<JsonElement> UpdateScriptAsync(string dcId) => await DataAsync(await _Client.PostAsync($"/api/node-ssh/script/{dcId}/{Node}", null));

    private Task<HttpResponseMessage> ConfirmAsync(string dcId, string fingerprint, HttpClient? client = null) =>
        (client ?? _Client).PostAsJsonAsync($"/api/node-ssh/hosts/{dcId}/{Node}/confirm", new { fingerprint });

    private async Task<NodeSshRun> RunAsync(string dcId, NodeSshCommand command)
    {
        var record = await _Factory.Services.GetRequiredService<IInventoryService>().GetDatacenterAsync(dcId, CancellationToken.None);
        return await _Factory.Services.GetRequiredService<NodeSshService>().RunAsync(record, Node, command, AppUser.System, _ => Task.CompletedTask, CancellationToken.None);
    }

    private async Task<JsonElement> HostAsync() => (await GetAsync("/api/node-ssh")).GetProperty("hosts").EnumerateArray().Single();

    private async Task<JsonElement> GetAsync(string url) => await DataAsync(await _Client.GetAsync(url));

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        using var _ = response;
        var text = await response.Content.ReadAsStringAsync();
        Assert.That(response.IsSuccessStatusCode, Is.True, text);
        return JsonDocument.Parse(text).RootElement.GetProperty("data");
    }

    private Task<WilcoDbContext> DbAsync() => _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();

    /// <summary>The one fingerprint that waits; default: none.</summary>
    private async Task<(string Key, string Value)> StoredAsync()
    {
        await using var db = await DbAsync();
        var row = await db.AppSettings.AsNoTracking().SingleOrDefaultAsync(s => s.Key.Contains(".a-confirmer."));
        return row is null ? default : (row.Key, row.Value);
    }

    /// <summary>Node that answers every command like "check", with a host key that a test may change.</summary>
    private sealed class NodeShell : INodeShell
    {
        public string HostKey { get; set; } = Kept;

        public List<string> Commands { get; } = [];

        public async Task<NodeShellResult> ExecuteAsync(NodeShellTarget target, string command, Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct)
        {
            Commands.Add(command);
            await onLines([$"{NodeSshRules.CheckAnswer}{NodeSshRules.ScriptVersionText} {Node}"]);
            return new NodeShellResult(0, HostKey);
        }
    }
}

/// <summary>Real client factory whose datacenters are all served by a connector outside the stack, as seen by the services.</summary>
internal class RemoteFactory : DispatchProxy
{
    private IProxmoxClientFactory _Real = null!;

    public static IProxmoxClientFactory Of(IProxmoxClientFactory real)
    {
        var proxy = Create<IProxmoxClientFactory, RemoteFactory>();
        ((RemoteFactory)(object)proxy)._Real = real;
        return proxy;
    }

    public static IProxmoxClientFactory RealOf(IServiceProvider services) => ((RemoteFactory)services.GetRequiredService<IProxmoxClientFactory>())._Real;

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
        targetMethod!.Name == nameof(IProxmoxClientFactory.IsRemote) ? true : targetMethod.Invoke(_Real, args);
}
