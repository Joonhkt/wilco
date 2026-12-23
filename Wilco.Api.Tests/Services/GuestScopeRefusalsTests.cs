using Entities.Models;
using Microsoft.AspNetCore.Http;
using Wilco.Api.Controllers;

namespace Wilco.Api.Tests.Services;

/// <summary>Bulk action without any allowed VM: the response is that of a single VM, the same for all bulk actions.</summary>
[TestFixture]
public sealed class GuestScopeRefusalsTests
{
    private static BulkPowerItemResult Refused(string code, string message) =>
        new() { DatacenterId = "dc", VmId = 100, Name = "compta2", Success = false, Error = new ErrorDetail { Code = code, Message = message } };

    [Test]
    public void Denied_WhenOneGuestIsVisibleWithoutTheFunction_ShouldAnswerForbidden()
    {
        var denied = GuestScopeRefusals.Denied([Refused(ApiErrorCodes.NotFound, "introuvable"), Refused(ApiErrorCodes.Forbidden, "fonction absente")]);
        Assert.Multiple(() =>
        {
            Assert.That(denied.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
            Assert.That(denied.Message, Is.EqualTo("fonction absente"));
        });
    }

    [Test]
    public void Denied_WhenNoGuestIsVisible_ShouldAnswerNotFound() =>
        Assert.That(GuestScopeRefusals.Denied([Refused(ApiErrorCodes.NotFound, "introuvable")]).StatusCode, Is.EqualTo(StatusCodes.Status404NotFound));

    /// <summary>Package update: a datacenter that does not answer was reported as "403" (missing right) instead of "503".</summary>
    [Test]
    public void Denied_WhenTheDatacenterDoesNotAnswer_ShouldAnswerUnavailableNotForbidden()
    {
        var denied = GuestScopeRefusals.Denied([Refused(ApiErrorCodes.ProxmoxUnreachable, "Labo ne répond pas")]);
        Assert.Multiple(() =>
        {
            Assert.That(denied.StatusCode, Is.EqualTo(StatusCodes.Status503ServiceUnavailable));
            Assert.That(denied.Code, Is.EqualTo(ApiErrorCodes.ProxmoxUnreachable));
        });
    }
}
