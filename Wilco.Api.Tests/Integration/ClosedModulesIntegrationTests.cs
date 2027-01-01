extern alias WilcoWeb;

using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wilco.Api.LinkedModules;
using Wilco.Api.Tunnel;
using Relay = WilcoWeb::Wilco.Services.EnrolementRelayEndpoint;

namespace Wilco.Api.Tests.Integration;

/// <summary>The linked modules are closed unless the configuration opens them: no route, no first link, no port, no way in by the tunnel, no relay.</summary>
[TestFixture]
public sealed class ClosedModulesIntegrationTests
{
    private const string _Beside = "wss://api:7425/tunnel";
    private string _Folder = null!;

    [SetUp]
    public void SetUp() => _Folder = Directory.CreateTempSubdirectory("wilco-closed-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_Folder, true);

    [Test]
    public async Task Routes_WhenNobodyOpenedTheModules_ShouldNotExistWhateverTheBody()
    {
        await using var wilco = new ApiFactory();
        using var client = wilco.CreateClient();
        // No JSON at all, then more than the routes accept: either would be answered otherwise by whoever reads it.
        string[] bodies = ["not json", new('a', 2 * 1024 * 1024)];
        foreach (var path in new[]
                 {
                     "/api/modules", "/API/Modules/", "/api/modules?core=https://wilco.example.com", "/api/modules/enrolment", "/api/modules/enrolment/certificate",
                     "/api/modules/call", "/api/modules/places/link", "/api/modules/dns-1/accept"
                 })
        {
            foreach (var body in bodies)
            {
                using var asked = new StringContent(body, Encoding.UTF8, "application/json");
                using var answer = await client.PostAsync(path, asked);
                Assert.That(answer.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), path);
            }
        }

        foreach (var path in new[] { "/api/modules", "/api/modules/dns-1", "/api/modules/dns-1/health" })
        {
            using var answer = await client.GetAsync(path);
            Assert.That(answer.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), path);
        }
    }

    [Test]
    public async Task Routes_WhenTheConfigurationOpensTheModules_ShouldAnswer()
    {
        await using var wilco = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:ModulesOpen"] = "true" });
        using var client = wilco.CreateClient();

        using var list = await client.GetAsync("/api/modules");

        Assert.That(list.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(EcouteurTunnel.Admitted(wilco.Services, new OptionsTunnel()), Is.Not.Null);
    }

    [Test]
    public async Task FirstLinks_WhenNobodyOpenedTheModules_ShouldReadNothing()
    {
        var request = Path.Combine(Directory.CreateDirectory(Path.Combine(_Folder, "docker")).FullName, FirstLinks.RequestFile);
        await File.WriteAllTextAsync(request, "{}");
        await using var wilco = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:FirstLinks"] = _Folder, ["Wilco:FirstLinksTunnel"] = _Beside });
        using var client = wilco.CreateClient();

        // Open, it reads for an hour.
        await wilco.Services.GetServices<IHostedService>().OfType<FirstLinks>().Single().ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.That(File.Exists(request), Is.True, "left as it was");
        Assert.That(File.Exists(Path.Combine(wilco.DataDirectory, FirstLinks.MarkFile)), Is.False, "the hour has not begun");
    }

    [Test]
    public async Task Tunnel_WhenNobodyOpenedTheModules_ShouldNotExpectThem()
    {
        await using var wilco = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:FirstLinksTunnel"] = _Beside });
        var options = wilco.Services.GetRequiredService<OptionsTunnel>();

        Assert.That(options.Ports, Is.Empty, "7425 does not listen");
        Assert.That(options.Noms(), Is.EqualTo(new[] { "localhost" }), "nor is its name in the certificate of the core");
        Assert.That(EcouteurTunnel.Admitted(wilco.Services, new OptionsTunnel { Ouvrir = true }), Is.Null, "nor on the port of the productions");
    }

    [TestCase(null, false)]
    [TestCase("false", false)]
    [TestCase("true", true)]
    public async Task Relay_WhenTheModulesAreClosed_ShouldOnlyServeTheProductions(string? open, bool isServed)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Wilco:ModulesOpen"] = open });
        builder.Services.AddHttpClient();
        await using var web = builder.Build();

        Relay.MapEnrolementRelay(web);

        var served = ((IEndpointRouteBuilder)web).DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>().Select(e => e.RoutePattern.RawText).ToList();
        Assert.That(served, Has.Member("/api/enrolement/demande"));
        Assert.That(served.Contains("/api/modules/enrolment"), Is.EqualTo(isServed));
        Assert.That(served.Contains("/api/modules/enrolment/certificate"), Is.EqualTo(isServed));
    }
}
