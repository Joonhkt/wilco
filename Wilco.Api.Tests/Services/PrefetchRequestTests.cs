using Entities.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Services.Prefetch;

namespace Wilco.Api.Tests.Services;

/// <summary>Body of <c>POST /api/prefetch</c>: a null target is refused (400), not a 500 error.</summary>
[TestFixture]
public sealed class PrefetchRequestTests
{
    [Test]
    public async Task PostAsync_WhenATargetIsNull_ShouldRefuseWithAValidationErrorAndReadNothing()
    {
        var service = Substitute.For<IPrefetchService>();
        var controller = new PrefetchController(service);

        var error = await Assert.ThrowsAsync<ApiException>(() => controller.PostAsync(new PrefetchRequest([new PrefetchTarget("dc1"), null!]), CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(error!.Code, Is.EqualTo(ApiErrorCodes.ValidationError));
            Assert.That(error.StatusCode, Is.EqualTo(StatusCodes.Status400BadRequest));
            Assert.That(error.Message, Does.Not.Contain("Object reference"));
        });
        _ = service.DidNotReceiveWithAnyArgs().RunAsync(default!, default);
    }

    [Test]
    public async Task PostAsync_WhenTargetsAreValid_ShouldReadThem()
    {
        var service = Substitute.For<IPrefetchService>();
        service.RunAsync(default!, default).ReturnsForAnyArgs(2);

        var result = await new PrefetchController(service).PostAsync(new PrefetchRequest([new PrefetchTarget("dc1"), new PrefetchTarget("dc2", 100)]), CancellationToken.None);

        Assert.That(((OkObjectResult)result.Result!).StatusCode, Is.EqualTo(200));
    }

    [Test]
    public void Bounded_WhenATargetIsNull_ShouldSkipItInsteadOfFailing() =>
        Assert.That(PrefetchRules.Bounded([new PrefetchTarget("dc1"), null!], 10), Is.EqualTo(new[] { new PrefetchTarget("dc1") }));
}
