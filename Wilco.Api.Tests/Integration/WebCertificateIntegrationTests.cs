using System.Net;
using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>HTTPS certificate of the interface: only the interface (technical token) sends it, the API keeps it for the health dot.</summary>
[TestFixture]
public sealed class WebCertificateIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    private static WebCertificateStateDto State(string fingerprint = "AA:BB") => new()
    {
        SelfSigned = true, Subject = "CN=wilco", Issuer = "CN=wilco", NotAfter = DateTimeOffset.UtcNow.AddDays(300), Fingerprint = fingerprint
    };

    [Test]
    public async Task Put_WhenCalledByTheWebService_ShouldKeepTheStateAndReplaceItOnTheNextCall()
    {
        var factory = await _Hosts.GetAsync(roles: UserRoles.WilcoWeb);
        using var web = factory.CreateClient();
        var first = await web.PutAsJsonAsync("/api/web-certificate", State("11:11"));
        var second = await web.PutAsJsonAsync("/api/web-certificate", State("22:22") with { SelfSigned = false });
        var kept = await factory.Services.GetRequiredService<IWebCertificateStore>().GetAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(kept?.Fingerprint, Is.EqualTo("22:22"), "un seul état, le dernier");
            Assert.That(kept?.SelfSigned, Is.False);
        });
    }

    [TestCase(UserRoles.DevOps)]
    [TestCase("Wilco.Certificates")]
    public async Task Put_WhenCalledByAnyoneButTheWebService_ShouldBeRefused(string role)
    {
        var factory = await _Hosts.GetAsync(roles: role);
        using var person = factory.CreateClient();
        var refused = await person.PutAsJsonAsync("/api/web-certificate", State());

        Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task Put_WhenFingerprintIsMissing_ShouldBeRefused()
    {
        var factory = await _Hosts.GetAsync(roles: UserRoles.WilcoWeb);
        using var web = factory.CreateClient();
        var refused = await web.PutAsJsonAsync("/api/web-certificate", State("  "));

        Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task Delete_WhenTheInterfaceNoLongerServesHttps_ShouldForgetTheState()
    {
        var factory = await _Hosts.GetAsync(roles: UserRoles.WilcoWeb);
        using var web = factory.CreateClient();
        await web.PutAsJsonAsync("/api/web-certificate", State("33:33"));
        var cleared = await web.DeleteAsync("/api/web-certificate");
        var again = await web.DeleteAsync("/api/web-certificate");
        var kept = await factory.Services.GetRequiredService<IWebCertificateStore>().GetAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(cleared.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.OK), "rien à effacer : toujours bon");
            Assert.That(kept, Is.Null, "plus d'état : le point « auto-signé » disparaît");
        });
    }

    [TestCase(UserRoles.DevOps)]
    [TestCase("Wilco.Certificates")]
    public async Task Delete_WhenCalledByAnyoneButTheWebService_ShouldBeRefused(string role)
    {
        var factory = await _Hosts.GetAsync(roles: role);
        using var person = factory.CreateClient();

        Assert.That((await person.DeleteAsync("/api/web-certificate")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }
}
