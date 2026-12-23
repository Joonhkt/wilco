using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Single inventory: Docker filed under its host VM, type pills, search by image or stack, mixed selection.</summary>
[TestFixture]
public sealed class InventoryDockerRulesTests
{
    private static readonly DockerHostDto _Docker1 = Host("lab", 220, "docker-demo1");
    private static readonly DockerHostDto _Prod = Host("prod", 220, "prod-docker");
    private static readonly IReadOnlySet<string> _Any = new HashSet<string>();

    private static DockerHostDto Host(string datacenter, int vmId, string vm) => new()
    {
        DatacenterId = datacenter, DatacenterName = datacenter, VmId = vmId, VmName = vm, Address = "172.21.9.220", User = "wilco", StacksDir = "/opt/stacks"
    };

    private static DockerRow Row(DockerHostDto host, string name, string state = "running", string image = "", string? stack = null) =>
        new(host, new DockerContainerDto { Id = name, Name = name, State = state, Image = image, Stack = stack }, null);

    private static GuestSummary Guest(int vmId, string status = "running", GuestType type = GuestType.Qemu) =>
        new() { DatacenterId = "lab", DatacenterName = "Labo", VmId = vmId, Name = $"vm-{vmId}", Node = "pve1", Status = status, Type = type };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("KeepsGuest_WhenTypesAreChecked_ShouldKeepOnlyCheckedOnes", KeepsGuest_WhenTypesAreChecked_ShouldKeepOnlyCheckedOnes),
            ("Shown_WhenSearchFindsImageOrStack_ShouldKeepOnlyMatchingContainers", Shown_WhenSearchFindsImageOrStack_ShouldKeepOnlyMatchingContainers),
            ("IsAllowed_WhenVmRunsAndContainerIsStopped_ShouldAllowStartForTheContainer", IsAllowed_WhenVmRunsAndContainerIsStopped_ShouldAllowStartForTheContainer),
            ("Noun_WhenSelectionIsMixed_ShouldSplitVmAndDocker", Noun_WhenSelectionIsMixed_ShouldSplitVmAndDocker),
            ("ByVm_WhenSameVmIdInTwoDatacenters_ShouldKeepThemApartAndSortByName", ByVm_WhenSameVmIdInTwoDatacenters_ShouldKeepThemApartAndSortByName),
            ("Count_WhenHostIsShownForItsContainersOnly_ShouldCountContainersButNotTheHost", Count_WhenHostIsShownForItsContainersOnly_ShouldCountContainersButNotTheHost),
            ("""FoundBySearch_WhenSearchFindsAContainerOrOnlyTheHost_ShouldUnfoldOnlyForAContainer ("ghcr.io", true)""", () => FoundBySearch_WhenSearchFindsAContainerOrOnlyTheHost_ShouldUnfoldOnlyForAContainer("ghcr.io", true)),
            ("""FoundBySearch_WhenSearchFindsAContainerOrOnlyTheHost_ShouldUnfoldOnlyForAContainer ("monitoring", true)""", () => FoundBySearch_WhenSearchFindsAContainerOrOnlyTheHost_ShouldUnfoldOnlyForAContainer("monitoring", true)),
            ("""FoundBySearch_WhenSearchFindsAContainerOrOnlyTheHost_ShouldUnfoldOnlyForAContainer ("docker-demo1", false)""", () => FoundBySearch_WhenSearchFindsAContainerOrOnlyTheHost_ShouldUnfoldOnlyForAContainer("docker-demo1", false)),
            ("""FoundBySearch_WhenSearchFindsAContainerOrOnlyTheHost_ShouldUnfoldOnlyForAContainer ("", false)""", () => FoundBySearch_WhenSearchFindsAContainerOrOnlyTheHost_ShouldUnfoldOnlyForAContainer("", false)),
            ("""FoundBySearch_WhenSearchFindsAContainerOrOnlyTheHost_ShouldUnfoldOnlyForAContainer ("  ", false)""", () => FoundBySearch_WhenSearchFindsAContainerOrOnlyTheHost_ShouldUnfoldOnlyForAContainer("  ", false)),
            ("Shown_WhenStatusFilterIsStopped_ShouldKeepStoppedContainersOnly", Shown_WhenStatusFilterIsStopped_ShouldKeepStoppedContainersOnly),
            ("Shown_WhenAnHaFilterIsSet_ShouldShowNoContainer", Shown_WhenAnHaFilterIsSet_ShouldShowNoContainer),
            ("""Status_WhenDockerState_ShouldMapToInventoryStatus ("running", InventoryFigures.Running)""", () => Status_WhenDockerState_ShouldMapToInventoryStatus("running", InventoryFigures.Running)),
            ("""Status_WhenDockerState_ShouldMapToInventoryStatus ("paused", InventoryFigures.Paused)""", () => Status_WhenDockerState_ShouldMapToInventoryStatus("paused", InventoryFigures.Paused)),
            ("""Status_WhenDockerState_ShouldMapToInventoryStatus ("exited", InventoryFigures.Stopped)""", () => Status_WhenDockerState_ShouldMapToInventoryStatus("exited", InventoryFigures.Stopped)),
            ("""Status_WhenDockerState_ShouldMapToInventoryStatus ("created", InventoryFigures.Stopped)""", () => Status_WhenDockerState_ShouldMapToInventoryStatus("created", InventoryFigures.Stopped)),
            ("""Shown_WhenDockerUnchecked_ShouldHideContainers ("vm")""", () => Shown_WhenDockerUnchecked_ShouldHideContainers("vm")),
            ("""Shown_WhenDockerUnchecked_ShouldHideContainers ("modeles,vm,lxc")""", () => Shown_WhenDockerUnchecked_ShouldHideContainers("modeles,vm,lxc")),
            ("FoundBySearch_WhenNoContainerShown_ShouldNotUnfold", FoundBySearch_WhenNoContainerShown_ShouldNotUnfold),
            ("Shown_WhenSearchFindsTheHost_ShouldKeepAllItsContainers", Shown_WhenSearchFindsTheHost_ShouldKeepAllItsContainers),
            ("DockerActionOf_WhenPowerButton_ShouldGiveTheDockerAction (PowerAction.Start, DockerAction.Start)", () => DockerActionOf_WhenPowerButton_ShouldGiveTheDockerAction(PowerAction.Start, DockerAction.Start)),
            ("DockerActionOf_WhenPowerButton_ShouldGiveTheDockerAction (PowerAction.Shutdown, DockerAction.Stop)", () => DockerActionOf_WhenPowerButton_ShouldGiveTheDockerAction(PowerAction.Shutdown, DockerAction.Stop)),
            ("DockerActionOf_WhenPowerButton_ShouldGiveTheDockerAction (PowerAction.Stop, DockerAction.Kill)", () => DockerActionOf_WhenPowerButton_ShouldGiveTheDockerAction(PowerAction.Stop, DockerAction.Kill)),
            ("DockerActionOf_WhenPowerButton_ShouldGiveTheDockerAction (PowerAction.Reboot, DockerAction.Restart)", () => DockerActionOf_WhenPowerButton_ShouldGiveTheDockerAction(PowerAction.Reboot, DockerAction.Restart)),
            ("DockerActionOf_WhenPowerButton_ShouldGiveTheDockerAction (PowerAction.Reset, DockerAction.ForceRestart)", () => DockerActionOf_WhenPowerButton_ShouldGiveTheDockerAction(PowerAction.Reset, DockerAction.ForceRestart)));

        void KeepsGuest_WhenTypesAreChecked_ShouldKeepOnlyCheckedOnes()
        {
            var fautes = new List<string>();
            foreach (var (types, type, template, expected) in KeepsGuest_WhenTypesAreChecked_ShouldKeepOnlyCheckedOnesCases)
            {
                try { Check(types, type, template, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({types}, {type}, {template}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string types, GuestType type, bool template, bool expected)
            {
                Assert.That(InventoryDockerRules.KeepsGuest(InventoryTypes.Parse(types), type, template), Is.EqualTo(expected));
            }
        }

        void Shown_WhenSearchFindsImageOrStack_ShouldKeepOnlyMatchingContainers()
        {
            IReadOnlyList<DockerRow> rows =
                [Row(_Docker1, "grafana", image: "grafana/grafana:11.2", stack: "monitoring"), Row(_Docker1, "api", image: "ghcr.io/wilco/api:2.3", stack: "app")];

            Assert.Multiple(() =>
            {
                Assert.That(InventoryDockerRules.Shown(rows, InventoryTypes.All, "ghcr.io", false, _Any).Select(r => r.Container.Name), Is.EqualTo(new[] { "api" }));
                Assert.That(InventoryDockerRules.Shown(rows, InventoryTypes.Only(InventoryType.Docker), "monitoring", false, _Any).Select(r => r.Container.Name), Is.EqualTo(new[] { "grafana" }));
                Assert.That(InventoryDockerRules.Shown(rows, InventoryTypes.All, "nothing", false, _Any), Is.Empty);
            });
        }

        void IsAllowed_WhenVmRunsAndContainerIsStopped_ShouldAllowStartForTheContainer()
        {
            IReadOnlyList<GuestSummary> guests = [Guest(211)];
            IReadOnlyList<DockerRow> containers = [Row(_Docker1, "api", "exited")];

            Assert.Multiple(() =>
            {
                Assert.That(InventoryDockerRules.IsAllowed(PowerAction.Start, guests, []), Is.False, "VM déjà en marche");
                Assert.That(InventoryDockerRules.IsAllowed(PowerAction.Start, guests, containers), Is.True, "le conteneur arrêté démarre");
                Assert.That(InventoryDockerRules.IsAllowed(PowerAction.Suspend, [], containers), Is.False, "pas d'équivalent Docker");
            });
        }

        void Noun_WhenSelectionIsMixed_ShouldSplitVmAndDocker()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryDockerRules.Noun(3, 0), Is.EqualTo("VM"));
                Assert.That(InventoryDockerRules.Noun(0, 2), Is.EqualTo("Docker"));
                Assert.That(InventoryDockerRules.Noun(1, 1), Is.EqualTo("1 VM · 1 Docker"));
                Assert.That(InventoryDockerRules.Scope(0, 4), Is.EqualTo("4 Docker"));
                // 2 VMs and 1 CT ticked, never "3 VMs".
                Assert.That(InventoryDockerRules.Noun(3, 0, lxc: 1), Is.EqualTo("objets"));
                Assert.That(InventoryDockerRules.Noun(2, 0, lxc: 2), Is.EqualTo("LXC"));
            });
        }

        void ByVm_WhenSameVmIdInTwoDatacenters_ShouldKeepThemApartAndSortByName()
        {
            var byVm = InventoryDockerRules.ByVm([Row(_Docker1, "watchtower"), Row(_Prod, "web"), Row(_Docker1, "api")]);

            Assert.Multiple(() =>
            {
                Assert.That(byVm[("lab", 220)].Select(r => r.Container.Name), Is.EqualTo(new[] { "api", "watchtower" }));
                Assert.That(byVm[("prod", 220)].Select(r => r.Container.Name), Is.EqualTo(new[] { "web" }));
            });
        }

        void Count_WhenHostIsShownForItsContainersOnly_ShouldCountContainersButNotTheHost()
        {
            var counts = InventoryDockerRules.Count([(GuestType.Qemu, false, true, 0), (GuestType.Lxc, false, true, 0), (GuestType.Qemu, false, false, 9), (GuestType.Qemu, false, true, 2), (GuestType.Qemu, true, true, 0)]);

            Assert.Multiple(() =>
            {
                Assert.That((counts.Vm, counts.Lxc, counts.Docker, counts.Templates), Is.EqualTo((2, 1, 11, 1)));
            });
        }

        void FoundBySearch_WhenSearchFindsAContainerOrOnlyTheHost_ShouldUnfoldOnlyForAContainer(string search, bool expected)
        {
            IReadOnlyList<DockerRow> rows =
                [Row(_Docker1, "grafana", image: "grafana/grafana:11.2", stack: "monitoring"), Row(_Docker1, "api", image: "ghcr.io/wilco/api:2.3", stack: "app")];

            Assert.That(InventoryDockerRules.FoundBySearch(rows, search), Is.EqualTo(expected));
        }

        void Shown_WhenStatusFilterIsStopped_ShouldKeepStoppedContainersOnly()
        {
            var shown = InventoryDockerRules.Shown([Row(_Docker1, "api", "exited"), Row(_Docker1, "web")], InventoryTypes.All, "", true,
                new HashSet<string> { InventoryFigures.Stopped });

            Assert.That(shown.Select(r => r.Container.Name), Is.EqualTo(new[] { "api" }));
        }

        void Shown_WhenAnHaFilterIsSet_ShouldShowNoContainer() =>
            Assert.That(InventoryDockerRules.Shown([Row(_Docker1, "api")], InventoryTypes.All, "", true, _Any, haFiltered: true), Is.Empty,
                "« Mettre sous HA » : un conteneur Docker n'est jamais sous HA");

        void Status_WhenDockerState_ShouldMapToInventoryStatus(string state, string expected) =>
            Assert.That(InventoryDockerRules.Status(new DockerContainerDto { Id = "x", Name = "x", State = state }), Is.EqualTo(expected));

        void Shown_WhenDockerUnchecked_ShouldHideContainers(string types) =>
            Assert.That(InventoryDockerRules.Shown([Row(_Docker1, "api")], InventoryTypes.Parse(types), "", true, _Any), Is.Empty);

        void FoundBySearch_WhenNoContainerShown_ShouldNotUnfold() =>
            Assert.That(InventoryDockerRules.FoundBySearch([], "api"), Is.False);

        void Shown_WhenSearchFindsTheHost_ShouldKeepAllItsContainers() =>
            Assert.That(InventoryDockerRules.Shown([Row(_Docker1, "api"), Row(_Docker1, "web")], InventoryTypes.All, "docker-demo1", true, _Any), Has.Count.EqualTo(2));

        void DockerActionOf_WhenPowerButton_ShouldGiveTheDockerAction(PowerAction action, DockerAction expected) =>
            Assert.That(InventoryDockerRules.DockerActionOf(action), Is.EqualTo(expected));
    }

    private static readonly (string types, GuestType type, bool template, bool expected)[] KeepsGuest_WhenTypesAreChecked_ShouldKeepOnlyCheckedOnesCases =
    [
        ("", GuestType.Qemu, false, true),
        ("", GuestType.Lxc, true, true),
        ("vm", GuestType.Qemu, false, true),
        ("vm", GuestType.Lxc, false, false),
        ("vm", GuestType.Qemu, true, false),
        ("modeles", GuestType.Qemu, true, true),
        ("lxc", GuestType.Lxc, false, true),
        ("docker", GuestType.Qemu, false, false),
    ];
}
