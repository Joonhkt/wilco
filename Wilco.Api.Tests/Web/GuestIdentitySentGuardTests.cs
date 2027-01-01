using Entities.Models;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>Grouped actions: the displayed name goes with each VM (windows, MCP, Lab), the API refuses without it (identity required).</summary>
[TestFixture]
public sealed class GuestIdentitySentGuardTests
{
    private static string Source(params string[] path) => RepositoryFiles.ReadSource(Path.Combine([RepositoryFiles.RepositoryRoot(), .. path])).ReplaceLineEndings("\n");

    [TestCase("Wilco.Web", "Pages", "Vms", "BulkMigrationDialog.razor")]
    [TestCase("Wilco.Web", "Pages", "Datacenters", "NodeGuestsPickDialog.razor")]
    [TestCase("Wilco.Web", "Pages", "Vms", "SnapshotLastDialog.razor")]
    [TestCase("Wilco.Web", "Pages", "Vms", "RelocationDialog.razor")]
    [TestCase("Wilco.Web", "Pages", "Jobs", "JobPage.razor")]
    [TestCase("Wilco.Web", "Shared", "Components", "Proxmox", "GuestPackagesJobSummary.razor")]
    [TestCase("Wilco.Api", "Mcp", "Tools", "SMasseMcpTools.cs")]
    public void GuestTargets_WhenBuiltForABulkGesture_ShouldCarryTheShownName(params string[] path)
    {
        var source = Source(path);
        var unnamed = source.Split('\n').Where(l => l.Contains("new GuestTarget {", StringComparison.Ordinal) && !l.Contains("Name =", StringComparison.Ordinal)).ToList();
        // A reopened window or a requested list (read again and named afterwards) does not start the action itself.
        Assert.That(unnamed.Where(l => !l.Contains("OpenToResumeAsync", StringComparison.Ordinal) && !l.Contains("requested =", StringComparison.Ordinal)), Is.Empty);
    }

    [Test]
    public void LaboDelete_WhenStopping_ShouldCheckTheIdentityFirst()
    {
        var source = Source("Wilco.Api", "Services", "LaboService.cs");
        var stop = source[source.IndexOf("async Task<string?> StopAsync(LaboVmRow vm", StringComparison.Ordinal)..];
        Assert.That(stop[..stop.IndexOf("StopBeforeDeletionAsync", StringComparison.Ordinal)], Does.Contain("EnsureSameGuestAsync"));
        Assert.That(source, Does.Contain("F(Messages.Labo_Step_Stop, vm.Name), token => StopAsync(vm, token)"));
    }

    [Test]
    public void RequireShown_WhenATargetHasNoName_ShouldRefuse()
    {
        var ex = Assert.Throws<ApiException>(() => GuestOperationsService.RequireShown([new GuestTarget { DatacenterId = "dc", VmId = 120, Name = "web01" }, new GuestTarget { DatacenterId = "dc", VmId = 121 }]));
        Assert.That(ex!.StatusCode, Is.EqualTo(400));
    }

    [Test]
    public void RequireShown_WhenEveryTargetHasItsName_ShouldPass() =>
        Assert.DoesNotThrow(() => GuestOperationsService.RequireShown([new GuestTarget { DatacenterId = "dc", VmId = 120, Name = "web01" }]));
}
