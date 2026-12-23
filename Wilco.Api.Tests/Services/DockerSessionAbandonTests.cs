using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Docker session opened but never connected (dialog closed during opening): removed right away by the person who opened it,
///     for this VM only; another person, another VM or an unknown session do not touch it.
/// </summary>
[TestFixture]
public sealed class DockerSessionAbandonTests
{
    [Test]
    public void Abandon_WhenItsOwnerAbandonsIt_ShouldRemoveTheSession()
    {
        var store = Store();
        var id = store.Add(Session());

        Assert.Multiple(() =>
        {
            Assert.That(store.Abandon(id, "dc1", 100, "alice"), Is.True);
            Assert.That(store.Take(id, "alice"), Is.Null, "la session abandonnée ne se relie plus");
        });
    }

    [TestCase("bob", "dc1", 100)]
    [TestCase("alice", "dc2", 100)]
    [TestCase("alice", "dc1", 101)]
    public void Abandon_WhenAnotherPersonOrVmAsks_ShouldKeepTheSession(string user, string datacenter, int vmId)
    {
        var store = Store();
        var id = store.Add(Session());

        Assert.Multiple(() =>
        {
            Assert.That(store.Abandon(id, datacenter, vmId, user), Is.False);
            Assert.That(store.Take(id, "alice"), Is.Not.Null, "la session de son propriétaire est encore là");
        });
    }

    [Test]
    public void Abandon_WhenTheSessionIsUnknown_ShouldDoNothing() =>
        Assert.That(Store().Abandon("inconnue", "dc1", 100, "alice"), Is.False);

    private static DockerSessionStore Store() => new(TimeProvider.System, Substitute.For<ISettingsService>());

    private static DockerSession Session() => new("dc1", 100, "alice", new DockerCommand(DockerVerb.Check, "x"), "vm");
}
