namespace Wilco.Api.Tests.Services;

/// <summary>
///     A bulk action or a maintenance pushes several "inventory changed" in a row: a datacenter's page reread everything
///     (summary, nodes, maintenance, health, tasks) at each push, without waiting. The three datacenter pages group these pushes
///     into a single reread (delay from Settings), and release the wait on closing.
/// </summary>
[TestFixture]
public sealed class InventoryPushDebounceTests
{
    [TestCase("DatacentersPage.razor")]
    [TestCase("DatacenterDetail.razor")]
    [TestCase("NodeDetail.razor")]
    public void OnInventoryChanged_WhenSeveralPushesArrive_ShouldReloadOnceAfterTheDebounce(string page)
    {
        var source = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Datacenters", page));
        var start = source.IndexOf("private void OnInventoryChanged(string datacenterId)", StringComparison.Ordinal);
        Assert.That(start, Is.GreaterThan(0));
        var handler = source.Substring(start, Math.Min(600, source.Length - start));

        Assert.That(handler, Does.Contain("_Debounce.Renew()").And.Contain("_Settings.DebounceAsync(token)"), "poussées regroupées");
        Assert.That(handler, Does.Contain("if (!t.IsCanceled)"), "une poussée plus récente annule la relecture en attente");
        Assert.That(source[source.IndexOf("public void Dispose()", StringComparison.Ordinal)..], Does.Contain("_Debounce.Dispose();"));
    }
}
