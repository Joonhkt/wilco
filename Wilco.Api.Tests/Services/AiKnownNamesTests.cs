using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute.ExceptionExtensions;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Names masked before a text leaves for the AI: without all of them, nothing leaves.</summary>
[TestFixture]
public sealed class AiKnownNamesTests
{
    [Test]
    public async Task GetAsync_WhenTheClientsCannotBeRead_ShouldRefuseInsteadOfLeavingTheirNamesOut()
    {
        var inventory = Substitute.For<IInventoryService>();
        inventory.CachedNames().Returns(["pve-01"]);
        var clients = Substitute.For<IClientRegistry>();
        clients.GetAllAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("base illisible"));

        await Assert.ThatAsync(() => new AiKnownNames(inventory, clients, NullLogger<AiKnownNames>.Instance).GetAsync(CancellationToken.None),
            Throws.InstanceOf<ApiException>());
    }
}
