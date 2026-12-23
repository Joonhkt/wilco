using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Page of a stack: summed figures, facts, short list of containers, side-by-side list of stacks.</summary>
[TestFixture]
public sealed class DockerStackSheetRulesTests
{
    private static DockerHostDto Host(int vmId, string vm) => new()
    {
        DatacenterId = "lab", DatacenterName = "Labo", VmId = vmId, VmName = vm, Address = "172.21.3.20", User = "wilco", StacksDir = "/opt/stacks"
    };

    private static DockerContainerDto Container(string name, string state = "running", double? cpu = null, long? mem = null, string image = "",
        params int[] hostPorts) => new()
    {
        Id = name, Name = name, State = state, CpuPercent = cpu, MemoryBytes = mem, Image = image, Stack = "web",
        Ports = [.. hostPorts.Select(p => new DockerPortDto { HostPort = p, ContainerPort = 80 })]
    };

    private static DockerHostReadDto Read(int vmId, params string[] stacks) => new()
    {
        DatacenterId = "lab", VmId = vmId, Stacks = [.. stacks.Select(s => new DockerStackDto { Name = s, Running = 1, Total = 2, State = DockerStackState.Partial })]
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Sum_WhenSomeContainersAreStopped_ShouldAddOnlyTheRunningOnesAndCountEachHostPortOnce", Sum_WhenSomeContainersAreStopped_ShouldAddOnlyTheRunningOnesAndCountEachHostPortOnce),
            ("Sum_WhenNothingWasMeasured_ShouldGiveNoFigure", Sum_WhenNothingWasMeasured_ShouldGiveNoFigure),
            ("Facts_WhenImagesRepeat_ShouldListEachOnceAndTellAnUpdateFromTheRegistry", Facts_WhenImagesRepeat_ShouldListEachOnceAndTellAnUpdateFromTheRegistry),
            ("Short_WhenMoreThanTheMax_ShouldShowStoppedFirstAndCountTheRest", Short_WhenMoreThanTheMax_ShouldShowStoppedFirstAndCountTheRest),
            ("Side_WhenSeveralHosts_ShouldPutTheOpenHostFirstAndMarkTheOpenStack", Side_WhenSeveralHosts_ShouldPutTheOpenHostFirstAndMarkTheOpenStack),
            ("Side_WhenSearching_ShouldKeepMatchingStacksOrAllStacksOfAMatchingHost", Side_WhenSearching_ShouldKeepMatchingStacksOrAllStacksOfAMatchingHost),
            ("Side_WhenAHostCannotBeRead_ShouldShowItsLastGoodRead", Side_WhenAHostCannotBeRead_ShouldShowItsLastGoodRead));

        void Sum_WhenSomeContainersAreStopped_ShouldAddOnlyTheRunningOnesAndCountEachHostPortOnce()
        {
            var totals = DockerStackSheetRules.Sum([
                Container("app", cpu: 12.5, mem: 300, hostPorts: [8080]),
                Container("db", cpu: 2.5, mem: 700, hostPorts: [8080, 5432]),
                Container("old", "exited", cpu: 50, mem: 999, hostPorts: [9000])
            ]);
            Assert.That(totals, Is.EqualTo(new DockerStackTotals(2, 3, 15, 1000, 3)));
        }

        void Sum_WhenNothingWasMeasured_ShouldGiveNoFigure()
        {
            var totals = DockerStackSheetRules.Sum([Container("app"), Container("old", "exited", cpu: 3, mem: 10)]);
            Assert.Multiple(() =>
            {
                Assert.That(totals.CpuPercent, Is.Null);
                Assert.That(totals.MemoryBytes, Is.Null);
                Assert.That(totals.Running, Is.EqualTo(1));
            });
        }

        void Facts_WhenImagesRepeat_ShouldListEachOnceAndTellAnUpdateFromTheRegistry()
        {
            var old = new DateTimeOffset(2026, 10, 1, 8, 0, 0, TimeSpan.Zero);
            var recent = old.AddDays(20);
            DockerContainerDto[] containers =
            [
                Container("b", image: "redis:7", hostPorts: [6379]) with { CreatedAt = recent, ImageCreatedAt = old },
                Container("a", image: "nginx:1.27", hostPorts: [80]) with { CreatedAt = old, ImageCreatedAt = recent },
                Container("c", image: "redis:7")
            ];
            var facts = DockerStackSheetRules.Facts("web", containers, ["web"]);
            Assert.Multiple(() =>
            {
                Assert.That(facts.Images, Is.EqualTo(new[] { "nginx:1.27", "redis:7" }));
                Assert.That(facts.Ports.Select(p => p.HostPort), Is.EqualTo(new int?[] { 80, 6379 }));
                Assert.That(facts.UpdateAvailable, Is.True);
                Assert.That(facts.CreatedAt, Is.EqualTo(old));
                Assert.That(facts.ImagesBuiltAt, Is.EqualTo(recent));
                Assert.That(DockerStackSheetRules.Facts("api", containers, ["web"]).UpdateAvailable, Is.False);
            });
        }

        void Short_WhenMoreThanTheMax_ShouldShowStoppedFirstAndCountTheRest()
        {
            var (shown, more) = DockerStackSheetRules.Short([Container("c"), Container("a"), Container("z", "exited"), Container("b")], 3);
            Assert.Multiple(() =>
            {
                Assert.That(shown.Select(c => c.Name), Is.EqualTo(new[] { "z", "a", "b" }));
                Assert.That(more, Is.EqualTo(1));
            });
        }

        void Side_WhenSeveralHosts_ShouldPutTheOpenHostFirstAndMarkTheOpenStack()
        {
            var side = DockerStackSheetRules.Side("lab", 102, "web", [(Host(101, "alpha"), Read(101, "web")), (Host(102, "zulu"), Read(102, "web", "api")), (Host(103, "beta"), null)], null);
            Assert.Multiple(() =>
            {
                Assert.That(side.Select(g => g.HostName), Is.EqualTo(new[] { "zulu", "alpha" }), "hôte ouvert d'abord, hôte jamais lu sans ligne");
                Assert.That(side[0].Stacks.Select(s => s.Name), Is.EqualTo(new[] { "api", "web" }));
                Assert.That(side.SelectMany(g => g.Stacks).Where(s => s.Current).Select(s => (s.VmId, s.Name)), Is.EqualTo(new[] { (102, "web") }), "même nom sur un autre hôte : pas marqué");
            });
        }

        void Side_WhenSearching_ShouldKeepMatchingStacksOrAllStacksOfAMatchingHost()
        {
            (DockerHostDto, DockerHostReadDto?)[] hosts = [(Host(101, "alpha"), Read(101, "web", "api")), (Host(102, "zulu"), Read(102, "monitoring", "Weblate"))];
            Assert.Multiple(() =>
            {
                Assert.That(DockerStackSheetRules.Side("lab", 101, "web", hosts, " WEB ").SelectMany(g => g.Stacks).Select(s => s.Name), Is.EqualTo(new[] { "web", "Weblate" }));
                Assert.That(DockerStackSheetRules.Side("lab", 101, "web", hosts, "zul").SelectMany(g => g.Stacks).Select(s => s.Name), Is.EqualTo(new[] { "Weblate", "monitoring" }.Order(StringComparer.Ordinal)));
                Assert.That(DockerStackSheetRules.Side("lab", 101, "web", hosts, "rien"), Is.Empty);
            });
        }

        void Side_WhenAHostCannotBeRead_ShouldShowItsLastGoodRead()
        {
            var failed = new DockerHostReadDto { DatacenterId = "lab", VmId = 101, Error = "ssh: timeout", Last = Read(101, "web") };
            var side = DockerStackSheetRules.Side("lab", 101, "web", [(Host(101, "alpha"), failed)], null);
            Assert.That(side.Single().Stacks.Single().Name, Is.EqualTo("web"));
        }
    }
}
