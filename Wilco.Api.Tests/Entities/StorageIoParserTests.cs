using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Reading of "disk-io" (live non-Ceph storage): real outputs of zpool iostat -Hpy -l and of iostat -dxyN.</summary>
[TestFixture]
public sealed class StorageIoParserTests
{
    // OpenZFS 2.3 (Proxmox VE 9): zpool iostat -Hpy -l 2 1, tabs, latencies in nanoseconds, "-" without measurement.
    private const string Zpool =
        "rpool\t96864862208\t401135493120\t42\t118\t1286144\t3702784\t412304\t1021587\t392211\t224891\t1042\t3011\t11004\t612332\t-\t-\t-\n"
        + "tank\t1319413953331\t6665534685388\t1902\t14\t243097600\t917504\t1921034\t856301\t1731900\t201457\t1023\t1011\t1887101\t201033\t-\t-\t-\n";

    // sysstat 12.7.5 (Debian 13): iostat -dxyN 2 1; -y discards the reading since boot, -N gives LVM volumes their name.
    private const string Iostat =
        "Linux 6.14.11-2-pve (pve1) \t10/23/2026 \t_x86_64_\t(16 CPU)\n"
        + "\n"
        + "Device            r/s     rkB/s   rrqm/s  %rrqm r_await rareq-sz     w/s     wkB/s   wrqm/s  %wrqm w_await wareq-sz     d/s     dkB/s   drqm/s  %drqm d_await dareq-sz     f/s f_await  aqu-sz  %util\n"
        + "dm-0             0.00      0.00     0.00   0.00    0.00     0.00    3.50     28.00     0.00   0.00    1.14     8.00    0.00      0.00     0.00   0.00    0.00     0.00    0.00    0.00    0.00   0.80\n"
        + "loop0            0.00      0.00     0.00   0.00    0.00     0.00    0.00      0.00     0.00   0.00    0.00     0.00    0.00      0.00     0.00   0.00    0.00     0.00    0.00    0.00    0.00   0.00\n"
        + "nvme0n1         12.50    512.00     0.00   0.00    0.32    40.96   45.00    900.00     2.00   4.26    0.75    20.00    0.00      0.00     0.00   0.00    0.00     0.00    2.50    0.40    0.05   2.10\n"
        + "pve-data         9.00    144.00     0.00   0.00    0.55    16.00   30.50    610.00     0.00   0.00    1.20    20.00    0.00      0.00     0.00   0.00    0.00     0.00    0.00    0.00    0.04   1.60\n"
        + "pve-data_tdata   0.00      0.00     0.00   0.00    0.00     0.00    0.00      0.00     0.00   0.00    0.00     0.00    0.00      0.00     0.00   0.00    0.00     0.00    0.00    0.00    0.00   0.00\n"
        + "pve-vm--100--disk--0 5.00  80.00     0.00   0.00    0.40    16.00   12.00    240.00     0.00   0.00    0.90    20.00    0.00      0.00     0.00   0.00    0.00     0.00    0.00    0.00    0.01   0.70\n"
        + "sda              2.00      8.50     0.00   0.00    4.10     4.25    0.00      0.00     0.00   0.00    0.00     0.00    0.00      0.00     0.00   0.00    0.00     0.00    0.00    0.00    0.01   0.90\n"
        + "zd0              1.00      4.00     0.00   0.00    0.20     4.00    1.00      4.00     0.00   0.00    0.20     4.00    0.00      0.00     0.00   0.00    0.00     0.00    0.00    0.00    0.00   0.10\n"
        + "\n";

    private static string Answer(string zpool, string iostat) =>
        (iostat.Length == 0 ? "iostat-absent\n" : "iostat-begin\n" + iostat + "iostat-end\n") + (zpool.Length == 0 ? "zpool-absent\n" : "zpool-begin\n" + zpool + "zpool-end\n");

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Parse_WhenTheNodeHasZfsAndIostat_ShouldGivePoolsInMillisecondsAndDisksInBytes", Parse_WhenTheNodeHasZfsAndIostat_ShouldGivePoolsInMillisecondsAndDisksInBytes),
            ("Parse_WhenSysstatIsOlder_ShouldReadTheColumnsByTheirNames", Parse_WhenSysstatIsOlder_ShouldReadTheColumnsByTheirNames),
            ("Parse_WhenAPoolIsIdle_ShouldGiveZeroOpsAndNoLatency", Parse_WhenAPoolIsIdle_ShouldGiveZeroOpsAndNoLatency),
            ("Parse_WhenManyDisks_ShouldKeepTheMostActiveOnesInNameOrder", Parse_WhenManyDisks_ShouldKeepTheMostActiveOnesInNameOrder),
            ("Parse_WhenNeitherToolAnswers_ShouldGiveNothingAndNoError", Parse_WhenNeitherToolAnswers_ShouldGiveNothingAndNoError),
            ("Parse_WhenIostatIsMissing_ShouldSayItAndStillGiveThePools", Parse_WhenIostatIsMissing_ShouldSayItAndStillGiveThePools),
            ("Parse_ShouldDropLoopsZvolsAndTheVolumesOfEachVm", Parse_ShouldDropLoopsZvolsAndTheVolumesOfEachVm));

        void Parse_WhenTheNodeHasZfsAndIostat_ShouldGivePoolsInMillisecondsAndDisksInBytes()
        {
            var reading = StorageIoParser.Parse(Answer(Zpool, Iostat));
            var rpool = reading.Items.Single(i => i.Name == "rpool");
            var nvme = reading.Items.Single(i => i.Name == "nvme0n1");

            Assert.Multiple(() =>
            {
                Assert.That(reading.IostatMissing, Is.False);
                Assert.That(rpool, Is.EqualTo(new LiveStorageMeasures
                {
                    Name = "rpool", Kind = LiveStorageKind.Pool, ReadOps = 42, WriteOps = 118, ReadBytes = 1286144, WriteBytes = 3702784, ReadLatencyMs = 0.412, WriteLatencyMs = 1.022
                }));
                Assert.That(reading.Items.Single(i => i.Name == "tank").ReadOps, Is.EqualTo(1902));
                Assert.That(nvme, Is.EqualTo(new LiveStorageMeasures
                {
                    Name = "nvme0n1", Kind = LiveStorageKind.Disk, ReadOps = 12.5, WriteOps = 45, ReadBytes = 512 * 1024, WriteBytes = 900 * 1024, ReadLatencyMs = 0.32, WriteLatencyMs = 0.75
                }));
                Assert.That(reading.Items.Single(i => i.Name == "pve-data").WriteLatencyMs, Is.EqualTo(1.2), "volume LVM sous son nom");
            });
        }

        void Parse_WhenSysstatIsOlder_ShouldReadTheColumnsByTheirNames()
        {
            // sysstat 11 (Debian 9): "Device:" header, columns in another order, no discard columns.
            const string old =
                "Linux 4.15.18-30-pve (pve0) \t10/23/2026 \t_x86_64_\t(8 CPU)\n\n"
                + "Device:         rrqm/s   wrqm/s     r/s     w/s    rkB/s    wkB/s avgrq-sz avgqu-sz   await r_await w_await  svctm  %util\n"
                + "sda               0.00     1.00   10.00   20.00   160.00   400.00    37.33     0.02    1.10    0.50    1.40   0.30   0.90\n\n";

            var disk = StorageIoParser.Parse(Answer("", old)).Items.Single();

            Assert.That(disk, Is.EqualTo(new LiveStorageMeasures
            {
                Name = "sda", Kind = LiveStorageKind.Disk, ReadOps = 10, WriteOps = 20, ReadBytes = 160 * 1024, WriteBytes = 400 * 1024, ReadLatencyMs = 0.5, WriteLatencyMs = 1.4
            }));
        }

        void Parse_WhenAPoolIsIdle_ShouldGiveZeroOpsAndNoLatency()
        {
            const string idle = "rpool\t96864862208\t401135493120\t0\t0\t0\t0\t-\t-\t-\t-\t-\t-\t-\t-\t-\t-\n";

            var pool = StorageIoParser.Parse(Answer(idle, "")).Items.Single();

            Assert.Multiple(() =>
            {
                Assert.That(pool.ReadOps, Is.Zero);
                Assert.That(pool.ReadBytes, Is.Zero);
                Assert.That(pool.ReadLatencyMs, Is.Null, "« - » : pas de mesure, pas un zéro");
                Assert.That(pool.WriteLatencyMs, Is.Null);
            });
        }

        void Parse_WhenManyDisks_ShouldKeepTheMostActiveOnesInNameOrder()
        {
            var rows = string.Concat(Enumerable.Range(0, 25).Select(i => $"sd{(char)('a' + i % 26)}  {i}.00  1.00  0.00  0.00  0.10  1.00  0.00  0.00  0.00  0.00  0.10  1.00  0.00\n"));
            var iostat = "Device r/s rkB/s rrqm/s %rrqm r_await rareq-sz w/s wkB/s wrqm/s %wrqm w_await wareq-sz %util\n" + rows;

            var names = StorageIoParser.Parse(Answer("", iostat)).Items.Select(i => i.Name).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(names, Has.Count.EqualTo(StorageIoParser.MaxDisks));
                Assert.That(names, Is.Ordered.Using<string>(StringComparer.Ordinal));
                Assert.That(names, Does.Contain("sdy").And.Not.Contain("sda"), "les moins actifs sont écartés");
            });
        }

        void Parse_WhenNeitherToolAnswers_ShouldGiveNothingAndNoError()
        {
            Assert.Multiple(() =>
            {
                Assert.That(StorageIoParser.Parse(Answer("", "")).Items, Is.Empty);
                Assert.That(StorageIoParser.Parse(Answer("", "")).IostatMissing, Is.True);
                Assert.That(StorageIoParser.Parse(null).Items, Is.Empty);
                Assert.That(StorageIoParser.Parse("n'importe quoi\nzpool-begin\nzpool-end\n").Items, Is.Empty);
            });
        }

        void Parse_WhenIostatIsMissing_ShouldSayItAndStillGiveThePools()
        {
            var reading = StorageIoParser.Parse(Answer(Zpool, ""));

            Assert.Multiple(() =>
            {
                Assert.That(reading.IostatMissing, Is.True, "infobulle « iostat absent du nœud »");
                Assert.That(reading.Items.Select(i => i.Name), Is.EqualTo(new[] { "rpool", "tank" }));
            });
        }

        void Parse_ShouldDropLoopsZvolsAndTheVolumesOfEachVm()
        {
            var names = StorageIoParser.Parse(Answer("", Iostat)).Items.Select(i => i.Name).ToList();

            Assert.That(names, Is.EqualTo(new[] { "dm-0", "nvme0n1", "pve-data", "sda" }),
                "ni loop0, ni zd0 (ZFS est lu par pool), ni pve-vm--100--disk--0 (Proxmox le donne par VM), ni _tdata");
        }
    }
}
