using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.LinkedModules;
using Wilco.Contrats.Modules;
using static Entities.Localization.Text;

namespace Wilco.Api.Tests.Integration;

/// <summary>The sites of a reverse proxy given to its module: shown, signed, then written by it, never by the client of the core.</summary>
public sealed partial class LinkedModulesIntegrationTests
{
    private const string _Version = "0f3c";

    private static readonly ReverseProxySiteRequest _NewShop = new()
    {
        Hosts = ["new.example.com"], Target = "192.0.2.61:80", EntryPoint = "https_in", Tls = ReverseProxySiteTls.ProxyCertificate
    };

    // The version of the files makes the module refuse once they have moved: what is written is what was shown.
    [Test]
    public async Task ApplySite_WhenAPasskeyIsAsked_ShouldWriteOnceTheVeryOrderThatWasShownAndSigned()
    {
        var bench = await ProxyAsync(ReverseProxyKind.HaProxy, ProofBy.Passkey, Protection.Production);
        bench.Tells["site.create?"] = """["create wilco_site_new_example_com in the configuration of the proxy","+ use_backend new","  same","version: 0f3c"]""";
        bench.Tells["site.create"] = """{"sites":["wilco_site_new_example_com"],"version":"1a2b"}""";

        var shown = await bench.PreviewAsync(_NewShop);
        Assert.That(shown.Files.Single().File, Is.EqualTo("/etc/haproxy/haproxy.cfg"));
        Assert.That(shown.Files[0].Lines.Select(l => (l.Kind, l.Text)), Is.EqualTo(new[] { (DiffKind.Added, "use_backend new"), (DiffKind.Same, "same") }));
        Assert.That(shown.Sites, Is.EqualTo(new[] { "new.example.com" }));

        var refused = await Assert.ThrowsAsync<ApiException>(() => bench.ApplyAsync(shown));
        Assert.That((ModuleOrders.IsToSign(refused!), bench.Written.Count), Is.EqualTo((true, 0)));

        Proven(JsonSerializer.Deserialize<ModuleToSignDto>(refused!.Context!)!);
        var done = await bench.ApplyAsync(shown);
        Assert.That((done.Applied, done.Message), Is.EqualTo((true, F(Messages.ProxySite_Applied, "Front", "new.example.com"))));
        var order = bench.Written.Single();
        Assert.That(JsonSerializer.Serialize(order.Arguments.OrderBy(a => a.Key, StringComparer.Ordinal).ToDictionary(a => a.Key, a => a.Value)), Is.EqualTo(
            """{"confirm-seconds":0,"entry-point":"https_in","hosts":"new.example.com","target":"192.0.2.61:80","target-https":false,"version":"0f3c"}"""));
        Assert.That(order.Proof, Is.TypeOf<Proof.Signed>());

        Assert.That(await CodeOfAsync(bench.ApplyAsync(shown)), Is.EqualTo(ApiErrorCodes.InvalidState), "one preview, one write");
        Assert.That((bench.Written.Count, bench.Shell.Calls), Is.EqualTo((1, 0)));
        Assert.That(await AuditAsync(), Does.Contain($"proxy/{bench.Id}/new_example_com"));
    }

    // Armed on production, as without a module: a yes to a test place says nothing of them.
    [TestCase(Protection.Production)]
    [TestCase(Protection.Test)]
    public async Task ApplySite_WhenAKeyOrAScheduleAsks_ShouldWriteOnlyUnderItsArming(Protection protection)
    {
        var bench = await ProxyAsync(ReverseProxyKind.HaProxy, protection: protection);
        var servers = await ServersAsync("production");
        TellsOneWrite(bench, "site.create");

        async Task RefusedAsync(AppUser user) =>
            Assert.That(await CodeOfAsync(bench.ApplyAsync(await bench.PreviewAsync(_NewShop, user), user)), Is.EqualTo(ApiErrorCodes.DatacenterLocked));

        await RefusedAsync(_Person);
        await RefusedAsync(_Key);
        await RefusedAsync(_Scheduled);
        Assert.That(bench.Written, Is.Empty);

        // Refused for its arming only, the preview is still there.
        var kept = await bench.PreviewAsync(_NewShop, _Key);
        Assert.That(await CodeOfAsync(bench.ApplyAsync(kept, _Key)), Is.EqualTo(ApiErrorCodes.DatacenterLocked));
        using (Arming.EnterToolGrant(_Key.ArmingId, servers["production"], DateTimeOffset.UtcNow.AddMinutes(10)))
            Assert.That((await bench.ApplyAsync(kept, _Key)).Applied, Is.True);
        Arming.Arm(_Tester, servers["production"]);
        Assert.That((await bench.ApplyAsync(await bench.PreviewAsync(_NewShop, _Scheduled), _Scheduled)).Applied, Is.True);
        Assert.That((bench.Written.Count, bench.Shell.Calls), Is.EqualTo((2, 0)));
    }

    [Test]
    public async Task PreviewSite_WhenAPasskeyIsAsked_ShouldLeaveByTheClientOfTheCoreForAKeyOnly()
    {
        var bench = await ProxyAsync(ReverseProxyKind.HaProxy, ProofBy.Passkey, Protection.Production);

        // It cannot sign: the client of the core, as for each product.
        foreach (var nobody in new[] { _Key, _Scheduled })
        {
            var before = bench.Shell.Calls;
            Assert.That(await CodeOfAsync(bench.PreviewAsync(_NewShop, nobody)), Is.EqualTo(ApiErrorCodes.InvalidState), "the shell of this test writes nothing");
            Assert.That(bench.Shell.Calls, Is.GreaterThan(before));
        }

        var direct = bench.Shell.Calls;
        Assert.That(await CodeOfAsync(bench.DoneAsync(bench.Sites.CheckKeyAsync(bench.Id, true, _Person, CancellationToken.None))), Is.EqualTo(ApiErrorCodes.InvalidState), "whoever forgot to ask");
        Assert.That((bench.Shell.Calls, bench.Written.Count), Is.EqualTo((direct, 0)));
    }

    [TestCase("""{"state":"read","writable":true,"entryPoints":["https_in"],"certResolvers":["le"],"middlewares":["secure@file"]}""", true)]
    [TestCase("""{"state":"read"}""", false)]
    public async Task Options_WhenAModuleServesTheProxy_ShouldOfferWhatItGives(string state, bool isWritable)
    {
        var bench = await ProxyAsync(ReverseProxyKind.Traefik);
        bench.Tells["proxy.state"] = state;
        bench.Tells["site.read"] = """
            {"name":"wilco-site-shop@file","addresses":[{"host":"shop.example.com","tls":true}],"target":"192.0.2.20:8080","targetHttps":true,"entryPoint":"https_in","tlsMode":"resolver","certResolver":"le","middlewares":["secure@file"]}
            """;

        var options = await bench.DoneAsync(bench.Sites.OptionsAsync(bench.Id, "shop", _Person, CancellationToken.None));

        Assert.That((options.Writable, options.WhyNot), Is.EqualTo((isWritable, isWritable ? null : Messages.Error_ProxySite_ModuleReadsOnly)));
        Assert.That(bench.Shell.Calls, Is.Zero);
        if (!isWritable)
            return;
        Assert.That((options.EntryPoints.Single(), options.Resolvers.Single(), options.Middlewares.Single()), Is.EqualTo(("https_in", "le", "secure@file")));
        var site = options.Current!;
        Assert.That((site.Site, site.Hosts.Single(), site.Target, site.TargetHttps, site.EntryPoint, site.Tls, site.CertResolver, site.Middlewares.Single()),
            Is.EqualTo(("shop", "shop.example.com", "192.0.2.20:8080", true, "https_in", ReverseProxySiteTls.Resolver, "le", "secure@file")));
    }

    [Test]
    public async Task ApplySite_WhenASiteOfTraefikChangesOrGoes_ShouldSendItWholeUnderTheNameOfItsModule()
    {
        var bench = await ProxyAsync(ReverseProxyKind.Traefik);
        bench.Tells["site.list"] = Rows("shop");
        TellsOneWrite(bench, "site.change");
        TellsOneWrite(bench, "site.remove");
        var edit = _NewShop with
        {
            Change = ReverseProxySiteChange.Edit, Site = "shop", Tls = ReverseProxySiteTls.Resolver, CertResolver = "le", Middlewares = ["secure@file", "auth@file"], TargetHttps = true
        };

        Assert.That((await bench.ApplyAsync(await bench.PreviewAsync(edit))).Applied, Is.True);
        Assert.That((await bench.ApplyAsync(await bench.PreviewAsync(new ReverseProxySiteRequest { Change = ReverseProxySiteChange.Remove, Site = "shop" }))).Message,
            Is.EqualTo(F(Messages.ProxySite_Removed, "Front", "shop.example.com")));

        Assert.That(Sent(bench.Written[0]), Is.EqualTo(
            "site.change cert-resolver=le confirm-seconds=0 entry-point=https_in hosts=new.example.com middlewares=secure@file auth@file site=wilco-site-shop@file target=192.0.2.61:80 target-https=True tls-mode=resolver version=0f3c"));
        Assert.That(Sent(bench.Written[1]), Is.EqualTo("site.remove confirm-seconds=0 site=wilco-site-shop@file version=0f3c"));
        Assert.That(await CodeOfAsync(bench.PreviewAsync(edit with { Site = "by_hand" })), Is.EqualTo(ApiErrorCodes.Forbidden), "written by hand");
        Assert.That(bench.Shell.Calls, Is.Zero);
    }

    [Test]
    public async Task ApplySites_WhenTheModuleDidNotWriteOneOfThem_ShouldTellWhich()
    {
        var bench = await ProxyAsync(ReverseProxyKind.Traefik);
        bench.Tells["site.list"] = Rows("a", "b");
        bench.Tells["site.change?"] = """["change the file of wilco-site-a@file","+ url: a","change the file of wilco-site-b@file","+ url: b","version: 0f3c"]""";
        bench.Tells["site.change"] = """{"sites":["wilco-site-a@file"],"notApplied":[{"site":"wilco-site-b@file","code":"rolled-back","reason":"no such server"}]}""";

        var shown = await PreviewSitesAsync(bench, "a", "b");
        var done = await bench.ApplyAsync(shown);

        Assert.That(shown.Files.Select(f => (f.File, f.Lines.Single().Text)), Is.EqualTo(new[] { ("wilco-site-a@file", "url: a"), ("wilco-site-b@file", "url: b") }));
        Assert.That((done.Applied, done.RolledBack, done.Details.Count), Is.EqualTo((false, true, 2)));
        Assert.That(done.Details[1], Does.Contain("no such server"));
        Assert.That(Sent(bench.Written.Single()), Is.EqualTo("site.change confirm-seconds=0 site=wilco-site-a@file wilco-site-b@file target=192.0.2.99:8080 target-https=False version=0f3c"));
    }

    // Traefik awaits each site: more of them than its module has the time to write are cut.
    [Test]
    public async Task ApplySites_WhenTheyAreTooManyForOneOrder_ShouldCutThemAndStopAtTheFirstFailure()
    {
        var bench = await TooManyAsync(ProofBy.Core, Protection.Test);

        var done = await bench.ApplyAsync(await PreviewSitesAsync(bench, "a", "b", "c", "d", "e"));

        Assert.That(bench.Written.Select(o => o.Arguments["site"].GetString()), Is.EqualTo(new[] { "wilco-site-a@file wilco-site-b@file", "wilco-site-c@file wilco-site-d@file" }));
        Assert.That((done.Applied, done.Details.Count), Is.EqualTo((false, 5)));
        Assert.That(done.Details[0], Is.EqualTo(F(Messages.ProxySite_Applied, "Front", "a.example.com")));
        Assert.That(done.Details[2], Does.Contain("no such server"));
        Assert.That(done.Details[4], Is.EqualTo(F(Messages.ProxySite_NotDone, "Front (e.example.com)", Messages.ProxySite_StoppedBefore)));
    }

    [Test]
    public async Task PreviewSites_WhenOneSignatureWouldNotCoverThem_ShouldRefuseBeforeTheFirst()
    {
        var bench = await TooManyAsync(ProofBy.Passkey, Protection.Production);

        var refused = await Assert.ThrowsAsync<ApiException>(() => PreviewSitesAsync(bench, "a", "b", "c", "d", "e"));

        Assert.That((refused!.Message, bench.Written.Count), Is.EqualTo((Messages.Error_Module_SeveralSignatures, 0)));
        Assert.That((await PreviewSitesAsync(bench, "a", "b")).Sites, Has.Count.EqualTo(2));
    }

    // What the module says, what the page reads, and whether the site may have changed.
    [TestCase("changed", ApiErrorCodes.Conflict)]
    [TestCase("no-right", ApiErrorCodes.BadRequest)]
    [TestCase("outcome-unknown", ModuleErrorCodes.OutcomeUnknown)]
    [TestCase("rolled-back", null)]
    [TestCase("to-check", null)]
    public async Task ApplySite_WhenTheModuleFails_ShouldSayItAndNeverSendItAgain(string code, string? expected)
    {
        var bench = await ProxyAsync(ReverseProxyKind.HaProxy);
        TellsOneWrite(bench, "site.create");
        bench.Tells["site.create"] = new Answer.Failed(code, "text of the module");
        var shown = await bench.PreviewAsync(_NewShop);

        if (expected is not null)
            Assert.That(await CodeOfAsync(bench.ApplyAsync(shown)), Is.EqualTo(expected));
        else
        {
            var done = await bench.ApplyAsync(shown);
            Assert.That((done.Applied, done.RolledBack), Is.EqualTo((false, code == "rolled-back")));
            Assert.That(done.Message, Does.Contain("text of the module"));
        }

        Assert.That(await CodeOfAsync(bench.ApplyAsync(shown)), Is.EqualTo(ApiErrorCodes.InvalidState));
        Assert.That((bench.Written.Count, bench.Shell.Calls), Is.EqualTo((1, 0)));
    }

    [Test]
    public async Task ApplySite_WhenItsModuleLeftSinceThePreview_ShouldNeverLeaveByTheClientOfTheCore()
    {
        var bench = await ProxyAsync(ReverseProxyKind.HaProxy);
        TellsOneWrite(bench, "site.create");
        var (first, second) = (await bench.PreviewAsync(_NewShop), await bench.PreviewAsync(_NewShop));

        await Links.Hub.ClosedAsync(bench.Session, CancellationToken.None);
        Assert.That(await CodeOfAsync(bench.ApplyAsync(first)), Is.EqualTo(ModuleErrorCodes.Unreachable));
        Assert.That(await CodeOfAsync(bench.PreviewAsync(_NewShop)), Is.EqualTo(ApiErrorCodes.InvalidState));
        await Places.TakeBackAsync("haproxy", bench.Id, CancellationToken.None);
        Assert.That((await Assert.ThrowsAsync<ApiException>(() => bench.ApplyAsync(second)))!.Message, Is.EqualTo(Messages.Error_ProxySite_PreviewExpired));

        Assert.That(bench.Written, Is.Empty);
        Assert.That(bench.Shell.Writes, Is.Zero);
    }

    // Confirmed without an answer, a broken way in to wilco would stay.
    [Test]
    public async Task Settle_WhenWilcoDoesNotAnswerByItsName_ShouldNotConfirmAndTellWhetherTheOldFileIsBack()
    {
        var bench = await ProxyAsync(ReverseProxyKind.HaProxy);
        var proxies = _Api.Services.GetRequiredService<ProxyModules>();
        var confirmed = 0;
        bench.Tells["site.confirm"] = (Func<Order, object>)(_ =>
        {
            confirmed++;
            return "{}";
        });

        Task<bool?> SettleAsync(bool answers) => bench.DoneAsync(proxies.SettleAsync(_Person, "dns-1", "c1", TimeSpan.Zero, TimeSpan.FromSeconds(2), _ => Task.FromResult(answers), CancellationToken.None));

        bench.Tells["proxy.state"] = """{"state":"read","restore":"failed"}""";
        Assert.That(await SettleAsync(false), Is.False);
        bench.Tells["proxy.state"] = """{"state":"read","restore":"waiting"}""";
        Assert.That(await SettleAsync(false), Is.False, "never seen back");
        bench.Tells["proxy.state"] = _ReadState;
        Assert.That((await SettleAsync(false), confirmed), Is.EqualTo(((bool?)true, 0)));

        Assert.That((await SettleAsync(true), confirmed), Is.EqualTo(((bool?)null, 1)));
        bench.Tells["site.confirm"] = new Answer.Failed("rolled-back", "not confirmed in time");
        Assert.That(await SettleAsync(true), Is.True);
    }

    [Test]
    public async Task ApplySite_WhenItServesWilco_ShouldBeConfirmedOnceWilcoAnswers()
    {
        var bench = await ProxyAsync(ReverseProxyKind.HaProxy);
        TellsOneWrite(bench, "site.create");
        bench.Tells["site.create"] = """{"version":"1a2b","change":"c1"}""";
        string? confirmed = null;
        bench.Tells["site.confirm"] = (Func<Order, object>)(order =>
        {
            confirmed = order.Arguments["change"].GetString();
            return "{}";
        });
        bench.Address.GetAsync(Arg.Any<CancellationToken>()).Returns(new PublicAddressDto { Url = "https://new.example.com" });

        var done = await bench.ApplyAsync(await bench.PreviewAsync(_NewShop));

        Assert.That((done.Applied, confirmed, bench.Written.Single().Arguments["confirm-seconds"].GetInt32()), Is.EqualTo((true, "c1", 40)));
    }

    // The account that wilco sets up is its own: the module has another one.
    [TestCase("write-account")]
    [TestCase("read-account")]
    public async Task InstallAccount_WhenAModuleServesTheProxy_ShouldRefuseBeforeAnythingIsSetUp(string door)
    {
        var bench = await ProxyAsync(ReverseProxyKind.HaProxy);
        var refusal = F(Messages.Docker_NotByModule, "Front");
        var url = $"/api/reverse-proxies/{bench.Id}/{door}";

        var probe = (await SendAsync<ReverseProxyAccountProbeDto>(HttpMethod.Get, url)).Data!;
        var refused = await SendAsync<ReverseProxyAccountResultDto>(HttpMethod.Post, url, new ReverseProxyAccountRequest { Command = "id" });

        Assert.That((probe.Ready, probe.Reason, probe.Command, probe.ManualCommand), Is.EqualTo((false, refusal, (string?)null, (string?)null)));
        Assert.That((refused.Error?.Code, refused.Error?.Message, bench.Far.Received), Is.EqualTo((ApiErrorCodes.ValidationError, refusal, 0)));
    }

    // --- Steps ---

    private static string Sent(Order order) =>
        $"{order.Function} {string.Join(' ', order.Arguments.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => $"{a.Key}={a.Value}"))}";

    private static string Rows(params string[] sites) =>
        JsonSerializer.Serialize(sites.Select(s => new { name = $"wilco-site-{s}@file", addresses = new[] { new { host = $"{s}.example.com", tls = true } }, targets = new[] { "http://192.0.2.61:80" } }));

    private static void TellsOneWrite(ProxyBench bench, string function)
    {
        bench.Tells[function + "?"] = $"""["+ one line","version: {_Version}"]""";
        bench.Tells[function] = """{"version":"1a2b"}""";
    }

    private static Task<ReverseProxySitePreviewDto> PreviewSitesAsync(ProxyBench bench, params string[] sites) => bench.DoneAsync(bench.Sites.PreviewBatchAsync(bench.Id,
        new ReverseProxySiteBatchRequest { Change = ReverseProxySiteChange.Edit, Sites = sites, Target = "192.0.2.99:8080" }, null, _Person, CancellationToken.None));

    /// <summary>Five sites, of a module that takes two at once and cannot write the third.</summary>
    private async Task<ProxyBench> TooManyAsync(ProofBy proof, Protection protection)
    {
        var bench = await ProxyAsync(ReverseProxyKind.Traefik, proof, protection);
        bench.Tells["site.list"] = Rows("a", "b", "c", "d", "e");
        bench.Tells["site.change?"] = (Func<Order, object>)(order => Count(order) > 2 ? new Answer.Failed("too-many", "two at once") : $"""["+ one line","version: {_Version}"]""");
        bench.Tells["site.change"] = (Func<Order, object>)(order =>
            order.Arguments["site"].GetString()!.Contains("site-c", StringComparison.Ordinal) ? new Answer.Failed("rolled-back", "no such server") : """{"version":"1a2b"}""");
        return bench;

        static int Count(Order order) => order.Arguments["site"].GetString()!.Split(' ').Length;
    }
}
