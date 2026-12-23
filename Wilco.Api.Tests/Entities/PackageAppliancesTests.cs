using System.Globalization;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Appliances: pfSense, OPNsense and TrueNAS SCALE updated like other VMs. Invariants: never an
///     automatic reboot, never a major version, "All" mode only, TrueNAS CORE refused.
/// </summary>
[TestFixture]
public sealed class PackageAppliancesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ParsePending_WhenAppliancesAnswer_ShouldKeepDottedNamesAndIgnoreMajorUpgrades", ParsePending_WhenAppliancesAnswer_ShouldKeepDottedNamesAndIgnoreMajorUpgrades),
            ("NodeScript_WhenBuilt_ShouldUpdateAppliancesWithoutEverRebootingNorChangingTrain", NodeScript_WhenBuilt_ShouldUpdateAppliancesWithoutEverRebootingNorChangingTrain),
            ("VmMessage_WhenTrueNasCore_ShouldSayOutOfSupport", VmMessage_WhenTrueNasCore_ShouldSayOutOfSupport),
            ("FailureReason_WhenMajorUpgradeIsLeft_ShouldSayItIsDoneFromTheAppliance", FailureReason_WhenMajorUpgradeIsLeft_ShouldSayItIsDoneFromTheAppliance),
            ("FailureReason_WhenModeIsNotAll_ShouldSayOnlyAllUpdatesAnAppliance", FailureReason_WhenModeIsNotAll_ShouldSayOnlyAllUpdatesAnAppliance));

        void ParsePending_WhenAppliancesAnswer_ShouldKeepDottedNamesAndIgnoreMajorUpgrades()
        {
            const string output = """
                guest=101
                tool=pfsense
                major=2.8.0
                pend=pfSense-pkg-WireGuard 0.2.9
                reboot=1 kernel
                guest-end=101
                guest=102
                tool=opnsense
                pend=opnsense-base-kernel
                pend=py311-certifi 2024.12.14
                pend=glib2.0 2.80.4
                guest-end=102
                guest=103
                tool=truenas
                pend=TrueNAS 25.04.2.1
                guest-end=103
                guest=104
                tool=truenas-core
                guest-end=104
                """;
            var reads = PackageUpdateRules.ParsePending(output);
            Assert.That(reads.Select(r => r.Tool), Is.EqualTo(new[] { "pfsense", "opnsense", "truenas", "truenas-core" }));
            Assert.That(reads[0].Packages, Is.EqualTo(new[] { "pfSense-pkg-WireGuard" }));
            Assert.That(reads[0].RebootRequired, Is.True);
            Assert.That(reads[1].Packages, Is.EqualTo(new[] { "opnsense-base-kernel", "py311-certifi", "glib2.0" }));
            Assert.That(reads[2].Packages, Is.EqualTo(new[] { "TrueNAS" }));
            Assert.That(reads[3].Packages, Is.Empty);
            Assert.That(reads.Select(r => r.Failed), Has.All.False);
        }

        void NodeScript_WhenBuilt_ShouldUpdateAppliancesWithoutEverRebootingNorChangingTrain()
        {
            var script = NodeSshRules.NodeScript();
            Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(NodeSshRules.PackagesAppliancesSince));
            Assert.That(NodeSshRules.MinVersion(NodeSshCommand.PkgUpdate), Is.EqualTo(NodeSshRules.PackagesAppliancesSince));
            Assert.That(script, Does.Not.Contain("@APP").And.Not.Contain("@TNPY@"));
            Assert.That(script, Does.Contain("pfSense-upgrade -y -R").And.Contain("opnsense-update -p").And.Contain("opnsense-update -bk")
                .And.Contain("update.run").And.Contain("update.check_available").And.Contain("daemon -f"));
            Assert.That(NodeSshRules.PackagesApplianceRun, Does.Contain("\\\"reboot\\\": false").And.Not.Contain("\\\"reboot\\\": true"));
            Assert.That(NodeSshRules.PackagesApplianceRun + NodeSshRules.PackagesAppliancePending, Does.Not.Contain("opnsense-update -u").And.Not.Contain(" -r ")
                .And.Not.Contain("system.reboot").And.Not.Contain("shutdown").And.Not.Contain("/sbin/reboot"));
            foreach (var part in new[] { NodeSshRules.PackagesApplianceTool, NodeSshRules.PackagesApplianceRun, NodeSshRules.PackagesAppliancePending, NodeSshRules.PackagesTrueNasPy })
                Assert.That(part.All(c => c < 128 && c != '\''), Is.True, "pur ASCII, sans apostrophe : " + part[..40]);
        }

        void VmMessage_WhenTrueNasCore_ShouldSayOutOfSupport()
        {
            Assert.That(PackageUpdateRules.VmMessage("truenas core: out of support"), Is.EqualTo(Messages.Packages_Vm_TrueNasCore));
            Assert.That(PackageUpdateRules.IsAppliance("truenas-core"), Is.True);
            Assert.That(PackageUpdateRules.IsAppliance("dnf"), Is.False);
        }

        void FailureReason_WhenMajorUpgradeIsLeft_ShouldSayItIsDoneFromTheAppliance()
        {
            string[] output = ["2.8.0 version of pfSense is available", "wilco: major upgrade 2.7.2 -> 2.8.0 not run", "== fin code=6 reboot=0"];
            Assert.That(PackageUpdateRules.FailureReason(output, 6),
                Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Packages_Failed_ApplianceMajor, "2.7.2", "2.8.0")));
        }

        void FailureReason_WhenModeIsNotAll_ShouldSayOnlyAllUpdatesAnAppliance()
        {
            Assert.That(PackageUpdateRules.FailureReason(["mode security: not for opnsense", "== fin code=2 reboot=0"], 2), Is.EqualTo(Messages.Packages_Failed_ApplianceMode));
        }
    }
}
