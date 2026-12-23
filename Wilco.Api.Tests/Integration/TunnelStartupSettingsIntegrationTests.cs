using Entities.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;
using Wilco.Api.Tunnel;

namespace Wilco.Api.Tests.Integration;

/// <summary>Tunnel: "listening open" and "address" set in Settings are read from the database before the host chooses its ports.</summary>
[TestFixture]
public sealed class TunnelStartupSettingsIntegrationTests
{
    [Test]
    public async Task Lire_WhenTheSettingsAreInTheDatabase_ShouldGiveTheOpenFlagAndTheAddress()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var settings = factory.Services.GetRequiredService<ISettingsService>();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Wilco"] = factory.ConnectionString }).Build();

        var avant = ReglagesTunnelDemarrage.Lire(configuration);
        await settings.SetAsync(InstallationSettings.TunnelOpen.Key, "true", Wilco.Api.Auth.AppUser.System, CancellationToken.None);
        await settings.SetAsync(InstallationSettings.TunnelAddress.Key, "wss://wilco.example.com:7424/tunnel", Wilco.Api.Auth.AppUser.System, CancellationToken.None);
        var apres = ReglagesTunnelDemarrage.Lire(configuration);

        Assert.Multiple(() =>
        {
            Assert.That(avant, Is.EqualTo((false, (string?)null)));
            Assert.That(apres.Ouvert, Is.True);
            Assert.That(apres.Adresse, Is.EqualTo("wss://wilco.example.com:7424/tunnel"));
        });
    }
}
