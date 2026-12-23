using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Numbers reserved to keep an old cloud template: never kept beyond the failure or the end of the job that carried them.</summary>
[TestFixture]
public sealed class KeepIdReservationsTests
{
    [Test]
    public void EnsureFree_WhenFails_ShouldReleaseTheReservedId()
    {
        var reservations = new KeepIdReservations();
        Assert.That(reservations.TryReserve("dc1", 9301), Is.True);
        Assert.That(reservations.TryReserve("dc1", 9301), Is.False, "déjà réservé pour un autre job");

        reservations.Release("dc1", 9301);

        Assert.That(reservations.TryReserve("dc1", 9301), Is.True, "rendu après l'échec");
    }

    [Test]
    public void Prune_WhenTheJobIsFinishedOrTheVmIsThere_ShouldForgetTheReservation()
    {
        var reservations = new KeepIdReservations();
        foreach (var id in new[] { 9301, 9302, 9303, 9304 })
            reservations.TryReserve("dc1", id);
        reservations.Attach("dc1", 9301, "job-fini");
        reservations.Attach("dc1", 9302, "job-en-cours");
        reservations.Attach("dc1", 9303, "job-fini");

        reservations.Prune("dc1", new HashSet<int> { 9303 }, job => job == "job-en-cours");

        Assert.Multiple(() =>
        {
            Assert.That(reservations.TryReserve("dc1", 9301), Is.True, "job fini sans cloner : n° rendu");
            Assert.That(reservations.TryReserve("dc1", 9302), Is.False, "job en cours : n° gardé");
            Assert.That(reservations.TryReserve("dc1", 9303), Is.True, "VM dans l'inventaire : réserve oubliée");
            Assert.That(reservations.TryReserve("dc1", 9304), Is.False, "pas encore de job lancé : n° gardé");
            Assert.That(reservations.TryReserve("dc2", 9304), Is.True, "autre datacenter");
        });
    }
}
