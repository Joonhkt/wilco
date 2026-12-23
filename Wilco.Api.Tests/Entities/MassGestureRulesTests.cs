using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>One mass action at a time per cluster (pure core): actions counted, datacenter, finished job, refusal that names the ongoing action.</summary>
[TestFixture]
[SetCulture("fr-FR")]
[SetUICulture("fr-FR")]
public sealed class MassGestureRulesTests
{
    private static JobDto Job(string tool, string dc = "paris", JobState state = JobState.Running, int minutes = 0) => new()
    {
        Id = $"{tool}-{minutes}", Tool = tool, Title = $"Job {tool}", DatacenterId = dc, DatacenterName = "Paris DC1", RequestedBy = "demo", State = state,
        StartedAt = new DateTimeOffset(2026, 10, 23, 0, minutes, 0, TimeSpan.Zero)
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Running_WhenAMassGestureRunsOnTheCluster_ShouldReturnIt", Running_WhenAMassGestureRunsOnTheCluster_ShouldReturnIt),
            ("Refusal_ShouldNameTheRunningGestureAndTheRule", Refusal_ShouldNameTheRunningGestureAndTheRule),
            ("Running_WhenSeveralRun_ShouldReturnTheOldest", Running_WhenSeveralRun_ShouldReturnTheOldest),
            ("Running_WhenTheJobIsNotAMassGesture_ShouldReturnNull (ToolIds.Onboot)", () => Running_WhenTheJobIsNotAMassGesture_ShouldReturnNull(ToolIds.Onboot)),
            ("Running_WhenTheJobIsNotAMassGesture_ShouldReturnNull (ToolIds.DiskMove)", () => Running_WhenTheJobIsNotAMassGesture_ShouldReturnNull(ToolIds.DiskMove)),
            ("Running_WhenTheJobIsNotAMassGesture_ShouldReturnNull (ToolIds.BulkSnapshot)", () => Running_WhenTheJobIsNotAMassGesture_ShouldReturnNull(ToolIds.BulkSnapshot)),
            ("Running_WhenTheJobIsNotAMassGesture_ShouldReturnNull (ToolIds.GuestPackages)", () => Running_WhenTheJobIsNotAMassGesture_ShouldReturnNull(ToolIds.GuestPackages)));

        void Running_WhenAMassGestureRunsOnTheCluster_ShouldReturnIt()
        {
            string[] table =
            [
                ToolIds.Maintenance,
                ToolIds.Evacuate,
                ToolIds.ReturnGuests,
                ToolIds.Rebalance,
                ToolIds.Migration, // bulk migration from the Inventory
                ToolIds.ClusterPower,
                ToolIds.NodeAdd,
                ToolIds.NodeRemove,
            ];
            var fautes = new List<string>();
            foreach (var tool in table)
                try { Running_WhenAMassGestureRunsOnTheCluster_ShouldReturnItCas(tool); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"{tool} : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Refusal_ShouldNameTheRunningGestureAndTheRule()
        {
            var running = Job(ToolIds.Maintenance) with { Title = "Maintenance de pve-node-01 : évacuer, mettre à jour" };

            Assert.That(MassGestureRules.Refusal(running),
                Does.StartWith("« Maintenance de pve-node-01 : évacuer, mettre à jour » en cours sur ce cluster : un geste de masse à la fois"));
        }

        void Running_WhenSeveralRun_ShouldReturnTheOldest()
        {
            JobDto[] jobs = [Job(ToolIds.Rebalance, minutes: 9), Job(ToolIds.Maintenance, minutes: 2), Job(ToolIds.Evacuate, minutes: 5)];

            Assert.That(MassGestureRules.Running(jobs, "paris")?.Tool, Is.EqualTo(ToolIds.Maintenance));
        }

        void Running_WhenTheJobIsNotAMassGesture_ShouldReturnNull(string tool) =>
            Assert.That(MassGestureRules.Running([Job(tool)], "paris"), Is.Null);
    }

    private static void Running_WhenAMassGestureRunsOnTheCluster_ShouldReturnItCas(string tool)
    {
        Assert.Multiple(() =>
        {
            Assert.That(MassGestureRules.Running([Job(tool)], "paris")?.Tool, Is.EqualTo(tool));
            Assert.That(MassGestureRules.Running([Job(tool, state: JobState.Waiting)], "paris"), Is.Not.Null, "suspendu");
            Assert.That(MassGestureRules.Running([Job(tool, state: JobState.Ok)], "paris"), Is.Null, "fini");
            Assert.That(MassGestureRules.Running([Job(tool, dc: "lyon")], "paris"), Is.Null, "autre datacenter");
        });
    }

    [Test]
    public void RemovalRunning_WhenANodeRemovalRunsOnTheDatacenter_ShouldReturnIt()
    {
        Assert.Multiple(() =>
        {
            Assert.That(MassGestureRules.RemovalRunning([Job(ToolIds.NodeRemove)], "paris"), Is.Not.Null);
            Assert.That(MassGestureRules.RemovalRunning([Job(ToolIds.NodeRemove, state: JobState.Ok)], "paris"), Is.Null);
            Assert.That(MassGestureRules.RemovalRunning([Job(ToolIds.NodeRemove, dc: "lyon")], "paris"), Is.Null);
            Assert.That(MassGestureRules.RemovalRunning([Job(ToolIds.Maintenance)], "paris"), Is.Null);
        });
    }
}
