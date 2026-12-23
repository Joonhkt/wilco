using System.Reflection;
using Entities.Constants;
using Microsoft.AspNetCore.Authorization;
using Wilco.Api.Auth;
using Wilco.Api.Connectors;
using Wilco.Api.Controllers;

namespace Wilco.Api.Tests.Services;

/// <summary>Certificates page: its own function, reserved to the infra admin; expiry of the Gatus monitors read from their last result.</summary>
[TestFixture]
public sealed class CertificatesRightsTests
{
    [Test]
    public void Controller_WhenRead_ShouldBeAdminInfraAndItsOwnFunctionOnly() =>
        Assert.Multiple(() =>
        {
            Assert.That(typeof(CertificatesController).GetCustomAttribute<AuthorizeAttribute>()!.Roles, Is.EqualTo(UserRoles.ManageCertificates));
            Assert.That(typeof(CertificatesController).GetCustomAttribute<FunctionAttribute>()!.Function, Is.EqualTo(Capabilities.Certificates));
            Assert.That(UserRoles.ManageCertificates.Split(','), Is.EqualTo(new[] { UserRoles.DevOps, UserRoles.Of(Capabilities.Certificates) }),
                "Admin infra et la fonction propre, ni IT ni Datacenters");
            Assert.That(Capabilities.All, Does.Contain(Capabilities.Certificates));
        });

    [Test]
    public void ReadStatuses_WhenTheLastResultCarriesACertificateExpiration_ShouldGiveItsDaysLeft()
    {
        const string body = """
            [{"name":"shop","group":"Dupont","key":"dupont_shop","results":[{"success":true,"duration":1000000,"certificateExpiration":1080000000000000}]},
             {"name":"ping","group":"Dupont","key":"dupont_ping","results":[{"success":true,"duration":1000000}]}]
            """;

        var endpoints = GatusJson.ReadStatuses(body);

        Assert.Multiple(() =>
        {
            Assert.That(endpoints[0].CertificateDays, Is.EqualTo(12), "12,5 jours arrondis vers le bas");
            Assert.That(endpoints[1].CertificateDays, Is.Null, "sans HTTPS : pas d'échéance");
        });
    }
}
