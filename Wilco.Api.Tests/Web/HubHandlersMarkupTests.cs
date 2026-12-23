using System.Text.RegularExpressions;

using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Real-time events (hub thread) and timers (timer thread): the collections of a page are only touched on the render
///     thread, and a page that has been left no longer creates a timer nor reads anything again on the next tick.
/// </summary>
[TestFixture]
public sealed partial class HubHandlersMarkupTests
{
    [TestCase("Clients/ClientDetail.razor.cs", "OnTaskUpdated", "_Launched")]
    [TestCase("Ceph/CephPage.razor.cs", "OnTaskUpdated", "_FlagTasks")]
    [TestCase("Ceph/CephPage.razor.cs", "OnJobUpdated", "_OsdJobs")]
    [TestCase("Datacenters/DatacenterDetail.razor", "OnJobUpdated", "_FollowedPhases")]
    [TestCase("Datacenters/DatacenterCard.razor", "OnJobUpdated", "_FollowedPhases")]
    public void HubHandler_WhenItTouchesAPageSet_ShouldDoItOnTheRenderer(string file, string handler, string field)
    {
        var body = Handler(Source(file), handler);
        var invoke = body.IndexOf("InvokeAsync(", StringComparison.Ordinal);

        Assert.Multiple(() =>
        {
            Assert.That(body, Is.Not.Empty, $"{handler} introuvable");
            Assert.That(invoke, Is.GreaterThan(-1));
            Assert.That(body.IndexOf(field, StringComparison.Ordinal), Is.GreaterThan(invoke), $"{field} lu ou écrit hors du fil de rendu");
        });
    }

    [TestCase("Datacenters/DatacenterDetail.razor")]
    [TestCase("Datacenters/DatacenterCard.razor")]
    public void OnJobUpdated_WhenAJobEnds_ShouldForgetItsPhase(string file) =>
        Assert.That(Handler(Source(file), "OnJobUpdated"), Does.Contain("_FollowedPhases.Remove(job.Id);"), "le dictionnaire grandissait à chaque job vu");

    [Test]
    public void OnTaskUpdated_WhenAClientTaskEmitsManyUpdates_ShouldReadTheLockOnce() =>
        Assert.That(Handler(Source("Clients/ClientDetail.razor.cs"), "OnTaskUpdated"), Does.Contain("_LockDebounce.Renew()").And.Contain("DebounceAsync"),
            "une lecture du verrou par mise à jour de la tâche");

    [TestCase("Clients/ClientDetail.razor.cs")]
    [TestCase("Datacenters/NodeDetail.razor")]
    [TestCase("Datacenters/DatacenterDetail.razor")]
    [TestCase("Datacenters/DatacentersPage.razor")]
    [TestCase("Arming/TokenArmingRequestPage.razor")]
    [TestCase("Clients/ClientArmingStatus.razor")]
    [TestCase("Clients/ClientRunFollower.cs")]
    public void Timer_WhenThePageIsLeft_ShouldNeitherStartNorTick(string file)
    {
        var source = Source(file);
        var timers = TimerLine().Matches(source);

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("_Disposed = true;"), "Dispose marque la page quittée");
            Assert.That(timers, Is.Not.Empty);
            foreach (Match timer in timers)
                Assert.That(timer.Value, Does.Contain("_ = _Disposed ? Task.CompletedTask : InvokeAsync("), "un tic après la sortie ne relit rien");
        });
    }

    [Test]
    public void ClientArmingStatus_WhenTheDatacenterIsNotProduction_ShouldStartNoTimer()
    {
        var source = Source("Clients/ClientArmingStatus.razor");

        Assert.That(source, Does.Match(@"if \(Datacenter is \{ Protection: DatacenterProtection\.Production \} && !_Disposed\)\r?\n\s+_ExpiryTimer \?\?= new Timer\("));
    }

    private static string Source(string file) =>
        File.ReadAllText(Path.Combine([DemoCompose.Root, "Wilco.Web", "Pages", .. file.Split('/')])).Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string Handler(string source, string name)
    {
        var start = source.IndexOf($"private void {name}(", StringComparison.Ordinal);
        if (start < 0)
            return "";
        var end = source.IndexOf("\n    }\n", start, StringComparison.Ordinal);
        return end < 0 ? "" : source[start..end];
    }

    [GeneratedRegex(@"new Timer\([^\n]*")]
    private static partial Regex TimerLine();
}
