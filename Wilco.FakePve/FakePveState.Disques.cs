using System.Globalization;

namespace Wilco.FakePve;

/// <summary>
///     Health disks: tree of a ZFS pool (GET …/disks/zfs/{pool}, disks named by their by-id like zpool status,
///     sdf of zfs-fast faulted when the pool is degraded), SMART of a disk (GET …/disks/smart: ATA attributes, NVMe text), free disks
///     and worn disk set by the tests.
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>Tests: two free disks on the first node (sdg 2 TB, sdh 480 GB).</summary>
    public bool SpareDisks { get; set; }

    /// <summary>Tests: disk 94% worn ("pve-node-02/dev/sdb"), reallocated sectors.</summary>
    public string? WornDisk { get; set; }

    /// <summary>GET /nodes/{node}/disks/zfs/{pool}: the pool, its mirror and its two disks (partition 3 for rpool).</summary>
    internal Dictionary<string, object?> ZfsDetail(string node, string pool)
    {
        lock (_Lock)
        {
            var health = ZfsPools(node).FirstOrDefault(p => (string?)p["name"] == pool)?["health"] as string
                         ?? throw new FakePveException(500, $"zpool '{pool}' not found");
            var disks = Disks(node);
            var (first, second, part) = pool == "rpool" ? ("/dev/sda", "/dev/sdb", "-part3") : ("/dev/sde", "/dev/sdf", "");
            var faulted = health != "ONLINE";
            var mirror = Vdev("mirror-0", health, 0, null, [Leaf(first, false), Leaf(second, faulted)]);
            return new Dictionary<string, object?> { ["name"] = pool, ["state"] = health, ["children"] = new[] { Vdev(pool, health, 0, null, [mirror]) } };

            Dictionary<string, object?> Leaf(string dev, bool bad) =>
                Vdev(Path.GetFileName((string)disks.First(d => (string?)d["devpath"] == dev)["by_id_link"]!) + part, bad ? "FAULTED" : "ONLINE", bad ? 23 : 0,
                    bad ? "too many errors" : null, []);
        }

        static Dictionary<string, object?> Vdev(string name, string state, int write, string? msg, Dictionary<string, object?>[] children)
        {
            var vdev = new Dictionary<string, object?> { ["name"] = name, ["state"] = state, ["read"] = 0, ["write"] = write, ["cksum"] = 0, ["msg"] = msg ?? "" };
            if (children.Length > 0)
                vdev["children"] = children;
            else
                vdev["leaf"] = 1;
            return vdev;
        }
    }

    /// <summary>GET /nodes/{node}/disks/smart?disk=…: NVMe as text (smartctl), otherwise ATA attributes; wear and reallocated sectors
    /// depend on the disk.</summary>
    internal Dictionary<string, object?> DiskSmart(string node, string disk)
    {
        var found = Disks(node).FirstOrDefault(d => (string?)d["devpath"] == disk) ?? throw new FakePveException(400, $"disk '{disk}' not found");
        var used = 100 - (int)found["wearout"]!;
        var bad = used >= 50;
        const int hours = 26280;
        if ((string?)found["type"] == "nvme")
        {
            return new Dictionary<string, object?>
            {
                ["health"] = "OK", ["type"] = "text",
                ["text"] = string.Create(CultureInfo.InvariantCulture,
                    $"Percentage Used:                    {used}%\nData Units Written:                 {used * 17_000_000:N0} [{used * 8.7:0.0} TB]\nPower On Hours:                     {hours:N0}\n")
            };
        }

        return new Dictionary<string, object?>
        {
            ["health"] = "PASSED", ["type"] = "ata",
            ["attributes"] = new[]
            {
                Attribute(5, "Reallocated_Sector_Ct", bad ? "24" : "0"),
                Attribute(9, "Power_On_Hours", hours.ToString(CultureInfo.InvariantCulture)),
                Attribute(177, "Wear_Leveling_Count", (100 - used).ToString(CultureInfo.InvariantCulture)),
                Attribute(241, "Total_LBAs_Written", (used * 9_000_000_000L).ToString(CultureInfo.InvariantCulture))
            }
        };

        static Dictionary<string, object?> Attribute(int id, string name, string raw) => new()
        {
            ["id"] = id.ToString(CultureInfo.InvariantCulture).PadLeft(3), ["name"] = name, ["raw"] = raw, ["value"] = "100", ["worst"] = "100", ["threshold"] = "010",
            ["fail"] = "-", ["flags"] = "PO--CK"
        };
    }
}
