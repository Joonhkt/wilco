using Entities.Settings;
using Wilco.Api.Extensions;

namespace Wilco.Api.Tests.Integrations;

/// <summary>HTTP clients of the notification channels: the client timeout exceeds the longest configurable delay.</summary>
[TestFixture]
public sealed class IntegrationServiceCollectionExtensionsTests
{
    [Test]
    public void DelaiClientCouvreLeMaximumDuReglage() =>
        Assert.That(IntegrationServiceCollectionExtensions.ChannelClientTimeout, Is.GreaterThan(TimeSpan.FromSeconds(NotificationsSettings.TimeoutSeconds.Max ?? 120)));
}
