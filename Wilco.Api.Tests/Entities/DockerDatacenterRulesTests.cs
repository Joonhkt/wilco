using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Docker per datacenter: one tab per datacenter, content of a tab, "hosts" tile, last reading of an unreadable host.</summary>
[TestFixture]
public sealed class DockerDatacenterRulesTests
{
    private static readonly DatacenterRef _Paris = new("paris", "Paris DC1", DatacenterProtection.Production);
    private static readonly DatacenterRef _Metz = new("metz", "Metz", DatacenterProtection.Production);

    private static DockerHostDto Host(string datacenter, string name) => new()
    {
        DatacenterId = datacenter, DatacenterName = name, VmId = 101, VmName = "ci-runner-02", Address = "10.0.100.20", User = "wilco", StacksDir = "/opt/stacks"
    };

    private static DockerHostReadDto Read(DateTimeOffset at, string? error = null, int containers = 0) => new()
    {
        DatacenterId = "paris", VmId = 101, ReadAt = at, Error = error,
        Containers = [.. Enumerable.Range(1, containers).Select(i => new DockerContainerDto { Id = $"c{i}", Name = $"c{i}" })]
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("WithLast_WhenAReadFails_ShouldKeepTheLastSuccessfulRead", WithLast_WhenAReadFails_ShouldKeepTheLastSuccessfulRead),
            ("IsStopped_WhenTheHostVmIsStopped_ShouldNotBeAFailure", IsStopped_WhenTheHostVmIsStopped_ShouldNotBeAFailure),
            ("Body_WhenATabHasNoHost_ShouldShowCandidatesOrTheEmptyScreen", Body_WhenATabHasNoHost_ShouldShowCandidatesOrTheEmptyScreen),
            ("HostsTile_WhenAHostFails_ShouldCountTheFailedHostsInRed", HostsTile_WhenAHostFails_ShouldCountTheFailedHostsInRed),
            ("Tabs_WhenADatacenterHasNoDocker_ShouldStillHaveItsTabSortedByName", Tabs_WhenADatacenterHasNoDocker_ShouldStillHaveItsTabSortedByName),
            ("Tabs_WhenAHostIsInADatacenterOutOfTheList_ShouldAddItOnce", Tabs_WhenAHostIsInADatacenterOutOfTheList_ShouldAddItOnce));

        void IsStopped_WhenTheHostVmIsStopped_ShouldNotBeAFailure()
        {
            var at = new DateTimeOffset(2026, 11, 13, 1, 0, 0, TimeSpan.Zero);
            var stopped = Read(at, "VM arrêtée") with { Stopped = true };
            Assert.Multiple(() =>
            {
                Assert.That(DockerDatacenterRules.IsStopped(new GuestSummary { DatacenterId = "paris", DatacenterName = "Paris", Status = "stopped" }), Is.True);
                Assert.That(DockerDatacenterRules.IsStopped(new GuestSummary { DatacenterId = "paris", DatacenterName = "Paris", Status = "running" }), Is.False);
                Assert.That(DockerDatacenterRules.IsStopped(new GuestSummary { DatacenterId = "paris", DatacenterName = "Paris", Status = "unknown" }), Is.False, "état inconnu : on tente la lecture");
                Assert.That(DockerDatacenterRules.IsFailure(stopped), Is.False, "VM arrêtée : pas « hôte en échec »");
                Assert.That(DockerDatacenterRules.IsFailure(Read(at, "Clé SSH refusée")), Is.True);
                Assert.That(DockerDatacenterRules.IsFailure(Read(at)), Is.False);
                Assert.That(DockerDatacenterRules.IsFailure(null), Is.False);
            });
        }

        void WithLast_WhenAReadFails_ShouldKeepTheLastSuccessfulRead()
        {
            var at = new DateTimeOffset(2026, 10, 23, 15, 2, 0, TimeSpan.Zero);
            var good = Read(at, containers: 5);
            var failed = DockerDatacenterRules.WithLast(Read(at.AddMinutes(10), "Clé SSH refusée"), good);
            var again = DockerDatacenterRules.WithLast(Read(at.AddMinutes(20), "Clé SSH refusée"), failed);

            Assert.Multiple(() =>
            {
                Assert.That(failed.Last?.ReadAt, Is.EqualTo(at));
                Assert.That(again.Last?.ReadAt, Is.EqualTo(at), "deux échecs de suite : toujours la dernière réussie");
                Assert.That(DockerDatacenterRules.Shown(again)?.Containers, Has.Count.EqualTo(5));
                Assert.That(DockerDatacenterRules.IsStale(again), Is.True);
                Assert.That(DockerDatacenterRules.WithLast(Read(at, containers: 2), failed).Last, Is.Null, "lecture réussie : rien de gardé");
                Assert.That(DockerDatacenterRules.Shown(DockerDatacenterRules.WithLast(Read(at, "refus"), null)), Is.Null, "jamais lu : rien à montrer");
            });
        }

        void Body_WhenATabHasNoHost_ShouldShowCandidatesOrTheEmptyScreen()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DockerDatacenterRules.Body(1, 3), Is.EqualTo(DockerTabBody.List));
                Assert.That(DockerDatacenterRules.Body(0, 2), Is.EqualTo(DockerTabBody.Candidates));
                Assert.That(DockerDatacenterRules.Body(0, 0), Is.EqualTo(DockerTabBody.Empty));
            });
        }

        void HostsTile_WhenAHostFails_ShouldCountTheFailedHostsInRed()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DockerDatacenterRules.HostsTile(3, 0), Is.EqualTo((3, false)));
                Assert.That(DockerDatacenterRules.HostsTile(3, 1), Is.EqualTo((1, true)));
            });
        }

        void Tabs_WhenADatacenterHasNoDocker_ShouldStillHaveItsTabSortedByName()
        {
            var tabs = DockerDatacenterRules.Tabs([_Paris, _Metz], [Host("paris", "Paris DC1")]);

            Assert.That(tabs.Select(t => t.Name), Is.EqualTo(new[] { "Metz", "Paris DC1" }));
        }

        void Tabs_WhenAHostIsInADatacenterOutOfTheList_ShouldAddItOnce()
        {
            var tabs = DockerDatacenterRules.Tabs([_Metz], [Host("lyon", "Lyon Lab"), Host("lyon", "Lyon Lab")]);

            Assert.That(tabs.Select(t => t.Id), Is.EqualTo(new[] { "lyon", "metz" }));
        }
    }
}
