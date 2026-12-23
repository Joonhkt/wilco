extern alias WilcoWeb;
using Entities.Interfaces;
using Entities.Models;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>The person's "hide" choices: read once per circuit, read again if the first reading did not answer.</summary>
[TestFixture]
public sealed class HiddenOperationsStateTests
{
    [Test]
    public async Task EnsureAsync_WhenTheFirstReadFailed_ShouldReadAgainOnTheNextCall()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        api.GetMyHiddenOperationsAsync(Arg.Any<CancellationToken>()).Returns(
            ApiResponse<MyHiddenOperationsDto>.Fail("unavailable", "API indisponible"),
            ApiResponse<MyHiddenOperationsDto>.Ok(new MyHiddenOperationsDto { Operations = ["j1"] }));
        var state = new HiddenOperationsState(api);

        var first = await state.EnsureAsync();
        var second = await state.EnsureAsync();

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.Null);
            Assert.That(second?.Operations, Is.EqualTo(new[] { "j1" }), "relu après l'échec");
            Assert.That(state.Hiding.Operations, Does.Contain("j1"));
        });
    }

    [Test]
    public async Task EnsureAsync_WhenTheFirstReadAnswered_ShouldNotReadAgain()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        api.GetMyHiddenOperationsAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<MyHiddenOperationsDto>.Ok(new MyHiddenOperationsDto()));
        var state = new HiddenOperationsState(api);

        await state.EnsureAsync();
        await state.EnsureAsync();

        await api.Received(1).GetMyHiddenOperationsAsync(Arg.Any<CancellationToken>());
    }
}
