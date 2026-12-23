extern alias WilcoWeb;
using System.Net;
using System.Security.Cryptography;
using Entities.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Interface without .env: it starts without an authentication mode or Entra, opens the login page, and switches
///     from served HTTPS to the TLS proxy in front (and back) when the configuration read from the API changes, without restarting.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class WebWithoutEnvTests
{
    private string _TlsDirectory = null!;

    [SetUp]
    public void SetUp() => _TlsDirectory = Directory.CreateTempSubdirectory("wilco-l3-tls-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_TlsDirectory, true);

    [TestCase("")]
    public async Task Start_WhenNoAuthMode_ShouldSendToTheSignInPage(string mode)
    {
        await using var factory = Factory(mode, "Development");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        using var home = await client.GetAsync(new Uri("/", UriKind.Relative));
        using var login = await client.GetAsync(new Uri("/login", UriKind.Relative));

        Assert.Multiple(() =>
        {
            Assert.That(home.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
            Assert.That(home.Headers.Location?.ToString(), Does.Contain("/login"));
            Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task HttpsMode_WhenChangedByTheApi_ShouldSwitchWithoutRestart()
    {
        await using var factory = Factory("", "Production");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("http://localhost") });
        var state = factory.Services.GetRequiredService<WebConfigurationState>();

        using var served = await client.GetAsync(new Uri("/login", UriKind.Relative));
        var toProxy = state.Apply(new WebConfigurationDto { HttpsMode = "off", TrustedProxies = "192.0.2.10" });
        using var behindProxy = await client.GetAsync(new Uri("/login", UriKind.Relative));
        state.Apply(new WebConfigurationDto { HttpsMode = "auto" });
        using var servedAgain = await client.GetAsync(new Uri("/login", UriKind.Relative));

        Assert.Multiple(() =>
        {
            Assert.That(served.StatusCode, Is.EqualTo(HttpStatusCode.PermanentRedirect), "certificat de Wilco : HTTP redirigé");
            Assert.That(served.Headers.Location?.Scheme, Is.EqualTo("https"));
            Assert.That(toProxy, Is.True);
            Assert.That(behindProxy.StatusCode, Is.EqualTo(HttpStatusCode.OK), "proxy TLS devant : HTTP servi");
            Assert.That(servedAgain.StatusCode, Is.EqualTo(HttpStatusCode.PermanentRedirect));
            Assert.That(factory.Services.GetRequiredService<WilcoCertificateStore>().Current, Is.Not.Null, "certificat prêt pour le retour au HTTPS");
        });
    }

    private WebApplicationFactory<WilcoWeb::Program> Factory(string mode, string environment) =>
        new WebApplicationFactory<WilcoWeb::Program>().WithWebHostBuilder(host =>
        {
            host.UseEnvironment(environment);
            host.UseSetting("Authentication:Mode", mode);
            host.UseSetting("Authentication:LocalSigningKey", Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)));
            host.UseSetting("ApiBaseUrl", "http://127.0.0.1:9/api");
            host.UseSetting("Tls:Directory", _TlsDirectory);
            host.UseSetting("Wilco:KeysDirectory", _TlsDirectory);
        });
}
