using Entities.Models;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Store of package updates: kept job reports, queue of the latest jobs.</summary>
[TestFixture]
public sealed class GuestPackageStoreTests
{
    [Test]
    public void DeuxAjoutsSimultanesNeDoublentPasLaFile()
    {
        var store = new GuestPackageStore();
        const int jobs = 450;
        // Each job is saved at the same time by several VMs: a duplicate in the queue would push recent jobs out too early.
        Parallel.For(0, jobs, new ParallelOptions { MaxDegreeOfParallelism = 8 }, job =>
        {
            using var gate = new Barrier(8);
            Parallel.For(0, 8, new ParallelOptions { MaxDegreeOfParallelism = 8 }, vm =>
            {
                gate.SignalAndWait(TimeSpan.FromSeconds(5));
                store.RecordOutcome($"job-{job}", new GuestPackagesOutcomeDto { DatacenterId = "dc1", VmId = 100 + vm, Name = $"vm-{vm}" });
            });
        });

        var missing = Enumerable.Range(0, jobs).Count(job => store.Outcomes($"job-{job}").Count != 8);
        Assert.That(missing, Is.Zero, "tous les jobs récents gardent leurs 8 bilans");
    }
}
