using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Modules.Journaux;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Changing the Loki address erases its kept credential; another path on the same origin keeps it.</summary>
[TestFixture]
public sealed class BoundSecretIntegrationTests
{
    [Test]
    public async Task SetAsync_WhenTheLokiAddressChangesOrigin_ShouldForgetItsCredential()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var settings = factory.Services.GetRequiredService<ISettingsService>();
        var credential = factory.Services.GetRequiredService<ILokiCredentialStore>();
        await settings.SetAsync(LokiSettings.Url.Key, "https://loki.example.com:3100", AppUser.System, CancellationToken.None);
        await credential.SetAsync("jeton-loki", AppUser.System, CancellationToken.None);

        await settings.SetAsync(LokiSettings.Url.Key, "https://loki.example.com:3100/sous-chemin", AppUser.System, CancellationToken.None);
        var sameOrigin = await credential.GetAsync(CancellationToken.None);
        await settings.SetAsync(LokiSettings.Url.Key, "https://ailleurs.example.net:3100", AppUser.System, CancellationToken.None);
        var elsewhere = await credential.GetAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(sameOrigin, Is.EqualTo("jeton-loki"), "même origine : gardé");
            Assert.That(elsewhere, Is.Null, "autre hôte : effacé");
        });
    }
}
