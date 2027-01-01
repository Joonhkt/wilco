using Entities.Models;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Checks kept in memory: a reading that ends after the page was deleted brings nothing back.</summary>
[TestFixture]
public sealed class ClientChecksStoreTests
{
    [Test]
    public void Set_WhenTheClientWasForgottenDuringTheReading_ShouldKeepNothingOfIt()
    {
        var store = new ClientChecksStore();
        var before = store.Generation("acme");
        store.Forget("acme");

        store.Set(new ClientChecksDto { Code = "acme" }, facts: new ClientEnvironmentFacts(null, "Ada", "1.0"), generation: before);
        var late = (store.Get("acme"), store.Environment("acme").Contact);
        store.Set(new ClientChecksDto { Code = "acme" }, facts: new ClientEnvironmentFacts(null, "Grace", "2.0"), generation: store.Generation("acme"));

        Assert.Multiple(() =>
        {
            Assert.That(late, Is.EqualTo(((ClientChecksDto?)null, (string?)null)));
            Assert.That(store.Get("acme"), Is.Not.Null, "page created again under the same code");
            Assert.That(store.Environment("acme").Contact, Is.EqualTo("Grace"));
        });
    }
}
