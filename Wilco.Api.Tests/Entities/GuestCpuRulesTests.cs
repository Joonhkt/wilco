using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class GuestCpuRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Running_WhenAPendingChangeRaisedTheCores_ShouldShowTheRunningOnesAndTheOnesAfterRestart", Running_WhenAPendingChangeRaisedTheCores_ShouldShowTheRunningOnesAndTheOnesAfterRestart),
            ("Shown_WhenVcpusIsSet_ShouldShowTheActiveOnesOutOfTheMaximum (2, 4, 3, 8)", () => Shown_WhenVcpusIsSet_ShouldShowTheActiveOnesOutOfTheMaximum(2, 4, 3, 8)),
            ("Shown_WhenVcpusIsSet_ShouldShowTheActiveOnesOutOfTheMaximum (1, 4, 4, null)", () => Shown_WhenVcpusIsSet_ShouldShowTheActiveOnesOutOfTheMaximum(1, 4, 4, null)),
            ("Shown_WhenVcpusIsSet_ShouldShowTheActiveOnesOutOfTheMaximum (1, 4, 8, null)", () => Shown_WhenVcpusIsSet_ShouldShowTheActiveOnesOutOfTheMaximum(1, 4, 8, null)),
            ("Shown_WhenAContainerHasNoCoresLimit_ShouldShowAllTheHostCores (false, 2, 4, 32, 8, false)", () => Shown_WhenAContainerHasNoCoresLimit_ShouldShowAllTheHostCores(false, 2, 4, 32, 8, false)),
            ("Shown_WhenAContainerHasNoCoresLimit_ShouldShowAllTheHostCores (true, 1, 2, 32, 2, false)", () => Shown_WhenAContainerHasNoCoresLimit_ShouldShowAllTheHostCores(true, 1, 2, 32, 2, false)),
            ("Shown_WhenAContainerHasNoCoresLimit_ShouldShowAllTheHostCores (true, 1, 0, 32, 32, true)", () => Shown_WhenAContainerHasNoCoresLimit_ShouldShowAllTheHostCores(true, 1, 0, 32, 32, true)),
            ("Shown_WhenAContainerHasNoCoresLimit_ShouldShowAllTheHostCores (true, 1, 0, 0, 0, true)", () => Shown_WhenAContainerHasNoCoresLimit_ShouldShowAllTheHostCores(true, 1, 0, 0, 0, true)));

        void Running_WhenAPendingChangeRaisedTheCores_ShouldShowTheRunningOnesAndTheOnesAfterRestart()
        {
            var configured = GuestCpuRules.Shown(false, 1, 2, 32);

            var running = GuestCpuRules.Running(configured, false, true, 1);
            Assert.Multiple(() =>
            {
                Assert.That((running.Vcpus, running.AfterRestart), Is.EqualTo((1, (int?)2)), "VM en marche à 1 cœur, 2 en attente");
                Assert.That(GuestCpuRules.Running(configured, false, false, 1), Is.EqualTo(configured), "arrêtée : la configuration");
                Assert.That(GuestCpuRules.Running(configured, false, true, 2), Is.EqualTo(configured), "rien en attente");
                Assert.That(GuestCpuRules.Running(configured, false, true, 0), Is.EqualTo(configured), "nombre en cours inconnu");
                Assert.That(GuestCpuRules.Running(GuestCpuRules.Shown(false, 2, 4, 32, 3), false, true, 8).AfterRestart, Is.Null, "vCPU actifs limités : inchangé");
            });
        }

        void Shown_WhenVcpusIsSet_ShouldShowTheActiveOnesOutOfTheMaximum(int sockets, int cores, int vcpus, int? of)
        {
            // "vcpus" (CPU hotplug): Proxmox only runs those; equal to or above the maximum, it changes nothing.
            var shown = GuestCpuRules.Shown(false, sockets, cores, 32, vcpus);

            Assert.That((shown.Vcpus, shown.Of), Is.EqualTo(of is null ? (sockets * cores, (int?)null) : (vcpus, of)));
        }

        void Shown_WhenAContainerHasNoCoresLimit_ShouldShowAllTheHostCores(bool container, int sockets, int cores, int hostCpus, int vcpus,
        bool unlimited)
        {
            // Proxmox: "A container can use all available cores by default"; "1 core" would be a lie.
            Assert.That(GuestCpuRules.Shown(container, sockets, cores, hostCpus), Is.EqualTo(new GuestCpuShown(vcpus, unlimited)));
        }
    }
}
