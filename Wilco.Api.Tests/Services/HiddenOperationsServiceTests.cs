using Microsoft.EntityFrameworkCore;
using Entities.Models;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Hiding an operation: the request names exactly one kind or one operation, of at most 300 characters, blanks excluded.</summary>
[TestFixture]
public sealed class HiddenOperationsServiceTests
{
    private static readonly AppUser _User = new("u1", "u1@x.example", [], null, null);

    [Test]
    public async Task KindDeBlancsEtOperationTropLongueSontRefuses()
    {
        var service = new HiddenOperationsService(Substitute.For<IDbContextFactory<WilcoDbContext>>(), TimeProvider.System);
        var tooLong = new string('a', 400);

        // Blank or empty kind + operation too long: the limit applies to the operation, not to the empty kind.
        await Assert.ThrowsAsync<ApiException>(() => service.SetAsync(_User, new MyHideOperationRequest { Kind = "   ", Operation = tooLong, Hidden = true }, CancellationToken.None));
        await Assert.ThrowsAsync<ApiException>(() => service.SetAsync(_User, new MyHideOperationRequest { Kind = "", Operation = tooLong, Hidden = true }, CancellationToken.None));
        await Assert.ThrowsAsync<ApiException>(() => service.SetAsync(_User, new MyHideOperationRequest { Kind = tooLong, Hidden = true }, CancellationToken.None));
        await Assert.ThrowsAsync<ApiException>(() => service.SetAsync(_User, new MyHideOperationRequest { Kind = " ", Operation = "  ", Hidden = true }, CancellationToken.None));
    }
}
