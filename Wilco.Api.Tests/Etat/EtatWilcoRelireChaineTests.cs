using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Etat;

/// <summary>
///     "Read again" the chain (key put back with the recovery code) during a check started with the old key: the earlier check must
///     leave neither its resume point nor its key breaks, otherwise the restored key is never reread from the genesis.
/// </summary>
[TestFixture]
public sealed class EtatWilcoRelireChaineTests
{
    private static AuditChainReport Report(bool intact, byte id) =>
        new(intact, 0, 10, 1, [id], null, null) { Resume = new AuditChainResume(id, [id], true, 1, 0) };

    private static AuditChainVerification Pass(bool intact, byte id) => new(Report(intact, id), Report(intact, id));

    [Test]
    public async Task RelireChaine_WhenAVerificationOfTheOldKeyFinishesAfterTheRestart_ShouldNotLeaveItsResumePoint()
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(10L);
        settings.GetInteger(EtatWilcoSettings.ChainCacheMinutes).Returns(0L);
        var audit = Substitute.For<IAuditRepository>();
        var oldKey = new TaskCompletionSource<AuditChainVerification>(TaskCreationOptions.RunContinuationsAsynchronously);
        var newKey = new TaskCompletionSource<AuditChainVerification>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resumes = new List<AuditChainResume?>();
        var calls = 0;
        audit.VerifyChainAsync(default, default, default, default, default).ReturnsForAnyArgs(call =>
        {
            resumes.Add(call.ArgAt<AuditChainResume?>(2));
            return Interlocked.Increment(ref calls) switch { 1 => oldKey.Task, 2 => newKey.Task, _ => Task.FromResult(Pass(true, 9)) };
        });
        var service = new EtatWilcoService(Substitute.For<IDbContextFactory<WilcoDbContext>>(), null!, null!, null!, null!, Substitute.For<IDatacenterRepository>(),
            audit, AuditChainVault.ChargerOuCreer(null), settings, null!, null!, TimeProvider.System, NullLogger<EtatWilcoService>.Instance);

        var first = service.ReadChainAsync(CancellationToken.None);
        service.RelireChaine();
        var second = service.ReadChainAsync(CancellationToken.None);
        newKey.SetResult(Pass(true, 2));
        await second;
        oldKey.SetResult(Pass(false, 1));
        await first;
        await service.ReadChainAsync(CancellationToken.None);

        Assert.That(calls, Is.EqualTo(3), "trois vérifications : l'ancienne, la relue, la suivante");
        Assert.That(resumes[2]?.Id, Is.EqualTo((long)2), "la suivante reprend de la relecture, jamais de la vérification de l'ancienne clé");
    }
}
