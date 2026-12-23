using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Portail.Annuaire;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Renewal of the client directory secret: a Microsoft Graph refusal is reported, never taken for a success.</summary>
[TestFixture]
public sealed class ClientDirectoryProvisionerIntegrationTests
{
    private ApiFactory _Factory = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp() => _Factory = new ApiFactory();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Factory.DisposeAsync();

    private IDbContextFactory<WilcoDbContext> Contexts => _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();

    [Test]
    public async Task RenewSecret_WhenGraphRefuses_ShouldFailWithReason()
    {
        await using (var db = await Contexts.CreateDbContextAsync())
            await db.UpsertAsync(ClientDirectoryProvisioner.StateRow, JsonSerializer.Serialize(new EtatAnnuaire
            {
                TenantId = "22222222-2222-2222-2222-222222222222", ApplicationObjet = "app", ApplicationId = "33333333-3333-3333-3333-333333333333",
                SecretCle = "k1", Faites = Enum.GetValues<EtapeAnnuaire>().Where(e => e is not (EtapeAnnuaire.Secret or EtapeAnnuaire.Connexion)).ToArray()
            }), TimeProvider.System, "test", CancellationToken.None);
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(call => long.Parse(call.Arg<SettingDefinition>().Default, CultureInfo.InvariantCulture));
        settings.GetText(Arg.Any<SettingDefinition>()).Returns("");
        var graph = new FakeGraph();
        var http = Substitute.For<IHttpClientFactory>();
        http.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(graph, false));
        using var provisioner = new ClientDirectoryProvisioner(Contexts, _Factory.Services.GetRequiredService<SecretsIntegrations>(), settings,
            Substitute.For<IClientDirectoryGroups>(), http, TimeProvider.System, NullLogger<ClientDirectoryProvisioner>.Instance);
        var jeton = typeof(ClientDirectoryProvisioner).GetNestedType("Jeton", BindingFlags.NonPublic)!;
        typeof(ClientDirectoryProvisioner).GetField("_Graph", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(provisioner, Activator.CreateInstance(jeton, "jeton", null, DateTimeOffset.UtcNow.AddHours(1)));
        var premier = await provisioner.RotateSecretAsync(CancellationToken.None);
        graph.Refuse = true;

        var refus = await Assert.ThrowsAsync<ApiException>(() => provisioner.RotateSecretAsync(CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(premier.Steps.Single(s => s.Step == nameof(EtapeAnnuaire.Secret)).Status, Is.EqualTo(nameof(StatutEtape.Faite)), "premier renouvellement : fait");
            Assert.That(refus!.Message, Does.Contain("Policy refused"), "la raison de Microsoft est dite");
        });
    }

    /// <summary>Directory Graph: new secret created, then refused when <see cref="Refuse" /> is true.</summary>
    private sealed class FakeGraph : HttpMessageHandler
    {
        public bool Refuse { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            if (url.EndsWith("/addPassword", StringComparison.Ordinal))
                return Task.FromResult(Refuse
                    ? Json(HttpStatusCode.BadRequest, "{\"error\":{\"code\":\"Request_BadRequest\",\"message\":\"Policy refused\"}}")
                    : Json(HttpStatusCode.OK, "{\"secretText\":\"nouveau\",\"keyId\":\"k2\",\"endDateTime\":\"2030-01-01T00:00:00Z\"}"));
            return Task.FromResult(Json(HttpStatusCode.OK, "{}"));
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
