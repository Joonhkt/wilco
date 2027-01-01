using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.LinkedModules;
using Wilco.Api.Services;
using Wilco.Api.Services.PublicAddress;
using Wilco.Api.Tests.LinkedModules;
using Wilco.Connecteur.Ssh;
using Wilco.Contrats.Modules;
using static Entities.Localization.Text;

namespace Wilco.Api.Tests.Integration;

/// <summary>A reverse proxy given to its module: read by it, and never reached by the client of the core for a person.</summary>
public sealed partial class LinkedModulesIntegrationTests
{
    private const string _ReadState = """{"state":"read","writable":true,"letsEncrypt":true,"apiOpen":true}""";

    private const string _Sites = """
        [{"name":"wilco_site_shop","addresses":[{"host":"shop.example.com","tls":true},{"host":"old.example.com","tls":false}],"targets":["192.0.2.20:8080"],"target":"192.0.2.20:8080"},
         {"name":"docs","addresses":[{"host":"docs.example.com","tls":true}]}]
        """;

    [TestCase(ReverseProxyKind.HaProxy)]
    [TestCase(ReverseProxyKind.Traefik)]
    public async Task ReadProxy_WhenAModuleServesIt_ShouldShowWhatTheModuleReads(ReverseProxyKind kind)
    {
        var bench = await ProxyAsync(kind);

        var read = await bench.ReadAsync(_ReadState, _Sites);

        Assert.That((read.State, read.Error, read.LetsEncrypt, read.ApiOpen), Is.EqualTo((ReverseProxyReadState.Read, (string?)null, true, true)));
        Assert.That(ReverseProxyView.Rows(read).Select(r => r.Host), Is.EquivalentTo(new[] { "docs.example.com", "old.example.com", "shop.example.com" }));
        Assert.That(read.Sites.Single(s => s.Host == "old.example.com").Targets, Is.EqualTo(new[] { "192.0.2.20:8080" }));
        Assert.That(read.Domains, Is.EqualTo(new[] { "*.example.com" }));
        Assert.That((await bench.Far.OrderAsync(1)).Function, Is.EqualTo("proxy.state"));
        Assert.That((await bench.Far.OrderAsync(2)).Function, Is.EqualTo("site.list"));

        // A change that nobody confirmed: on its way back, then not put back.
        Assert.That((await bench.ReadAsync("""{"state":"read","restore":"waiting"}""", _Sites)).Error, Is.Null);
        var failed = await bench.ReadAsync("""{"state":"read","restore":"failed"}""", _Sites);
        Assert.That((failed.State, failed.Error, failed.Sites.Count), Is.EqualTo((ReverseProxyReadState.Read, F(Messages.ProxySite_RestoreFailed, "Front"), read.Sites.Count)));
        Assert.That(bench.Shell.Calls, Is.Zero);
    }

    [TestCase("no-access", ReverseProxyReadState.NoAccess)]
    [TestCase("failed", ReverseProxyReadState.Failed)]
    public async Task ReadProxy_WhenItsModuleCannotReadIt_ShouldSayWhyWithTheOpenPorts(string state, ReverseProxyReadState expected)
    {
        var bench = await ProxyAsync(ReverseProxyKind.HaProxy);

        var read = await bench.ReadAsync($$"""{"state":"{{state}}","error":"sshd 255","openPorts":[80,443]}""");

        Assert.That((read.State, read.Error, read.Sites.Count), Is.EqualTo((expected, "sshd 255", 0)));
        Assert.That(read.OpenPorts, Is.EqualTo(new[] { 80, 443 }));
        Assert.That((bench.Far.Received, bench.Shell.Calls), Is.EqualTo((1, 0)));
    }

    [Test]
    public async Task ReadProxy_WhenItsModuleRefuses_ShouldSayItInItsWords()
    {
        var bench = await ProxyAsync(ReverseProxyKind.HaProxy);
        var asked = bench.Proxies.ReadNowAsync(bench.Id, CancellationToken.None);
        Links.Hub.Answered(bench.Session, (await bench.Far.OrderAsync()).Number, new Answer.Failed("internal", "text of the module"));

        var read = await asked;

        Assert.That((read.State, bench.Shell.Calls), Is.EqualTo((ReverseProxyReadState.Failed, 0)));
        Assert.That(read.Error, Does.EndWith(" text of the module"));
    }

    // Going back to the client of the core would go round the module.
    [TestCase(ReverseProxyKind.HaProxy)]
    [TestCase(ReverseProxyKind.Traefik)]
    public async Task ReadProxy_WhenItsModuleIsSilentOrGone_ShouldSayItAndNeverReachTheProxyDirectly(ReverseProxyKind kind)
    {
        var bench = await ProxyAsync(kind);
        await Links.Hub.ClosedAsync(bench.Session, CancellationToken.None);

        var silent = await bench.Proxies.ReadNowAsync(bench.Id, CancellationToken.None);
        await Links.RemoveAsync(bench.Module);
        var gone = await bench.Proxies.ReadNowAsync(bench.Id, CancellationToken.None);

        Assert.That((silent.State, silent.Error), Is.EqualTo((ReverseProxyReadState.Failed, Messages.Error_Module_Unreachable)));
        Assert.That(gone.State, Is.EqualTo(ReverseProxyReadState.Failed));
        Assert.That(gone.Error, Does.EndWith($"modules take-back {ProxyModules.ProductOf(kind)} {bench.Id}"));
        Assert.That((bench.Far.Received, bench.Shell.Calls), Is.EqualTo((0, 0)));
    }

    [Test]
    public async Task ReadProxy_WhenItWasTakenBack_ShouldBeReadByTheClientOfTheCoreAgain()
    {
        var bench = await ProxyAsync(ReverseProxyKind.HaProxy);
        await Places.TakeBackAsync("haproxy", bench.Id, CancellationToken.None);

        var read = await bench.Proxies.ReadNowAsync(bench.Id, CancellationToken.None);

        Assert.That((read.State, bench.Far.Received, bench.Shell.Calls), Is.EqualTo((ReverseProxyReadState.Read, 0, 1)));
    }

    // The declared proxy "Front", given to a module that reads it; its shell only counts what reaches the proxy directly.
    private async Task<ProxyBench> ProxyAsync(ReverseProxyKind kind, ProofBy proof = ProofBy.Core, Protection protection = Protection.Test)
    {
        var product = ProxyModules.ProductOf(kind);
        var (module, _, _) = await LinkedAsync(protection, product: product);
        var declared = DeclarationOf(protection, false, product) with { Functions = ProxyFunctions(kind) };
        var far = new ModuleHouse.Far();
        var session = await Links.Hub.OpenedAsync(module, declared, far, CancellationToken.None);
        Links.Hub.ToldHealth(session, new AllHealth(new Dictionary<string, Health>(), proof));
        await Links.Hub.ChangeAsync(registry => registry.Accept(module, ModuleHouse.AllOf(declared)), CancellationToken.None);

        using var key = await _Client.PostAsync("/api/node-ssh/key", null);
        var proxy = await SendAsync<ReverseProxyDto>(HttpMethod.Post, "/api/reverse-proxies", new ReverseProxyRequest
        {
            Name = "Front", Kind = kind, Address = kind == ReverseProxyKind.HaProxy ? "192.0.2.10" : "http://192.0.2.10:8080", Username = "wilco-ro",
            Secret = kind == ReverseProxyKind.Traefik ? "secret" : null, ConfigPath = kind == ReverseProxyKind.HaProxy ? "/etc/haproxy/haproxy.cfg" : null
        });
        Assert.That(proxy.Data, Is.Not.Null, proxy.Error?.Message);
        await GiveAsync(product, proxy.Data!.Id);

        var shell = new DirectShell();
        var proxies = ActivatorUtilities.CreateInstance<ReverseProxyService>(_Api.Services, shell);
        var address = Substitute.For<IPublicAddressService>();
        address.GetAsync(Arg.Any<CancellationToken>()).Returns(new PublicAddressDto());
        address.TestAsync(null, Arg.Any<CancellationToken>()).Returns(new PublicAddressTestDto { SameInstance = true, Message = "" });
        return new ProxyBench(this, module, proxy.Data.Id, far, session, shell, address, proxies,
            ActivatorUtilities.CreateInstance<ReverseProxyWriteService>(_Api.Services, shell, address, proxies));
    }

    // What the modules of HAProxy and Traefik declare: an argument that is not there is refused before it leaves.
    private static Function[] ProxyFunctions(ReverseProxyKind kind)
    {
        Parameter site = Text("site", 11000), change = Text("change", 32);
        Parameter[] own = kind == ReverseProxyKind.HaProxy ? []
            : [new Parameter("tls-mode", new Accepts.Choice(["none", "resolver", "proxy"]), true), Text("cert-resolver", 64, true), Text("middlewares", 700, true)];
        Parameter[] sent = [Text("version", 64, true), new Parameter("confirm-seconds", new Accepts.Number(0, 600))];

        return
        [
            Of("proxy.state", Kind.Read, []), Of("site.list", Kind.Read, [], Shape.Table), Of("site.read", Kind.Read, [site]), Of("site.confirm", Kind.Read, [change]),
            Of("site.create", Kind.Change, [.. Values(false), .. sent]), Of("site.change", Kind.Change, [site, .. Values(true), .. sent]), Of("site.remove", Kind.Danger, [site, .. sent])
        ];

        static Parameter Text(string name, int max, bool optional = false) => new(name, new Accepts.Text(max), optional);

        static Function Of(string name, Kind kind, Parameter[] parameters, Shape shape = Shape.Values) => new(name, 1, kind, 5, parameters, shape);

        Parameter[] Values(bool optional) =>
            [Text("hosts", 2600, optional), Text("target", 21, optional), Text("entry-point", 93, optional), new Parameter("target-https", new Accepts.YesNo(), true), .. own];
    }

    /// <summary>An empty file, and no write.</summary>
    private sealed class DirectShell : IReverseProxyShell
    {
        public int Calls { get; private set; }
        public int Writes { get; private set; }

        public Task<(int Exit, string Output, string HostKey)> ReadFileAsync(ReverseProxyShellTarget target, string path, TimeSpan timeout, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult((0, "", ""));
        }

        public Task<IReadOnlyList<int>> OpenPortsAsync(string host, IReadOnlyList<int> ports, TimeSpan timeout, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult<IReadOnlyList<int>>([]);
        }

        public Task<ReverseProxyRun> RunAsync(ReverseProxyShellTarget target, ReverseProxyCommand command, TimeSpan timeout, CancellationToken ct)
        {
            Calls++;
            Writes++;
            throw new NodeShellUnreachableException("direct");
        }
    }

    private sealed record ProxyBench(LinkedModulesIntegrationTests Tests, string Module, string Id, ModuleHouse.Far Far, ModuleSession Session, DirectShell Shell,
        IPublicAddressService Address, ReverseProxyService Proxies, ReverseProxyWriteService Sites)
    {
        private int _Answered;

        /// <summary>What the module gives for each function, "?" after the name of one that it rehearses; an <see cref="Answer" />, or its data.</summary>
        public Dictionary<string, object> Tells { get; } = new() { ["proxy.state"] = _ReadState, ["site.list"] = _Sites };

        /// <summary>The changes that left for good.</summary>
        public List<Order> Written { get; } = [];

        /// <summary>Answers as the module does, until this is done.</summary>
        public async Task<T> DoneAsync<T>(Task<T> asked)
        {
            while (!asked.IsCompleted)
            {
                if (Far.Received <= _Answered)
                {
                    await Task.WhenAny(asked, Task.Delay(5));
                    continue;
                }

                var order = await Far.OrderAsync(++_Answered);
                if (!order.DryRun && order.Function is "site.create" or "site.change" or "site.remove")
                    Written.Add(order);
                var told = Tells[order.Function + (order.DryRun ? "?" : "")];
                if (told is Func<Order, object> chosen)
                    told = chosen(order);
                Tests.Links.Hub.Answered(Session, order.Number, told as Answer ?? ModuleHouse.Done((string)told));
            }

            return await asked;
        }

        public Task<ReverseProxySitePreviewDto> PreviewAsync(ReverseProxySiteRequest request, AppUser? user = null) =>
            DoneAsync(Sites.PreviewAsync(Id, request, null, user ?? _Person, CancellationToken.None));

        public Task<ReverseProxySiteResultDto> ApplyAsync(ReverseProxySitePreviewDto shown, AppUser? user = null) =>
            DoneAsync(Sites.ApplyAsync(Id, new ReverseProxySiteApplyRequest { PreviewId = shown.PreviewId, ConfirmName = shown.ConfirmName }, user ?? _Person, CancellationToken.None));

        public async Task AnswerAsync(params string[] answers)
        {
            foreach (var answer in answers)
                Tests.Answer(Session, await Far.OrderAsync(++_Answered), answer);
        }

        public async Task<ReverseProxyReadingDto> ReadAsync(params string[] answers)
        {
            var read = Proxies.ReadNowAsync(Id, CancellationToken.None);
            await AnswerAsync(answers);
            return await read;
        }
    }
}
