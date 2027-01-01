using System.Diagnostics;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wilco.Api.Data;
using Wilco.Api.LinkedModules;
using Wilco.Api.Services;
using Wilco.Connecteur.Ssh;
using Wilco.Demo;
using Wilco.FakePve;
using static Entities.Localization.Text;
using Far = Wilco.Api.Tests.Integration.ModuleServersIntegrationTests.Far;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "modules take-back" as it is typed on the server: the program itself, on the database of a wilco that runs, then that has stopped. wilco then starts
///     again, its module still there, and reaches the server itself.
/// </summary>
[TestFixture]
public sealed class ModuleWayBackIntegrationTests
{
    private const string _Place = ModuleServersIntegrationTests._New;
    private const string _ServicesUrl = "http://fake-services.test";

    private string _Database = null!;
    private string _Data = null!;
    private string _Connection = null!;
    private NpgsqlConnection _Server = null!;
    private readonly string _MasterKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private WebApplication _Services = null!;
    private ApiFactory? _Wilco;
    private HttpClient _Client = null!;
    private string _Datacenter = null!;
    private string _Module = null!;
    private Far _Far = null!;

    /// <summary>The Docker host does not have the key of wilco.</summary>
    private bool _IsKeyMissing;

    private ModulePlaces Places => _Wilco!.Services.GetRequiredService<ModulePlaces>();
    private ModuleLinks Links => _Wilco!.Services.GetRequiredService<ModuleLinks>();

    [SetUp]
    public async Task SetUp()
    {
        await using var factory = new ApiFactory();
        var server = new NpgsqlConnectionStringBuilder(factory.ConnectionString);
        _Database = "wilco_t_back_" + Guid.NewGuid().ToString("N")[..10];
        _Data = Directory.CreateTempSubdirectory("wilco-back-").FullName;
        _Connection = new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = _Database }.ConnectionString;
        _Server = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = "postgres", Pooling = false }.ConnectionString);
        await _Server.OpenAsync();
        // Name generated above, never from external input.
        await ExecuteAsync($"CREATE DATABASE {_Database}");
        _IsKeyMissing = false;
        _Services = FakeServicesApp.Build(new FakeServicesOptions { SmtpPort = -1 }, configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();
        await StartAsync();
        _Datacenter = (await ApiFactory.CreateDatacenterAsync(_Client)).Id;
        await _Client.ArmAsync(_Datacenter);
    }

    [TearDown]
    public async Task TearDown()
    {
        await StopAsync();
        await _Services.DisposeAsync();
        await ExecuteAsync($"DROP DATABASE IF EXISTS {_Database} WITH (FORCE)");
        await _Server.DisposeAsync();
        Directory.Delete(_Data, recursive: true);
    }

    [Test]
    public async Task TakeBack_WhenTypedOnTheServer_ShouldWaitForWilcoToStopThenGiveTheServerBackWithItsSecret()
    {
        await LinkAsync(ModuleServers.Pbs, adds: false);
        var id = (await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/pbs", ApiFactory.FakePbsServer())).Id;
        await Places.GiveAsync("pbs", id, _Place, CancellationToken.None);

        var (exit, said) = await TypedAsync("pbs", id);

        Assert.That((exit, said.Trim()), Is.EqualTo((1, Messages.Module_Back_Running)));
        Assert.That(await Places.IsGivenAsync("pbs", id, CancellationToken.None), Is.True);

        said = await TakenBackAsync("pbs", id);

        Assert.That(said, Does.Contain(F(Messages.Module_Back_Done, "PBS Paris")).And.Not.Contain(F(Messages.Module_Back_Secret, ApiFactory.FakePbsToken)));
        await PbsServesAsync(id);
        await using var db = await _Wilco!.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        Assert.That((await db.AuditLog.AsNoTracking().Where(e => e.EntityId == id).ToListAsync()).Select(e => e.DetailParts ?? ""),
            Has.One.Contains(nameof(Messages.AuditText_Module_TakenBack)));
    }

    [Test]
    public async Task TakeBack_WhenItsModuleAddedThePbs_ShouldAskForItsSecretThenServe()
    {
        await LinkAsync(ModuleServers.Pbs, adds: true);
        var typed = ApiFactory.FakePbsServer();
        var added = await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/pbs", typed);
        Assert.That(added.HasTokenSecret, Is.False);

        var said = await TakenBackAsync("pbs", added.Id);

        Assert.That(said, Does.Contain(F(Messages.Module_Back_Secret, typed.TokenId)));
        Assert.That((await SendAsync<PbsOverviewDto>(HttpMethod.Get, $"/api/pbs/{added.Id}/overview?refresh=true")).Reachable, Is.False);
        Assert.That((await SendAsync<DatacenterDto>(HttpMethod.Put, $"/api/pbs/{added.Id}", typed)).HasTokenSecret, Is.True);
        await PbsServesAsync(added.Id);
    }

    // Its module opens the host with a key of its own: that of wilco goes there with "Connect", as for any host.
    [TestCase(false)]
    [TestCase(true)]
    public async Task TakeBack_WhenItIsADockerHost_ShouldServeOnceTheKeyOfWilcoIsThere(bool isAddedByItsModule)
    {
        await _Client.PostAsync("/api/node-ssh/key", null);
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            await _Client.PostAsync($"/api/node-ssh/test/{_Datacenter}/{node}", null);
        await _Wilco!.Services.GetRequiredService<INetworkService>().RefreshAllAsync(CancellationToken.None);
        await _Wilco.Services.GetRequiredService<IGuestServicesService>().RefreshAllAsync(onlyNew: false, CancellationToken.None);
        var vm = (await SendAsync<DockerOverviewDto>(HttpMethod.Get, "/api/docker")).Candidates.First(c => SimulatedDockerShell.SeedsWebStacks(c.Address));
        var (path, record) = ($"/api/datacenters/{_Datacenter}/guests/{vm.VmId}/docker", $"{_Datacenter}/{vm.VmId}");
        await LinkAsync(ModuleServers.Docker, isAddedByItsModule);
        await SendAsync<DockerHostDto>(HttpMethod.Put, path, new DockerHostRequest
        {
            Address = vm.Address, User = "wilco", StacksDir = "/opt/stacks", HostKeyConfirmed = true,
            // The one that the played host shows.
            HostKey = "SHA256:" + Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("docker-host:" + vm.Address))).TrimEnd('=')
        });
        if (!isAddedByItsModule)
            await Places.GiveAsync("docker", record, _Place, CancellationToken.None);
        Assert.That(await Places.OfAsync("docker", record, CancellationToken.None), Is.EqualTo(_Place));
        _IsKeyMissing = isAddedByItsModule;

        var said = await TakenBackAsync("docker", record);

        Assert.That(said, Does.Contain(F(Messages.Module_Back_Done, vm.Address)).And.Contain(Messages.Module_Back_Key));
        if (isAddedByItsModule)
        {
            Assert.That((await SendAsync<DockerHostReadDto>(HttpMethod.Get, $"{path}/read")).Error, Does.Contain(F(Messages.Docker_KeyRefused, "wilco")));
            Assert.That((await SendAsync<DockerTryDto>(HttpMethod.Post, $"{path}/agent-key",
                new DockerAgentKeyRequest { User = "wilco", Step = DockerAccessStep.ReadWrite })).Error, Is.Null);
            _IsKeyMissing = false;
        }

        var read = await SendAsync<DockerHostReadDto>(HttpMethod.Get, $"{path}/read");
        Assert.That((read.Error, read.Containers.Any(c => c.Name == "web-nginx-1")), Is.EqualTo(((string?)null, true)));
        var job = await SendAsync<JobDto>(HttpMethod.Post, $"{path}/power",
            new DockerActionRequest { Kind = DockerTargetKind.Container, Name = "web-nginx-1", Action = DockerAction.Restart });
        Assert.That((await _Client.WaitJobAsync(job.Id, 60)).State, Is.EqualTo(JobState.Ok));
        Assert.That(_Far.Orders, Is.Empty);
    }

    [TestCase(ReverseProxyKind.HaProxy, false)]
    [TestCase(ReverseProxyKind.HaProxy, true)]
    [TestCase(ReverseProxyKind.Traefik, false)]
    public async Task TakeBack_WhenItIsAReverseProxy_ShouldServeAgainWithNothingToType(ReverseProxyKind kind, bool isAddedByItsModule)
    {
        var isHaProxy = kind == ReverseProxyKind.HaProxy;
        var product = ProxyModules.ProductOf(kind);
        await LinkAsync(product, isAddedByItsModule);
        await _Client.PostAsync("/api/node-ssh/key", null);
        var id = (await SendAsync<ReverseProxyDto>(HttpMethod.Post, "/api/reverse-proxies", isHaProxy
            ? new ReverseProxyRequest
            {
                Name = "Front", Kind = kind, Address = "haproxy.demo.local", Username = FakeReverseProxies.HaProxyUser, ConfigPath = FakeReverseProxies.HaProxyConfigPath,
                HostKey = FakeReverseProxies.HaProxyHostKey, HostKeyConfirmed = true
            }
            : new ReverseProxyRequest { Name = "Front", Kind = kind, Address = _ServicesUrl + "/traefik", Username = "admin", Secret = "traefik-password" })).Id;
        if (!isAddedByItsModule)
            await Places.GiveAsync(product, id, _Place, CancellationToken.None);
        Assert.That(await Places.OfAsync(product, id, CancellationToken.None), Is.EqualTo(_Place));

        var said = await TakenBackAsync(product, id);

        Assert.That(said, Does.Contain(F(Messages.Module_Back_Done, "Front")));
        Assert.That(said.Contains(Messages.Module_Back_Key, StringComparison.Ordinal), Is.EqualTo(isHaProxy));
        var target = (await _Wilco!.Services.GetRequiredService<IReverseProxyStore>().GetTargetsAsync(CancellationToken.None)).Single(t => t.Proxy.Id == id);
        Assert.That(target.Secret, Is.EqualTo(isHaProxy ? null : "traefik-password"));
        var path = $"/api/reverse-proxies/{id}";
        var read = await SendAsync<ReverseProxyReadingDto>(HttpMethod.Post, $"{path}/read");
        Assert.That((read.State, read.Sites.Count > 0), Is.EqualTo((ReverseProxyReadState.Read, true)), read.Error);
        var preview = await SendAsync<ReverseProxySitePreviewDto>(HttpMethod.Post, $"{path}/sites/preview", new ReverseProxySiteRequest
        {
            Change = ReverseProxySiteChange.Add, Hosts = [$"back-{id[..8]}.example.com"], Target = "192.0.2.61:80", EntryPoint = isHaProxy ? "https_in" : "websecure",
            Tls = ReverseProxySiteTls.ProxyCertificate
        });
        var applied = await SendAsync<ReverseProxySiteResultDto>(HttpMethod.Post, $"{path}/sites/apply", new ReverseProxySiteApplyRequest { PreviewId = preview.PreviewId });
        Assert.That(applied.Applied, Is.True, applied.Message);
        Assert.That(_Far.Orders, Is.Empty);
    }

    [TestCase(ModuleServers.Pbs)]
    [TestCase("traefik")]
    public async Task TakeBack_WhenItsSecretWasErasedWithTheLink_ShouldSayWhatToTypeThenServe(string kind)
    {
        var isPbs = kind == ModuleServers.Pbs;
        await LinkAsync(kind, adds: false);
        var pbs = ApiFactory.FakePbsServer();
        var proxy = new ReverseProxyRequest { Name = "Front", Kind = ReverseProxyKind.Traefik, Address = _ServicesUrl + "/traefik", Username = "admin", Secret = "traefik-password" };
        var id = isPbs ? (await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/pbs", pbs)).Id : (await SendAsync<ReverseProxyDto>(HttpMethod.Post, "/api/reverse-proxies", proxy)).Id;
        _Far.Giving["server.status"] = """{"version":"4.0","partial":false}""";
        _Far.Giving["datastore.list"] = """{"datastores":[]}""";
        _Far.Giving["proxy.state"] = """{"state":"read"}""";
        _Far.Giving["site.list"] = "[]";
        var linked = await SendAsync<ModulePlaceLinkedDto>(HttpMethod.Post, "/api/modules/places/link",
            new ModulePlaceLinkRequest { Kind = kind, Record = id, Place = _Place, ForgetSecret = true, Confirmed = true });
        Assert.That(linked, Is.EqualTo(new ModulePlaceLinkedDto(true, null)));

        var said = await TakenBackAsync(kind, id);

        Assert.That(said, Does.Contain(isPbs ? F(Messages.Module_Back_Secret, pbs.TokenId) : F(Messages.Module_Back_Password, "admin")));
        if (isPbs)
        {
            Assert.That((await SendAsync<DatacenterDto>(HttpMethod.Put, $"/api/pbs/{id}", pbs)).HasTokenSecret, Is.True);
            await PbsServesAsync(id);
            return;
        }

        Assert.That((await SendAsync<ReverseProxyDto>(HttpMethod.Put, $"/api/reverse-proxies/{id}", proxy)).HasSecret, Is.True);
        Assert.That((await SendAsync<ReverseProxyReadingDto>(HttpMethod.Post, $"/api/reverse-proxies/{id}/read")).State, Is.EqualTo(ReverseProxyReadState.Read));
    }

    [Test]
    public async Task TakeBack_WhenThereIsNothingToTakeBack_ShouldSayWhyAndWhatIsGiven()
    {
        await LinkAsync(ModuleServers.Pbs, adds: true);
        var given = (await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/pbs", ApiFactory.FakePbsServer())).Id;
        // Gone or not, its module changes nothing here.
        await Links.RemoveAsync(_Module);
        await StopAsync();

        var unknown = await TypedAsync("pbs", "nobody");
        // Would otherwise start a wilco that nobody asked for.
        var incomplete = await TypedAsync();
        var done = await TypedAsync("pbs", given);
        var again = await TypedAsync("pbs", given);
        var command = $"docker compose run --rm api modules take-back pbs {given}";

        Assert.Multiple(() =>
        {
            Assert.That(unknown.Exit, Is.EqualTo(1));
            Assert.That(unknown.Said, Does.Contain(F(Messages.Module_Back_Unknown, "pbs nobody")).And.Contain(command));
            Assert.That(incomplete.Exit, Is.EqualTo(1));
            Assert.That(incomplete.Said, Does.Contain(Messages.Module_Back_Usage).And.Contain(command));
            Assert.That(done.Exit, Is.Zero, done.Said);
            Assert.That(again.Exit, Is.EqualTo(1));
            Assert.That(again.Said, Does.Contain(F(Messages.Module_Back_Here, "PBS Paris")));
        });
    }

    // --- Steps ---

    private async Task StartAsync()
    {
        _Wilco = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["ConnectionStrings:Wilco"] = _Connection, ["Encryption:MasterKey"] = _MasterKey, ["Wilco:DataDirectory"] = _Data, ["Wilco:SimulatedNodeShell"] = "true",
            ["Wilco:SimulatedDocker"] = "true", ["Wilco:HostPlace"] = "the-host", ["Wilco:DemoReverseProxy:ShellUrl"] = _ServicesUrl + "/haproxy",
            ["Wilco:ModulesOpen"] = "true"
        }) { FakeServices = () => _Services.GetTestServer(), DockerShell = inner => new KeyedShell(inner, this) };
        await _Wilco.InitializeFakePveAsync();
        _Client = _Wilco.CreateClient();
    }

    private async Task StopAsync()
    {
        if (_Wilco is null)
            return;
        _Client.Dispose();
        await _Wilco.DisposeAsync();
        _Wilco = null;
        // A wilco that has stopped keeps no connection; this process would.
        NpgsqlConnection.ClearAllPools();
    }

    /// <summary>A module of this product, with a place; it adds the servers of the forms, or keeps those that are given to it.</summary>
    private async Task LinkAsync(string product, bool adds) =>
        (_Module, _Far) = await ModuleServersIntegrationTests.LinkAsync(Links, "Our module", ModuleServersIntegrationTests.Declared(product), adds);

    /// <summary>What the command says. wilco runs again afterwards, armed, and the module opens its tunnel again.</summary>
    private async Task<string> TakenBackAsync(string kind, string record)
    {
        await StopAsync();
        var (exit, said) = await TypedAsync(kind, record);
        Assert.That(exit, Is.Zero, said);
        await StartAsync();
        var declared = (await Links.Hub.FindAsync(_Module, CancellationToken.None)).Module.Declared;
        _Far = new Far(Links.Hub);
        _Far.Session = await Links.Hub.OpenedAsync(_Module, declared, _Far, CancellationToken.None);
        await _Far.AskHealthAsync(CancellationToken.None);
        await _Client.ArmAsync(_Datacenter);
        return said;
    }

    private async Task PbsServesAsync(string id)
    {
        var overview = await SendAsync<PbsOverviewDto>(HttpMethod.Get, $"/api/pbs/{id}/overview?refresh=true");
        Assert.That(overview.Reachable, Is.True, overview.Error?.Message);
        var collected = await SendAsync<OperationResult>(HttpMethod.Post, $"/api/pbs/{id}/datastores/{overview.Datastores[0].Name}/gc");
        Assert.That(collected.Upid, Does.StartWith("UPID:"));
        Assert.That(_Far.Orders, Is.Empty);
    }

    /// <summary>The command, by the program of the image: what it answers, and its exit code.</summary>
    private async Task<(int Exit, string Said)> TypedAsync(params string[] server)
    {
        var folder = Path.GetDirectoryName(typeof(ModulePlaces).Assembly.Location)!;
        var start = new ProcessStartInfo("dotnet", [Path.Combine(folder, "Wilco.Api.dll"), "modules", "take-back", .. server])
        {
            WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment["ConnectionStrings__Wilco"] = _Connection;
        start.Environment["Encryption__MasterKey"] = _MasterKey;
        start.Environment["Authentication__LocalSigningKey"] = _MasterKey;
        start.Environment["Wilco__DataDirectory"] = _Data;
        start.Environment["Wilco__KeysDirectory"] = Path.Combine(_Data, "none");
        using var program = Process.Start(start)!;
        var (output, errors) = (program.StandardOutput.ReadToEndAsync(), program.StandardError.ReadToEndAsync());
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        try
        {
            await program.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            program.Kill(entireProcessTree: true);
            return (-1, $"still running: {await output}{await errors}");
        }

        return (program.ExitCode, await output + await errors);
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body, body.GetType(), options: ApiFactory.Json) };
        using var answer = await _Client.SendAsync(request);
        var text = await answer.Content.ReadAsStringAsync();
        var read = JsonSerializer.Deserialize<ApiResponse<T>>(text, ApiFactory.Json)!;
        Assert.That(read.Data, Is.Not.Null, $"{path}: {text}");
        return read.Data!;
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var command = new NpgsqlCommand(sql, _Server) { CommandTimeout = 300 };
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>The played Docker host, which refuses wilco as long as its key is not there.</summary>
    private sealed class KeyedShell(IDockerShell inner, ModuleWayBackIntegrationTests house) : IDockerShell
    {
        public Task<DockerShellResult> ExecuteAsync(DockerShellTarget target, DockerCommand command, string? input, Func<IReadOnlyList<string>, Task> onLines,
            CancellationToken ct) => house._IsKeyMissing
            ? throw new NodeShellUnreachableException("Permission denied (publickey).")
            : inner.ExecuteAsync(target, command, input, onLines, ct);

        public Task<IDockerTerminal> OpenTerminalAsync(DockerShellTarget target, DockerCommand command, int columns, int rows, CancellationToken ct) =>
            inner.OpenTerminalAsync(target, command, columns, rows, ct);
    }
}
