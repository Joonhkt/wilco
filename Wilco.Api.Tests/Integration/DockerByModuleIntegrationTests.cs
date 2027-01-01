using System.Buffers.Text;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wilco.Api.Auth;
using Wilco.Api.LinkedModules;
using Wilco.Api.Services;
using Wilco.Api.Tests.LinkedModules;
using Wilco.Contrats.Modules;
using Wilco.Demo;
using static Entities.Localization.Text;

namespace Wilco.Api.Tests.Integration;

/// <summary>A Docker host given to its module: the module answers, or nobody does. The played host of the VM only notes what reaches it directly.</summary>
[TestFixture]
public sealed partial class DockerByModuleIntegrationTests
{
    private const string _Place = "docker-web";

    private const string _Read = """
        {
          "containers": [{
            "id": "0123456789ab", "name": "web-app-1", "image": "web:1", "state": "running", "status": "Up 4 hours",
            "ports": [{ "container": 80, "host": null, "protocol": "tcp" }], "stack": "web", "service": "app",
            "cpuPercent": null, "memoryBytes": null, "createdAt": 1791789243, "imageCreatedAt": null
          }],
          "stacks": [{
            "name": "web", "directory": "/opt/stacks/web", "file": "compose.yaml", "files": ["/opt/stacks/web/compose.yaml"],
            "running": 1, "total": 1, "state": "running", "sha256": "b", "appliedSha256": "a"
          }]
        }
        """;

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private Direct _Direct = null!;
    private Far _Far = null!;
    private string _Host = null!;
    private string _Record = null!;
    private DockerHostRequest _Connection = null!;
    private string _Module = null!;

    private ModuleLinks Links => _Factory.Services.GetRequiredService<ModuleLinks>();
    private ModulePlaces Places => _Factory.Services.GetRequiredService<ModulePlaces>();

    [SetUp]
    public async Task SetUp()
    {
        _Warnings = new Warnings();
        _Factory = new ApiFactory("DevOps,Admin", new Dictionary<string, string>
        {
            ["Wilco:SimulatedNodeShell"] = "true", ["Wilco:SimulatedDocker"] = "true", ["Wilco:HostPlace"] = "the-host", ["Wilco:ModulesOpen"] = "true"
        }, services => services.AddSingleton<ILoggerProvider>(_Warnings)) { DockerShell = inner => _Direct = new Direct(inner) };
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        var datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        await _Client.PostAsync("/api/node-ssh/key", null);
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            await _Client.PostAsync($"/api/node-ssh/test/{datacenter.Id}/{node}", null);
        await _Factory.Services.GetRequiredService<INetworkService>().RefreshAllAsync(CancellationToken.None);
        await _Factory.Services.GetRequiredService<IGuestServicesService>().RefreshAllAsync(onlyNew: false, CancellationToken.None);
        var vm = (await DataAsync<DockerOverviewDto>(_Client.GetAsync("/api/docker"))).Candidates.First(c => SimulatedDockerShell.SeedsWebStacks(c.Address));
        _Host = $"/api/datacenters/{datacenter.Id}/guests/{vm.VmId}/docker";
        _Record = $"{datacenter.Id}/{vm.VmId}";
        _Connection = new DockerHostRequest { Address = vm.Address, User = "wilco", StacksDir = "/opt/stacks" };
        await DataAsync<DockerHostDto>(_Client.PutAsJsonAsync(_Host, _Connection));
        _Far = null!;
        await LinkAsync();
        _Direct.Scripts.Clear();
    }

    [TearDown]
    public async Task TearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Reads_WhenTheHostIsGivenToItsModule_ShouldAllComeFromIt()
    {
        await GiveAsync();
        _Far.Values["host.disk"] = """{"images":10,"containers":20,"volumes":30,"buildCache":40}""";
        _Far.Values["host.updates"] = """[{"image":"web:1","hasUpdate":true},{"image":"other:1","hasUpdate":null}]""";
        _Far.Values["host.rights"] = """{"user":"module","socket":"ok","compose":"ok","buildx":"no","dir":"rw","registry":"ok"}""";

        var read = await ReadAsync();
        var disk = await DataAsync<DockerDiskDto>(_Client.GetAsync($"{_Host}/disk"));
        var checkedOnes = await DataAsync<DockerHostReadDto>(_Client.GetAsync($"{_Host}/updates"));
        var rights = await DataAsync<HostRightsDto>(_Client.GetAsync($"/api/host-rights/docker/{_Record}"));
        var tested = await DataAsync<DockerHostDto>(_Client.PostAsync($"{_Host}/test", null));
        await _Factory.Services.GetRequiredService<IDockerService>().RefreshAllAsync(CancellationToken.None);

        var (container, stack) = (read.Containers.Single(), read.Stacks.Single());
        Assert.Multiple(() =>
        {
            Assert.That(read.Error, Is.Null);
            Assert.That((container.Name, container.IsRunning, container.Stack, container.Service, container.CreatedAt),
                Is.EqualTo(("web-app-1", true, "web", "app", DateTimeOffset.FromUnixTimeSeconds(1791789243))));
            Assert.That(container.Ports, Is.EqualTo(new[] { new DockerPortDto { ContainerPort = 80 } }));
            Assert.That((stack.Name, stack.State, stack.Running, stack.Editable, stack.ComposeChanged), Is.EqualTo(("web", DockerStackState.Running, 1, true, true)));
            Assert.That((disk.Images, disk.Containers, disk.Volumes, disk.BuildCache, disk.Error), Is.EqualTo((10L, 20L, 30L, 40L, (string?)null)));
            Assert.That(checkedOnes.UpdatableStacks, Is.EqualTo(new[] { "web" }));
            Assert.That(rights.Checks.Single(c => c.Function == HostRightFunction.DockerUpdates).Missing, Is.EqualTo(new[] { "docker buildx" }));
            Assert.That((tested.State, tested.Error), Is.EqualTo((DockerHostState.Connected, (string?)null)));
            Assert.That(_Far.Sent("host.updates").Single().Arguments["images"].GetString(), Is.EqualTo("web:1"));
            Assert.That(_Far.Sent("host.read").Select(o => o.Arguments["stats"].GetBoolean()), Is.All.True);
            Assert.That(_Far.Sent("host.read"), Has.Count.EqualTo(2), "asked, then in the background");
            Assert.That(_Far.Sent("host.read")[0].By.Name, Is.EqualTo("tester@example.com"));
            Assert.That(_Direct.Scripts, Is.Empty);
        });
    }

    [Test]
    public async Task Read_WhenTheModuleRefuses_ShouldSayWhatItMeansThenItsWords()
    {
        await GiveAsync();
        _Far.Failing["host.read"] = "no-docker";

        var read = await ReadAsync();

        Assert.That(read.Error, Is.EqualTo($"{ModuleReasons.Sentence("no-docker")} the product said no"));
        _Far.Failing.Clear();
        _Far.Values["host.read"] = "{}";
        Assert.That((await ReadAsync()).Error, Is.EqualTo(Messages.Error_Module_BadAnswer), "of another shape");
        Assert.That(_Direct.Scripts, Is.Empty);
    }

    // Going back to the direct client would go round the module.
    [TestCase(false)]
    [TestCase(true)]
    public async Task Host_WhenItsModuleIsOffOrRemoved_ShouldNeverBeReachedDirectly(bool removed)
    {
        await GiveAsync();
        if (removed)
            await Links.RemoveAsync(_Module);
        else
            await Links.Hub.ClosedAsync(_Far.Session, CancellationToken.None);

        Assert.That((await ReadAsync()).Error, Is.Not.Null);
        Assert.That((await DataAsync<DockerDiskDto>(_Client.GetAsync($"{_Host}/disk"))).Error, Is.Not.Null);
        Assert.That((await DataAsync<DockerHostReadDto>(_Client.GetAsync($"{_Host}/updates"))).Error, Is.Not.Null);
        Assert.That((await DataAsync<DockerHostDto>(_Client.PostAsync($"{_Host}/test", null))).State, Is.EqualTo(DockerHostState.Failed));
        await DataAsync<HostRightsDto>(_Client.GetAsync($"/api/host-rights/docker/{_Record}"));
        await RefusedAsync(_Client.GetAsync($"{_Host}/stacks/web/files"));
        await RefusedAsync(ActAsync(DockerAction.Update));
        await RefusedAsync(_Client.PostAsync($"{_Host}/clean", null));
        await RefusedAsync(OpenedAsync("web-app-1"));
        await RefusedAsync(RunAsync("web-app-1", "id"));
        Assert.That(_Direct.Scripts, Is.Empty);

        // Forgotten then connected again from a page: still that of its module; refused if it is no longer there.
        await DataAsync<DockerHostDto>(_Client.DeleteAsync(_Host));
        if (removed)
            Assert.That((await RefusedAsync(_Client.PutAsJsonAsync(_Host, _Connection))).Code, Is.EqualTo(ModuleErrorCodes.UnknownPlace));
        else
        {
            await DataAsync<DockerHostDto>(_Client.PutAsJsonAsync(_Host, _Connection));
            Assert.That((await ReadAsync()).Error, Is.Not.Null);
        }

        Assert.That(_Direct.Scripts, Is.Empty);

        await Places.TakeBackAsync("docker", _Record, CancellationToken.None);
        if (removed)
            await DataAsync<DockerHostDto>(_Client.PutAsJsonAsync(_Host, _Connection));
        Assert.That((await ReadAsync()).Error, Is.Null, "taken back: the client of the core again");
        Assert.That(_Direct.Scripts, Is.Not.Empty);
    }

    // The first command left before; what follows is for the module.
    [Test]
    public async Task Files_WhenTheHostIsGivenInTheMiddleOfTheRequest_ShouldComeFromItsModule()
    {
        _Direct.After = GiveAsync;
        _Far.Values["stack.edit"] = JsonSerializer.Serialize(new { compose = _Compose, env = _Env });

        var files = await DataAsync<DockerStackFilesDto>(_Client.GetAsync($"{_Host}/stacks/web/files"));

        Assert.That((files.Compose, files.Env), Is.EqualTo((_Compose, _Env)));
        Assert.That(_Direct.Scripts, Has.Count.EqualTo(1));
    }

    // The job was started for the client of the core: its next command would go round the module.
    [Test]
    public async Task Apply_WhenTheHostIsGivenInTheMiddleOfTheJob_ShouldRunNothingMore()
    {
        _Direct.AfterWhat = " pull";
        _Direct.After = GiveAsync;

        var job = await DoneAsync(_Client.PostAsJsonAsync($"{_Host}/stacks/web/apply", new DockerStackFilesRequest { Compose = _Compose }));

        Assert.That(job.Steps[0].State, Is.EqualTo(JobState.Ok));
        Assert.That(job.Steps[1].State, Is.EqualTo(JobState.Error));
        Assert.That(job.Steps[1].Message, Does.Contain(F(Messages.Docker_NotByModule, await NameAsync())));
        Assert.That(_Direct.Scripts.Last(), Does.Contain(" pull"));
        Assert.That(_Far.Changes, Is.Empty);
    }

    [Test]
    public async Task Terminal_WhenTheHostIsGivenAfterItsOpening_ShouldNotOpenDirectly()
    {
        var service = (DockerService)_Factory.Services.GetRequiredService<IDockerService>();
        var opened = await DataAsync<DockerSessionDto>(_Client.PostAsJsonAsync($"{_Host}/terminal", new DockerSessionRequest { Name = "web-nginx-1" }));
        var session = service.TakeSession(opened.SessionId, DevAuthenticationHandler.PrincipalId("tester@example.com"))!;
        await GiveAsync();
        _Direct.Scripts.Clear();

        var refused = await Assert.ThrowsAsync<Exceptions.ApiException>(() => service.OpenTerminalAsync(session, 80, 24, CancellationToken.None));

        Assert.That(refused!.Message, Is.EqualTo(F(Messages.Docker_NotByModule, session.VmName)));
        Assert.That(_Direct.Scripts, Is.Empty);
    }

    // The agent of the VM would put the key of the core on a host that its module keeps, saved here or not.
    [TestCase(false)]
    [TestCase(true)]
    public async Task InstallKeyByAgent_WhenTheHostIsGivenToItsModule_ShouldRunNothingInTheVm(bool forgotten)
    {
        var name = await NameAsync();
        Task<HttpResponseMessage> InstalledAsync() =>
            _Client.PostAsJsonAsync($"{_Host}/agent-key", new DockerAgentKeyRequest { User = "wilco", Step = DockerAccessStep.ReadWrite });
        async Task<int> CommandsAsync() => (await DataAsync<AuditPage>(_Client.GetAsync($"/api/audit?action={AuditActions.GuestCommand}"))).Items.Count;
        Assert.That((await DataAsync<DockerTryDto>(InstalledAsync())).Error, Is.Null);
        Assert.That((await DataAsync<DockerAgentProbeDto>(_Client.GetAsync($"{_Host}/agent"))).Ready, Is.True);
        var before = await CommandsAsync();
        await GiveAsync();
        if (forgotten)
            await DataAsync<DockerHostDto>(_Client.DeleteAsync(_Host));

        Assert.That((await RefusedAsync(InstalledAsync())).Message, Is.EqualTo(F(Messages.Docker_NotByModule, name)));
        var probe = await DataAsync<DockerAgentProbeDto>(_Client.GetAsync($"{_Host}/agent"));

        Assert.That((probe.Ready, probe.Reason), Is.EqualTo((false, F(Messages.Docker_NotByModule, name))));
        Assert.That(before, Is.Positive);
        Assert.That(await CommandsAsync(), Is.EqualTo(before));
    }

    // --- Logs ---

    [Test]
    public async Task Logs_WhenTheHostIsGivenToItsModule_ShouldComeFromItAndBeAudited()
    {
        await GiveAsync();
        _Far.Values["container.logs"] = "one\ntwo\n";

        Task<HttpResponseMessage> AskedAsync() => _Client.PostAsJsonAsync($"{_Host}-command/logs", new DockerLogsRequest { Container = "web-app-1", Lines = 20 });

        Assert.That(await DataAsync<string>(AskedAsync()), Is.EqualTo("one\ntwo\n"));
        var order = _Far.Sent("container.logs").Single();
        Assert.That((order.Arguments["container"].GetString(), order.Arguments["lines"].GetInt32(), order.Arguments.ContainsKey("since")), Is.EqualTo(("web-app-1", 20, false)));

        _Far.Failing["container.logs"] = "no-docker";
        Assert.That((await RefusedAsync(AskedAsync())).Message, Does.EndWith("the product said no"));
        var audit = await DataAsync<AuditPage>(_Client.GetAsync($"/api/audit?action={AuditActions.DockerTerminal}"));
        Assert.That(audit.Items.Select(e => e.Success), Is.EqualTo(new[] { false, true }));
        Assert.That(_Direct.Scripts, Is.Empty);
    }

    [TestCase(DockerTargetKind.Container, "web-app-1", "container.follow")]
    [TestCase(DockerTargetKind.Stack, "web", "stack.follow")]
    public async Task LiveLogs_WhenTheHostIsGivenToItsModule_ShouldComeFromItUntilItEndsThem(DockerTargetKind kind, string name, string function)
    {
        await GiveAsync();
        _Far.Values[function] = "one\r\ntwo\nthree";

        Assert.That(await FollowedAsync(kind, name), Is.EqualTo(("one\r\ntwo\r\nthree\r\n", "")));
        Assert.That(_Far.Sent(function).Single().Arguments["lines"].GetInt32(), Is.GreaterThan(0));

        _Far.Failing[function] = "no-docker";
        Assert.That((await FollowedAsync(kind, name)).Reason, Does.EndWith("the product said no"));
        Assert.That(_Direct.Scripts, Is.Empty);
    }

    [Test]
    public async Task LiveLogs_WhenTheHostIsGivenAfterTheirOpening_ShouldNotBeReadDirectly()
    {
        var opened = await SessionAsync(DockerTargetKind.Container, "web-nginx-1");
        await GiveAsync();
        _Direct.Scripts.Clear();

        Assert.That((await FollowedAsync(opened)).Reason, Does.StartWith((await NameAsync())[..5]));
        Assert.That((_Direct.Scripts.Count, _Far.Sent("container.follow").Count), Is.EqualTo((0, 0)));
    }

    [Test]
    public void WholeLines_WhenALineComesInPieces_ShouldWaitForItsEnd()
    {
        List<byte> waiting = [.. "one\ntw"u8];
        Assert.That(DockerModules.WholeLines(waiting), Is.EqualTo(new[] { "one" }));
        waiting.AddRange("o\n\nthree"u8);
        Assert.That(DockerModules.WholeLines(waiting), Is.EqualTo(new[] { "two", "" }));
        Assert.That(DockerModules.WholeLines(waiting), Is.Empty);
        Assert.That(waiting, Is.EqualTo("three"u8.ToArray()));
        waiting.AddRange(new byte[DockerModules.LongestLine]);
        Assert.That(DockerModules.WholeLines(waiting), Has.Count.EqualTo(1), "never kept without an end");
        Assert.That(waiting, Is.Empty);
    }

    // --- Steps ---

    private async Task<string> SessionAsync(DockerTargetKind kind, string name) =>
        (await DataAsync<DockerSessionDto>(_Client.PostAsJsonAsync($"{_Host}/logs", new DockerSessionRequest { Kind = kind, Name = name }))).SessionId;

    private async Task<(string Text, string? Reason)> FollowedAsync(DockerTargetKind kind, string name) => await FollowedAsync(await SessionAsync(kind, name));

    /// <summary>All that the browser receives, and why it was closed; it sends <paramref name="typed" /> first.</summary>
    private async Task<(string Text, string? Reason)> FollowedAsync(string session, params string[] typed)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var socket = await _Factory.Server.CreateWebSocketClient().ConnectAsync(new Uri(_Factory.Server.BaseAddress, $"api/docker/ws/{session}"), limit.Token);
        foreach (var message in typed)
            await socket.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, true, limit.Token);
        var text = new StringBuilder();
        var buffer = new byte[16 * 1024];
        while (await socket.ReceiveAsync(buffer, limit.Token) is { MessageType: not WebSocketMessageType.Close } part)
            text.Append(Encoding.UTF8.GetString(buffer, 0, part.Count));
        return (text.ToString(), socket.CloseStatusDescription);
    }

    private Task GiveAsync() => Places.GiveAsync("docker", _Record, _Place, CancellationToken.None);

    private Task<DockerHostReadDto> ReadAsync() => DataAsync<DockerHostReadDto>(_Client.GetAsync($"{_Host}/read?refresh=true"));

    private async Task<string> NameAsync() => (await DataAsync<DockerHostDto>(_Client.GetAsync(_Host))).VmName;

    private Task<HttpResponseMessage> ActAsync(DockerAction action, DockerTargetKind kind = DockerTargetKind.Stack, string name = "web") =>
        _Client.PostAsJsonAsync($"{_Host}/{(action is DockerAction.Update or DockerAction.Remove ? "change" : "power")}",
            new DockerActionRequest { Kind = kind, Name = name, Action = action, Confirm = name });

    /// <summary>A module that declares the functions of a Docker host, linked and accepted in place of the one before.</summary>
    private async Task LinkAsync(Protection protection = Protection.Test, ProofBy proof = ProofBy.Core)
    {
        if (_Far is not null)
            await Links.RemoveAsync(_Module);
        static Function Of(string name, Shape result, params Parameter[] parameters) => new(name, 1, Kind.Read, 60, parameters, result);
        static Function Changes(string name, Shape result, params Parameter[] parameters) => Of(name, result, parameters) with { Kind = Kind.Change };
        static Function Root(string name, Shape result, params Parameter[] parameters) => Changes(name, result, parameters) with { Root = true };
        static Function Danger(string name, Shape result, params Parameter[] parameters) => Of(name, result, parameters) with { Kind = Kind.Danger };
        static Parameter File(string name, bool optional = false) => new(name, new Accepts.Text(64 * 1024), optional);
        var (stack, container) = (new Parameter("stack", new Accepts.Text(63)), new Parameter("container", new Accepts.Text(128)));
        var lines = new Parameter("lines", new Accepts.Number(1, 5000), true);
        var declared = new Declaration("docker", "wilco", "1.0.0", [new Place(_Place, "web", protection)],
        [
            Of("host.check", Shape.Values), Of("host.rights", Shape.Values), Of("host.disk", Shape.Values),
            Of("host.read", Shape.Values, new Parameter("stats", new Accepts.YesNo(), true)),
            Of("host.updates", Shape.Table, new Parameter("images", new Accepts.Text(4096)), new Parameter("seconds", new Accepts.Number(1, 60), true)),
            Of("stack.images", Shape.Table, stack), Of("stack.follow", Shape.Log, stack, lines), Of("container.follow", Shape.Log, container, lines),
            Of("container.logs", Shape.Log, container, lines, new Parameter("since", new Accepts.Number(1, 604_800), true)),
            Of("task.state", Shape.Values, new Parameter("task", new Accepts.Text(64))), Of("stack.files", Shape.Values, stack),
            Changes("stack.update", Shape.Values, stack), Changes("stack.pull", Shape.Values, stack), Changes("stack.stop", Shape.Log, stack),
            Danger("stack.remove", Shape.Log, stack), Danger("stack.erase", Shape.Log, stack), Danger("host.clean", Shape.Values),
            Changes("container.restart", Shape.Log, container), Changes("container.stop", Shape.Log, container), Changes("container.kill", Shape.Log, container),
            Changes("host.write-file", Shape.Log, new Parameter("path", new Accepts.Text(200)), File("content")),
            Root("stack.edit", Shape.Values, stack), Root("stack.save", Shape.Log, stack, File("compose", true), File("env", true)),
            Root("stack.revert", Shape.Values, stack, File("images")),
            Root("container.terminal", Shape.Terminal, container),
            Root("container.exec", Shape.Values, container, File("command"), new Parameter("seconds", new Accepts.Number(1, 600), true)),
            Root("stack.create", Shape.Values, stack, File("compose"), File("env", true), new Parameter("start", new Accepts.YesNo(), true))
        ]);
        var (enrolment, token) = await Links.InviteAsync("Docker", new Origin(null, "", null), null, "admin", CancellationToken.None);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=module", key, HashAlgorithmName.SHA256).CreateSigningRequestPem();
        await Links.RequestAsync(token, request, Base64Url.EncodeToString(ModuleJson.Write(declared)), CancellationToken.None);
        var invited = (await Links.Hub.FindAsync(enrolment.Id, CancellationToken.None)).Module;
        _Module = await Links.LinkAsync(enrolment.Id, Links.Enrolments.Trouver(enrolment.Id)!.Code!, ModuleHouse.AllOf(declared, invited.Invitation!.Request), "admin",
            CancellationToken.None);
        _Far = new Far(Links.Hub) { Values = { ["host.check"] = """{"version":"26.1.5"}""", ["host.read"] = _Read } };
        _Far.Session = await Links.Hub.OpenedAsync(_Module, declared, _Far, CancellationToken.None);
        Links.Hub.ToldHealth(_Far.Session, new AllHealth(new Dictionary<string, Health>(), proof));
    }

    private static async Task<T> DataAsync<T>(Task<HttpResponseMessage> sent)
    {
        using var answer = await sent;
        var body = await answer.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        return body!.Data!;
    }

    private static async Task<ErrorDetail> RefusedAsync(Task<HttpResponseMessage> sent)
    {
        using var answer = await sent;
        var body = await answer.Content.ReadFromJsonAsync<ApiResponse<JsonElement?>>(ApiFactory.Json);
        Assert.That(body?.Error, Is.Not.Null, answer.StatusCode.ToString());
        return body!.Error!;
    }

    /// <summary>Far end of the tunnel: it answers at once with these values.</summary>
    private sealed class Far(ModuleHub hub) : IModuleTunnel
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<Order> _Orders = new();

        public ModuleSession Session { get; set; } = null!;
        public Dictionary<string, string> Values { get; } = [];

        /// <summary>Code of the functions that fail.</summary>
        public Dictionary<string, string> Failing { get; } = [];

        /// <summary>Their value from the second answer on.</summary>
        public Dictionary<string, string> Then { get; } = [];

        /// <summary>Functions that start a work.</summary>
        public HashSet<string> Starting { get; } = [];

        /// <summary>Done once an order of this function left.</summary>
        public Dictionary<string, Action> After { get; } = [];

        /// <summary>All that came, reads included.</summary>
        public IReadOnlyList<Order> All => [.. _Orders];

        /// <summary>The orders of this function, without the rehearsals.</summary>
        public IReadOnlyList<Order> Sent(string function) => [.. _Orders.Where(o => o.Function == function && !o.DryRun)];

        /// <summary>The functions that changed something, in the order in which they came.</summary>
        public IReadOnlyList<string> Changes => [.. _Orders.Where(o => !o.DryRun && _Reads.All(r => r != o.Function)).Select(o => o.Function)];

        private static readonly string[] _Reads = ["host.check", "host.rights", "host.disk", "host.read", "host.updates", "stack.images", "stack.files", "task.state"];

        public Task<bool> SendAsync(Order order, CancellationToken ct)
        {
            Answer(order, Values.GetValueOrDefault(order.Function, "{}"));
            return Task.FromResult(true);
        }

        /// <summary>The terminals opened: each one ends once something was typed in it.</summary>
        public List<ModuleHouse.FarStream> Terminals { get; } = [];

        /// <summary>Its value, then its end.</summary>
        public Task<IModuleStream?> OpenAsync(Order order, CancellationToken ct)
        {
            Answer(order, "null");
            var stream = new ModuleHouse.FarStream();
            if (order.Function == "container.terminal" && !Failing.ContainsKey(order.Function))
            {
                stream.Write("$ ").OnTyped = text => stream.Write($"typed {text}").End();
                Terminals.Add(stream);
                return Task.FromResult<IModuleStream?>(stream);
            }

            if (!Failing.ContainsKey(order.Function))
                stream.Write(Values[order.Function]);
            stream.End();
            return Task.FromResult<IModuleStream?>(stream);
        }

        private void Answer(Order order, string data)
        {
            _Orders.Enqueue(order);
            hub.Answered(Session, order.Number, order.DryRun ? ModuleHouse.Done($"[\"{order.Function}\"]")
                : Failing.TryGetValue(order.Function, out var code) ? new Answer.Failed(code, "the product said no")
                : Starting.Contains(order.Function) ? new Answer.Started(_Task)
                : ModuleHouse.Done(data));
            if (order.DryRun)
                return;
            if (Then.Remove(order.Function, out var then))
                Values[order.Function] = then;
            if (After.Remove(order.Function, out var after))
                after();
        }

        public Task<bool> AskOutcomeAsync(string number, CancellationToken ct) => Task.FromResult(true);

        public Task<bool> AskHealthAsync(CancellationToken ct) => Task.FromResult(true);

        public void Close(string why)
        {
        }
    }

    /// <summary>The played host, reached without the module.</summary>
    private sealed class Direct(IDockerShell inner) : IDockerShell
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Scripts { get; } = new();

        /// <summary>Done once, after the first command that holds <see cref="AfterWhat" />.</summary>
        public Func<Task>? After { get; set; }

        public string AfterWhat { get; set; } = "";

        public async Task<DockerShellResult> ExecuteAsync(DockerShellTarget target, DockerCommand command, string? input, Func<IReadOnlyList<string>, Task> onLines,
            CancellationToken ct)
        {
            Scripts.Enqueue(command.Script);
            var result = await inner.ExecuteAsync(target, command, input, onLines, ct);
            if (After is { } after && command.Script.Contains(AfterWhat, StringComparison.Ordinal))
            {
                After = null;
                await after();
            }

            return result;
        }

        public Task<IDockerTerminal> OpenTerminalAsync(DockerShellTarget target, DockerCommand command, int columns, int rows, CancellationToken ct)
        {
            Scripts.Enqueue(command.Script);
            return inner.OpenTerminalAsync(target, command, columns, rows, ct);
        }
    }
}
