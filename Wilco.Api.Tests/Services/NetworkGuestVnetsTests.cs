using Entities.Constants;
using Entities.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class NetworkGuestVnetsTests
{
    [Test]
    public async Task GetGuestVnetsAsync_WhenNetworkReportNeverRead_ShouldReturnNullNotAnEmptyList()
    {
        var access = Substitute.For<IAccessContext>();
        access.Scope(Capabilities.Infrastructure).Returns(AccessScope.Everything);
        // Only the access is used before the report read: the rest is not touched on this path.
        var service = new NetworkService(null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, access, null!, TimeProvider.System,
            NullLogger<NetworkService>.Instance);

        Assert.That(await service.GetGuestVnetsAsync("dc1", CancellationToken.None), Is.Null, "nombre inconnu, pas « 0 VM »");
    }
}
