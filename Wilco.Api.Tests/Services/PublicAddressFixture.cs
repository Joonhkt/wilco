using Microsoft.Extensions.Options;
using Wilco.Api.Configuration;
using Wilco.Api.Services;
using Wilco.Api.Services.PublicAddress;

namespace Wilco.Api.Tests.Services;

/// <summary>Application address of the tests: PUBLIC_URL only (empty setting).</summary>
internal static class PublicAddressFixture
{
    public static IPublicAddress FromEnvironment(string? url) =>
        new PublicAddressReader(Substitute.For<ISettingsService>(), Options.Create(new NotificationOptions { PublicUrl = url }));
}
