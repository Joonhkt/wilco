using System.Globalization;
using System.Text;

namespace Wilco.FakePve;

/// <summary>
///     Disk encryption: "disk-sed-scan" returns, for each disk of the fake node, the output of the real script.
///     NVMe: OACS 0x17 and the TCG level 0 discovery of an Opal 2.0 disk (locking not enabled; enabled on the first Ceph disk
///     of the first node, to see "SED enabled"); SATA: ATA Security and "Trusted Computing" from smartctl, without sedutil-cli (standard not read).
///     OSDs created "encrypted" (osd-create disque:classe:1) are returned with osdencrypted 1 in GET …/disks/list.
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>Disks whose OSD was created encrypted by Ceph (dm-crypt), per node.</summary>
    private readonly HashSet<(string Node, string Dev)> _CephEncryptedDisks = [];

    /// <summary>"osd-create disque:classe:1": the OSD of this disk is encrypted by Ceph.</summary>
    internal void MarkCephDiskEncrypted(string node, string dev, bool encrypted)
    {
        lock (_Lock)
        {
            if (encrypted)
                _CephEncryptedDisks.Add((node, dev));
            else
                _CephEncryptedDisks.Remove((node, dev));
        }
    }

    internal FakeShellAnswer? SedSsh(string node, string? command)
    {
        if (command is null || command.Split(' ')[0] != "disk-sed-scan")
            return null;
        if (command != "disk-sed-scan" || Shell(node).Version < 69)
            return Refused(command);
        List<string> devices;
        int index;
        lock (_Lock)
        {
            EnsureNode(node);
            index = _Nodes.FindIndex(n => n.Name == node);
            devices = ["/dev/sda", "/dev/sdb", "/dev/nvme0n1", .. index == 0 ? new[] { "/dev/sde", "/dev/sdf" } : [], .. CephDisks(node).Select(d => d.Dev)];
        }

        var firstCeph = devices.FirstOrDefault(d => d.StartsWith("/dev/nvme", StringComparison.Ordinal) && d != "/dev/nvme0n1");
        var lines = new List<string>();
        foreach (var dev in devices.Distinct(StringComparer.Ordinal))
        {
            var nvme = dev.StartsWith("/dev/nvme", StringComparison.Ordinal);
            lines.Add($"disk={dev} tran={(nvme ? "nvme" : "sata")}");
            if (nvme)
            {
                lines.Add("oacs=0x17");
                lines.Add("l0=" + OpalLevel0(locking: index == 0 && dev == firstCeph));
                lines.AddRange(["smart-begin", "Optional Admin Commands (0x0017):   Security Format Frmw_DL Self_Test", "smart-end"]);
            }
            else
            {
                lines.AddRange(["smart-begin", "ATA Security is:  Disabled, NOT FROZEN [SEC1]", "smart-end"]);
                lines.AddRange(["identify-begin", "  48      0      1      Trusted Computing feature set supported", "identify-end"]);
            }
        }

        lines.Add("sed-scan-end");
        return new FakeShellAnswer(0, lines);
    }

    /// <summary>TCG level 0 discovery of an Opal 2.0 disk in hexadecimal (od -tx1): TPer, Locking (data encryption), Opal SSC V2.</summary>
    public static string OpalLevel0(bool locking)
    {
        var body = new List<byte>();
        body.AddRange([0x00, 0x01, 0x10, 0x0C, 0x11, .. new byte[11]]);
        body.AddRange([0x00, 0x02, 0x10, 0x0C, (byte)(0x01 | 0x08 | (locking ? 0x02 : 0x00)), .. new byte[11]]);
        body.AddRange([0x00, 0x03, 0x10, 0x1C, .. new byte[28]]);
        body.AddRange([0x02, 0x03, 0x10, 0x10, 0x10, 0x01, 0x00, 0x01, .. new byte[12]]);
        var length = 48 - 4 + body.Count;
        var data = new byte[48 + body.Count];
        data[0] = (byte)(length >> 24);
        data[1] = (byte)(length >> 16);
        data[2] = (byte)(length >> 8);
        data[3] = (byte)length;
        data[7] = 0x01;
        body.CopyTo(data, 48);
        var hex = new StringBuilder(data.Length * 2);
        foreach (var b in data)
            hex.Append(b.ToString("x2", CultureInfo.InvariantCulture));
        return hex.ToString();
    }
}
