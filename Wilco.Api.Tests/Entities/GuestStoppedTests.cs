using Entities.Models;

namespace Wilco.Api.Tests.Entities;

/// <summary>A single rule: a paused VM keeps its memory, one that Proxmox no longer knows may run: neither is stopped (cluster shutdown, maintenance, deletion).</summary>
[TestFixture]
public sealed class GuestStoppedTests
{
    [TestCase("stopped", true)]
    [TestCase("running", false)]
    [TestCase("paused", false)]
    [TestCase("unknown", false)]
    public void IsStopped_ShouldNeverCountAVmThatMayRun(string status, bool stopped) =>
        Assert.That(new GuestSummary { DatacenterId = "dc", DatacenterName = "DC", Status = status }.IsStopped, Is.EqualTo(stopped));
}
