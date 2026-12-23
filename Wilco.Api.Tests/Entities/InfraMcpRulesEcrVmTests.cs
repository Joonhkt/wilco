using System.Globalization;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     MCP writes on a VM: retyped key, current settings kept when a value is omitted (disk, network card,
///     options of a container, firewall), "disk=storage" moves, short answers.
/// </summary>
[TestFixture]
[SetCulture("fr-FR")]
[SetUICulture("fr-FR")]
public sealed class InfraMcpRulesEcrVmTests
{
    [Test]
    public void ConfirmsKey_WhenTypedOrNot_ShouldMatchTheKeyOnly()
    {
        Assert.Multiple(() =>
        {
            Assert.That(InfraMcpRules.ConfirmsKey("scsi1", " SCSI1 "), Is.True, "casse et espaces autour ignorés, comme l'écran");
            Assert.That(InfraMcpRules.ConfirmsKey("scsi1", "scsi0"), Is.False);
            Assert.That(InfraMcpRules.ConfirmsKey("net1", null), Is.False);
            Assert.That(InfraMcpRules.ConfirmsKey("", ""), Is.False, "clé vide : jamais confirmée");
        });
    }

    [Test]
    public void DiskEdit_WhenValuesAreOmitted_ShouldKeepTheCurrentOnes()
    {
        var current = new UpdateDiskRequest { Disk = "scsi0", Cache = "writeback", Aio = "", Discard = true, Ssd = true, IoThread = true, Backup = false };

        var edited = InfraMcpRules.DiskEdit(current, null, "io_uring", null, false, null, null);
        var reset = InfraMcpRules.DiskEdit(current, "", null, null, null, null, true);

        Assert.Multiple(() =>
        {
            Assert.That(edited, Is.EqualTo(current with { Aio = "io_uring", Ssd = false }));
            Assert.That(reset.Cache, Is.EqualTo(""), "texte vide : le défaut de Proxmox");
            Assert.That(reset.Backup, Is.True);
            Assert.That(reset.Discard, Is.True);
        });
    }

    [Test]
    public void NetworkEdit_WhenValuesAreOmittedOrZero_ShouldKeepOrRemoveThem()
    {
        var card = new GuestNetwork { Key = "net0", Model = "virtio", Bridge = "vmbr0", VlanTag = 40, Firewall = true, RateMbps = 100, Mtu = 1400 };

        var kept = InfraMcpRules.NetworkEdit(card, null, null, null, null, null, null, null);
        var changed = InfraMcpRules.NetworkEdit(card, "vnet1", 0, "e1000", " ", 0, null, false);

        Assert.Multiple(() =>
        {
            Assert.That(kept, Is.EqualTo(new UpdateNetworkRequest { Bridge = "vmbr0", VlanTag = 40, Model = "", Mac = null, RateMbps = 100, Mtu = 1400, Firewall = true }));
            Assert.That(changed, Is.EqualTo(new UpdateNetworkRequest { Bridge = "vnet1", VlanTag = null, Model = "e1000", Mac = null, RateMbps = null, Mtu = 1400, Firewall = false }));
        });
    }

    [Test]
    public void ContainerOptionsEdit_WhenValuesAreOmitted_ShouldKeepTheCurrentOnesAndLeaveIpv6Alone()
    {
        var current = new GuestContainerOptions { SwapMb = 1024, Nameserver = "10.0.0.2", Searchdomain = "lab.local", Features = ["nesting"], Console = "shell" };

        var kept = InfraMcpRules.ContainerOptionsEdit(current, null, null, null, null, null, null, null, null);
        var changed = InfraMcpRules.ContainerOptionsEdit(current, 512, "", null, "dhcp", null, null, [], "tty");

        Assert.Multiple(() =>
        {
            Assert.That(kept.SwapMb, Is.EqualTo(1024));
            Assert.That(kept.Nameserver, Is.EqualTo("10.0.0.2"));
            Assert.That(kept.Searchdomain, Is.EqualTo("lab.local"));
            Assert.That(kept.Features, Is.EqualTo(new[] { "nesting" }));
            Assert.That(kept.Console, Is.EqualTo("shell"));
            Assert.That(kept.Ip6Mode, Is.Null, "IPv6 omise : net0 inchangée");
            Assert.That(changed.SwapMb, Is.EqualTo(512));
            Assert.That(changed.Nameserver, Is.Null, "vide : ceux de l'hôte");
            Assert.That(changed.Ip6Mode, Is.EqualTo("dhcp"));
            Assert.That(changed.Features, Is.Empty);
            Assert.That(changed.Console, Is.EqualTo("tty"));
        });
    }

    [Test]
    public void FirewallEdits_WhenValuesAreOmitted_ShouldKeepTheCurrentOnesAndEmptyTextRemoves()
    {
        var firewall = new GuestFirewallDto { Enabled = true, PolicyIn = "DROP", PolicyOut = "ACCEPT", MacFilter = true, IpFilter = false, LogLevelIn = "info" };
        var rule = new FirewallRuleDto { Pos = 2, Type = "in", Action = "ACCEPT", Enabled = true, Macro = "SSH", Source = "10.0.0.0/24", Comment = "admin" };

        var options = InfraMcpRules.FirewallOptionsEdit(firewall, null, "REJECT", null, null, true, null, null);
        var edited = InfraMcpRules.FirewallRuleEdit(rule, null, "DROP", null, null, null, null, null, null, null, "", 0, "abc");

        Assert.Multiple(() =>
        {
            Assert.That(options, Is.EqualTo(new GuestFirewallOptionsRequest
            {
                Enabled = true, PolicyIn = "REJECT", PolicyOut = "ACCEPT", MacFilter = true, IpFilter = true, LogLevelIn = "info", LogLevelOut = "nolog"
            }));
            Assert.That(edited.Action, Is.EqualTo("DROP"));
            Assert.That(edited.Macro, Is.EqualTo("SSH"));
            Assert.That(edited.Source, Is.EqualTo("10.0.0.0/24"));
            Assert.That(edited.Comment, Is.Null, "texte vide : retiré");
            Assert.That(edited.MoveTo, Is.Zero);
            Assert.That(edited.Digest, Is.EqualTo("abc"));
        });
    }

    [Test]
    public void DiskMoves_WhenWrittenDiskEqualsStorage_ShouldParseOrNameTheWrongOne()
    {
        var (moves, wrong) = InfraMcpRules.DiskMoves(["scsi1=ceph", " virtio0 = local-lvm "]);
        var (_, badFormat) = InfraMcpRules.DiskMoves(["scsi1=ceph", "scsi2"]);
        var (_, twice) = InfraMcpRules.DiskMoves(["scsi1=ceph", "scsi1=nfs"]);

        Assert.Multiple(() =>
        {
            Assert.That(wrong, Is.Null);
            Assert.That(moves, Is.EqualTo(new[] { new DiskMoveItem { Disk = "scsi1", TargetStorage = "ceph" }, new DiskMoveItem { Disk = "virtio0", TargetStorage = "local-lvm" } }));
            Assert.That(badFormat, Is.EqualTo("scsi2"));
            Assert.That(twice, Is.EqualTo("scsi1=nfs"), "un disque ne va que sur un stockage");
        });
    }

    [Test]
    public void KeptLinesAndJob_WhenRendered_ShouldSayTheVmTheDatacenterTheDateAndTheJobId()
    {
        var kept = new RelocationDto
        {
            Id = 7, SourceId = "dc1", SourceName = "Lyon", VmId = 101, TargetVmId = 201, Name = "web1", DestinationId = "dc2", DestinationName = "Paris",
            ReminderAt = new DateTimeOffset(2026, 11, 21, 8, 0, 0, TimeSpan.Zero)
        };
        var job = new JobDto
        {
            Id = "job-9", Tool = "relocation", Title = "Revenir", DatacenterId = "dc1", DatacenterName = "Lyon", RequestedBy = "jules@example.com",
            State = JobState.Running, StartedAt = DateTimeOffset.UnixEpoch, Steps = [new JobStepDto { Index = 0, Label = "web1", State = JobState.Running }]
        };

        Assert.Multiple(() =>
        {
            Assert.That(InfraMcpRules.KeptLines([kept]), Is.EqualTo("web1 (101) : gardée arrêtée à Lyon jusqu'au 2026-11-21."));
            Assert.That(InfraMcpRules.KeptLines([]), Is.EqualTo("—"));
            Assert.That(InfraMcpRules.RelocationNames([kept, kept]), Is.EqualTo("web1 (101)"));
            Assert.That(InfraMcpRules.EcrJob("Retour de web1", job), Does.Contain("Revenir").And.EndWith("Job : job-9 ; attendre sa fin avec wait_job."));
        });
        Assert.That(CultureInfo.CurrentCulture.Name, Is.EqualTo("fr-FR"));
    }
}
