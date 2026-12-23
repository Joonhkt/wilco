using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Result of a kernel purge: what really went, what apt kept (pure core).</summary>
[TestFixture]
public sealed class NodeKernelPurgeOutcomeTests
{
    private static readonly string[] _Announced =
    [
        "proxmox-kernel-6.5.13-6-pve-signed", "proxmox-kernel-6.5.13-6-pve", "proxmox-kernel-6.8.12-4-pve-signed", "pve-kernel-5.15.108-1-pve",
    ];

    [Test]
    public void PurgeOutcome_WhenEverythingLeft_ShouldKeepNothing()
    {
        var outcome = NodeBootRules.PurgeOutcome(_Announced,
            "removed=proxmox-kernel-6.5.13-6-pve-signed\nremoved=proxmox-kernel-6.5.13-6-pve\nremoved=proxmox-kernel-6.8.12-4-pve-signed\nremoved=pve-kernel-5.15.108-1-pve\n"
            + "removed=proxmox-kernel-6.5\nremoved=pve-kernel-5.15\npurged=4\n");

        // Series packages ("removed=proxmox-kernel-6.5"): not announced, ignored.
        Assert.Multiple(() =>
        {
            Assert.That(outcome.Purged, Is.EqualTo(new[] { "5.15.108-1-pve", "6.5.13-6-pve", "6.8.12-4-pve" }));
            Assert.That(outcome.Kept, Is.Empty);
        });
    }

    [Test]
    public void PurgeOutcome_WhenAptSkippedSome_ShouldNameTheKeptVersionsNotTheCountOfPackages()
    {
        var outcome = NodeBootRules.PurgeOutcome(_Announced, "removed=proxmox-kernel-6.5.13-6-pve-signed\nremoved=proxmox-kernel-6.5.13-6-pve\npurged=2\n");

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Purged, Is.EqualTo(new[] { "6.5.13-6-pve" }), "signé + non signé = un seul noyau");
            Assert.That(outcome.Kept, Is.EqualTo(new[] { "5.15.108-1-pve", "6.8.12-4-pve" }));
        });
    }

    [Test]
    public void PurgeOutcome_WhenOnePackageOfAVersionStays_ShouldKeepTheVersion()
    {
        var outcome = NodeBootRules.PurgeOutcome(_Announced, "removed=proxmox-kernel-6.5.13-6-pve-signed\n");

        Assert.That(outcome.Kept, Does.Contain("6.5.13-6-pve"));
    }

    [Test]
    public void PurgeOutcome_WhenNoOutput_ShouldKeepEverything()
    {
        var outcome = NodeBootRules.PurgeOutcome(_Announced, null);

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Purged, Is.Empty);
            Assert.That(outcome.Kept, Has.Count.EqualTo(3));
        });
    }
}
