using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Connectors;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Address of a refused package in the audit: never its account nor its parameters.</summary>
[TestFixture]
public sealed class AppPackageRefusalTests
{
    [Test]
    public async Task AddAsync_WhenTheAddressCarriesAnAccount_ShouldNotWriteItInTheAudit()
    {
        var written = new List<string>();
        var audit = Substitute.For<IAuditService>();
        audit.LogAsync(Arg.Any<AppUser>(), AuditActions.AppPackageAdd, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<AuditContext?>()).Returns(call =>
        {
            written.Add(call.ArgAt<string>(3) + " " + string.Join(' ', call.ArgAt<AuditContext?>(4)!.Detail!.Parts.SelectMany(p => p.Args ?? []).Select(a => a.ToString())));
            return (string?)null;
        });
        var service = new AppPackageService(Substitute.For<IDbContextFactory<WilcoDbContext>>(), Substitute.For<ISemaphoreClient>(), Substitute.For<ISettingsService>(), audit,
            TimeProvider.System, NullLogger<AppPackageService>.Instance);

        await Assert.ThatAsync(() => service.AddAsync(new AppPackageRequest { Url = "https://someone:s3cret@depot.example.org/app.zip?token=t0ken", Sha256 = new string('a', 64) },
            AppUser.System, CancellationToken.None), Throws.InstanceOf<ApiException>());

        Assert.Multiple(() =>
        {
            Assert.That(written, Has.Count.EqualTo(1));
            Assert.That(written[0], Does.Contain("depot.example.org/app.zip").And.Not.Contain("s3cret").And.Not.Contain("someone").And.Not.Contain("t0ken"));
        });
    }
}
