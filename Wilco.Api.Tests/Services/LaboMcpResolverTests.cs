using Entities.Models;
using Entities.Resources;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Mcp;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>A lab environment is designated by its name or identifier, with a single not-found message that never names the owner.</summary>
[TestFixture]
public sealed class LaboMcpResolverTests
{
    private readonly AppUser _User = new("user:ana", "ana@example.org", [], null, null);
    private readonly EffectiveAccessDto _Access = new() { PrincipalId = "user:ana" };

    [Test]
    public async Task IdAsync_WhenNameIdOrSomeoneElses_ShouldResolveMineAndRefuseTheRestWithOneMessage()
    {
        var labo = Substitute.For<ILaboService>();
        var mine = new LaboEnvironmentDto { Id = "env-1", Name = "recette", OwnerId = "user:ana" };
        labo.GetEnvironmentAsync("env-1", _User, _Access, Arg.Any<CancellationToken>()).Returns(mine);
        labo.GetEnvironmentAsync(Arg.Is<string>(s => s != "env-1"), _User, _Access, Arg.Any<CancellationToken>())
            .Returns<LaboEnvironmentDto>(_ => throw ApiException.Forbidden("Cet environnement appartient à Bob."));
        labo.GetAccueilAsync(_User, _Access, Arg.Any<CancellationToken>()).Returns(new AccueilLaboDto { Environments = [mine] });

        var byId = await LaboMcpResolver.IdAsync(labo, _User, _Access, " env-1 ", CancellationToken.None);
        var byName = await LaboMcpResolver.IdAsync(labo, _User, _Access, "Recette", CancellationToken.None);
        var unknown = await Assert.ThrowsAsync<ApiException>(() => LaboMcpResolver.IdAsync(labo, _User, _Access, "autre", CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That((byId, byName), Is.EqualTo(("env-1", "env-1")));
            Assert.That(unknown!.Message, Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Error_Mcp_EnvironmentUnknown, "autre")));
            Assert.That(unknown.Message, Does.Not.Contain("Bob"));
        });
    }
}
