using System.Text.Json;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Volumes of a VM read by the QEMU agent (agent/get-fsinfo): disk space of client VMs.</summary>
[TestFixture]
public sealed class GuestFsParserTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("FromAgent_ShouldKeepSizedRealVolumesOnceSortedByMount", FromAgent_ShouldKeepSizedRealVolumesOnceSortedByMount),
            ("FromAgent_WhenWindowsWithCdDrives_ShouldKeepOnlyLetteredDisks", FromAgent_WhenWindowsWithCdDrives_ShouldKeepOnlyLetteredDisks),
            ("FromAgent_WhenUsedExceedsTotalOrShapeIsUnexpected_ShouldStayWithinBounds", FromAgent_WhenUsedExceedsTotalOrShapeIsUnexpected_ShouldStayWithinBounds));

        void FromAgent_ShouldKeepSizedRealVolumesOnceSortedByMount()
        {
            const string json = """
                {"result":[
                  {"name":"sdb1","mountpoint":"/var/lib/mysql","type":"ext4","total-bytes":107374182400,"used-bytes":94489280512,"disk":[]},
                  {"name":"sda1","mountpoint":"/","type":"ext4","total-bytes":34359738368,"used-bytes":14000000000,"disk":[]},
                  {"name":"sda1","mountpoint":"/","type":"ext4","total-bytes":34359738368,"used-bytes":14000000000,"disk":[]},
                  {"name":"tmpfs","mountpoint":"/run","type":"tmpfs","total-bytes":1073741824,"used-bytes":2097152},
                  {"name":"\\\\?\\Volume{1}\\","mountpoint":"System Reserved","type":"NTFS","disk":[]}
                ]}
                """;

            var volumes = GuestFsParser.FromAgent(JsonDocument.Parse(json).RootElement);

            Assert.Multiple(() =>
            {
                Assert.That(volumes.Select(v => v.Mount), Is.EqualTo(new[] { "/", "/var/lib/mysql" }));
                Assert.That(volumes[1] is { Type: "ext4", TotalBytes: 107374182400, UsedBytes: 94489280512 }, Is.True);
            });
        }

        void FromAgent_WhenWindowsWithCdDrives_ShouldKeepOnlyLetteredDisks()
        {
            // Typical output (Windows Server 2025, VirtIO and install ISOs in the drives): CD and reserved volume have a size.
            const string json = """
                [
                  {"name":"vol0","mountpoint":"F:\\","type":"CDFS","total-bytes":69632,"used-bytes":69632},
                  {"name":"vol1","mountpoint":"E:\\","type":"UDF","total-bytes":8162324480,"used-bytes":8162324480},
                  {"name":"vol2","mountpoint":"D:\\","type":"CDFS","total-bytes":877373440,"used-bytes":877373440},
                  {"name":"vol3","mountpoint":"System Reserved","type":"NTFS","total-bytes":842002432,"used-bytes":689659904},
                  {"name":"vol4","mountpoint":"C:\\","type":"NTFS","total-bytes":42104516608,"used-bytes":25910001664}
                ]
                """;

            var volumes = GuestFsParser.FromAgent(JsonDocument.Parse(json).RootElement);

            Assert.That(volumes.Select(v => v.Mount), Is.EqualTo(new[] { "C:\\" }), "ni lecteurs CD (pleins par nature), ni volume sans lettre");
        }

        void FromAgent_WhenUsedExceedsTotalOrShapeIsUnexpected_ShouldStayWithinBounds()
        {
            var clamped = GuestFsParser.FromAgent(JsonDocument.Parse("""[{"mountpoint":"C:\\","type":"NTFS","total-bytes":100,"used-bytes":150}]""").RootElement);

            Assert.Multiple(() =>
            {
                Assert.That(clamped.Single().UsedBytes, Is.EqualTo(100));
                Assert.That(GuestFsParser.FromAgent(JsonDocument.Parse("\"oups\"").RootElement), Is.Empty);
            });
        }
    }
}
