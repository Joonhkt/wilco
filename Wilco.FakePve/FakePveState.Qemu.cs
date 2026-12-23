namespace Wilco.FakePve;

/// <summary>QEMU of the VMs ("Relaunch by migration"): installed version (apt/versions) and that of the running process (status/current).</summary>
public sealed partial class FakePveState
{
    /// <summary>pve-qemu-kvm installed on each node (OldVersion = Version).</summary>
    internal const string InstalledQemu = "10.0.2-4";

    /// <summary>QEMU of a VM left on the old package (FAKEPVE_QEMU_OLD).</summary>
    internal const string OldQemu = "9.0.2";

    /// <summary>running-qemu of a VM: that of its process, otherwise the installed upstream version.</summary>
    private static string RunningQemu(FakeGuest g) => g.RunningQemu ?? InstalledQemu[..InstalledQemu.IndexOf('-', StringComparison.Ordinal)];

    /// <summary>Live migration finished: a new QEMU process on the destination host (uptime reset, installed QEMU).</summary>
    private static void Relaunched(FakeGuest g)
    {
        if (g.Status == "stopped")
            return;
        g.StartedAt = DateTimeOffset.UtcNow;
        g.RunningQemu = null;
    }

    private void SeedOutdatedQemu()
    {
        foreach (var g in _Guests.Where(g => g is { Type: "qemu", Status: "running", Template: false }).OrderBy(g => g.VmId).Take(Options.OutdatedQemuGuests))
            g.RunningQemu = OldQemu;
    }
}
