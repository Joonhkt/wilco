using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Guard of the master key ("cles" volume) against a real database: fingerprint stored at first startup, same key accepted, other
///     key or missing key in front of this database = stop, without ever rewriting the fingerprint.
/// </summary>
[TestFixture]
public sealed class CleMaitreGardeIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();
    private ApiFactory _Factory = null!;

    [SetUp]
    public async Task SetUp() => _Factory = await _Hosts.GetAsync();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    private async Task VerifierAsync(string? cle)
    {
        await using var scope = _Factory.Services.CreateAsyncScope();
        await CleMaitreGarde.VerifierAsync(scope.ServiceProvider.GetRequiredService<WilcoDbContext>(), cle, NullLogger.Instance, CancellationToken.None);
    }

    private async Task<string?> EmpreinteAsync()
    {
        await using var scope = _Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<WilcoDbContext>().AppSettings
            .Where(s => s.Key == CleMaitreGarde.Repere).Select(s => s.Value).SingleOrDefaultAsync();
    }

    [Test]
    public async Task VerifierAsync_WhenFirstStartThenSameKey_ShouldRecordTheFingerprintAndAccept()
    {
        var cle = ClesInstallation.NouvelleCleMaitre();

        await VerifierAsync(cle);
        await VerifierAsync(cle);

        Assert.That(await EmpreinteAsync(), Is.EqualTo(EmpreinteCleMaitre.Calculer(cle)));
    }

    [Test]
    public async Task VerifierAsync_WhenAnotherKeyMeetsTheDatabase_ShouldStopAndKeepTheFingerprint()
    {
        var cle = ClesInstallation.NouvelleCleMaitre();
        await VerifierAsync(cle);
        var autre = ClesInstallation.NouvelleCleMaitre();

        var erreur = await Assert.ThrowsAsync<InvalidOperationException>(() => VerifierAsync(autre));

        Assert.That(erreur!.Message, Does.Contain("volume cles"));
        Assert.That(erreur.Message, Does.Not.Contain(autre));
        Assert.That(await EmpreinteAsync(), Is.EqualTo(EmpreinteCleMaitre.Calculer(cle)));
    }

    [Test]
    public async Task VerifierAsync_WhenTheKeyIsMissing_ShouldStopWithoutCreatingOne()
    {
        await VerifierAsync(ClesInstallation.NouvelleCleMaitre());

        await Assert.ThrowsAsync<InvalidOperationException>(() => VerifierAsync(null));
    }
}
