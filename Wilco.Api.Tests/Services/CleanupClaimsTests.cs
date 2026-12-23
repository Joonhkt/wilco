using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Cleanup of old templates: only one job at a time per datacenter.</summary>
[TestFixture]
public sealed class CleanupClaimsTests
{
    [Test]
    public void TryClaim_WhenAJobStillCleans_ShouldRefuseTheSecondOne()
    {
        var claims = new CleanupClaims();
        Assert.That(claims.TryClaim("dc1", _ => true), Is.True);
        Assert.That(claims.TryClaim("dc1", _ => true), Is.False, "job en train de partir : pas de second nettoyage");

        claims.Attach("dc1", "job-1");

        Assert.Multiple(() =>
        {
            Assert.That(claims.TryClaim("dc1", job => job == "job-1"), Is.False, "job en cours");
            Assert.That(claims.TryClaim("dc2", _ => true), Is.True, "autre datacenter");
            Assert.That(claims.TryClaim("dc1", _ => false), Is.True, "job fini : le nettoyage se reprend");
        });
    }

    [Test]
    public void Release_WhenTheStartFailed_ShouldGiveTheCleaningBack()
    {
        var claims = new CleanupClaims();
        claims.TryClaim("dc1", _ => true);

        claims.Release("dc1");

        Assert.That(claims.TryClaim("dc1", _ => true), Is.True);
    }
}
