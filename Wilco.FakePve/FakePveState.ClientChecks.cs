namespace Wilco.FakePve;

/// <summary>
///     Client management: volumes seen by the QEMU agent (<c>agent/get-fsinfo</c>), for the disk space of the clients' VMs.
///     Application server on Windows ("C:\" system, "D:\" data), database and web server on Debian ("/", MariaDB data). Deliberate gaps:
///     ACME's database at 88% (orange), the data disk of Citadelle's application server at 78%.
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>
    ///     GET .../agent/get-fsinfo: <c>{ data: { result: [ { name, mountpoint, type, total-bytes, used-bytes, disk } ] } }</c>; 500 error
    ///     "VM N is not running" if the VM is off, "QEMU guest agent is not running" without an agent, like Proxmox.
    /// </summary>
    internal Dictionary<string, object?> AgentFsInfo(FakeGuest g)
    {
        lock (_Lock)
        {
            if (g.Status != "running")
                throw new FakePveException(500, $"VM {g.VmId} is not running");
            if (!AgentOn(g))
                throw new FakePveException(500, "QEMU guest agent is not running");
            var windows = (g.Config.GetValueOrDefault("ostype") ?? "").StartsWith('w') || g.Name.Contains("-app-", StringComparison.Ordinal);
            var volumes = windows
                ? new List<Dictionary<string, object?>>
                {
                    Volume(@"\\?\Volume{6c1b2c41-0000-0000-0000-100000000000}\", @"C:\", "NTFS", 80 * Gib, Fraction(g, 0.38)),
                    Volume(@"\\?\Volume{6c1b2c41-0000-0000-0000-200000000000}\", @"D:\", "NTFS", 200 * Gib,
                        g.Name.StartsWith("citadel-", StringComparison.Ordinal) ? 0.78 : Fraction(g, 0.52)),
                    // System reserved partition: without a size, as the Windows agent returns it.
                    new() { ["name"] = @"\\?\Volume{6c1b2c41-0000-0000-0000-300000000000}\", ["mountpoint"] = @"System Reserved", ["type"] = "NTFS", ["disk"] = Array.Empty<object>() }
                }
                // New VM: only its boot disk, barely filled by the system.
                : g.Fresh ? [Volume("sda1", "/", "ext4", Math.Max(g.BootDiskSize, 3 * Gib), 0.05), Tmpfs()]
                : new List<Dictionary<string, object?>>
                {
                    Volume("sda1", "/", "ext4", 32 * Gib, Fraction(g, 0.41)),
                    Volume("sdb1", g.Name.Contains("-db-", StringComparison.Ordinal) ? "/var/lib/mysql" : "/srv", "ext4", 100 * Gib,
                        g.Name.StartsWith("acme-db", StringComparison.Ordinal) ? 0.88 : Fraction(g, 0.47)),
                    Tmpfs()
                };
            return new Dictionary<string, object?> { ["result"] = volumes };
        }
    }

    private static Dictionary<string, object?> Tmpfs() => new()
    {
        ["name"] = "tmpfs", ["mountpoint"] = "/run", ["type"] = "tmpfs", ["total-bytes"] = 1 * Gib, ["used-bytes"] = 2L << 20, ["disk"] = Array.Empty<object>()
    };

    // Stable usage per VM, around the database one (± 15 points).
    private static double Fraction(FakeGuest g, double baseline) => Math.Clamp(baseline + (g.VmId * 13 % 31 - 15) / 100.0, 0.05, 0.8);

    private static Dictionary<string, object?> Volume(string name, string mount, string type, long total, double fraction) => new()
    {
        ["name"] = name, ["mountpoint"] = mount, ["type"] = type, ["total-bytes"] = total, ["used-bytes"] = (long)(total * fraction),
        ["disk"] = new object[] { new Dictionary<string, object?> { ["bus-type"] = "scsi", ["bus"] = 0, ["target"] = 0, ["unit"] = 0, ["dev"] = "/dev/sda" } }
    };
}

/// <summary>Routes of the fake Proxmox's client management (real format: <c>{ data }</c>, 500 errors with an HTTP reason).</summary>
internal static class FakePveClientChecksApi
{
    public static void Map(RouteGroupBuilder api, FakePveState state) =>
        api.MapGet("/nodes/{node}/qemu/{vmid:int}/agent/get-fsinfo",
            (string node, int vmid) => FakePveApp.Data(state.AgentFsInfo(state.Guest(node, "qemu", vmid))));
}
