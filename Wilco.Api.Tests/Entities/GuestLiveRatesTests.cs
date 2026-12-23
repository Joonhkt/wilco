using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class GuestLiveRatesTests
{
    private static readonly DateTimeOffset _T0 = new(2026, 10, 7, 12, 0, 0, TimeSpan.Zero);

    private static GuestLiveDto Sample(double seconds, NicCounters[]? nics = null, DiskCounters[]? disks = null) => new()
    {
        ReadAt = _T0.AddSeconds(seconds), DisksSupported = true, Nics = nics ?? [], Disks = disks ?? []
    };

    private static readonly (string? tap, string? expected)[] NicKey_WhenTapNameGiven_ShouldGiveTheVmInterfaceCases =
    [
        ("tap150011i0", "net0"),
        ("tap100i2", "net2"),
        ("tap100i10", "net10"),
        ("veth200i0", null),
        ("fwln100i0", null),
        (null, null),
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("NicKey_WhenTapNameGiven_ShouldGiveTheVmInterface", NicKey_WhenTapNameGiven_ShouldGiveTheVmInterface),
            ("Iops_WhenValueGiven_ShouldBeAWholeNumber", Iops_WhenValueGiven_ShouldBeAWholeNumber),
            ("Disks_WhenTwoSamples_ShouldGiveIopsAndThroughput", Disks_WhenTwoSamples_ShouldGiveIopsAndThroughput),
            ("Nics_WhenAnInterfaceIsAdded_ShouldMeasureTheOthersAndWaitForTheNewOne", Nics_WhenAnInterfaceIsAdded_ShouldMeasureTheOthersAndWaitForTheNewOne),
            ("Disks_WhenFirstSampleOrNewDisk_ShouldGiveNoRate", Disks_WhenFirstSampleOrNewDisk_ShouldGiveNoRate),
            ("Nics_WhenTwoSamples_ShouldDivideTheDifferenceByTheElapsedTime", Nics_WhenTwoSamples_ShouldDivideTheDifferenceByTheElapsedTime),
            ("Nics_WhenCounterWentBackAfterARestart_ShouldGiveNoRate", Nics_WhenCounterWentBackAfterARestart_ShouldGiveNoRate),
            ("Disks_WhenAnyCounterWentBack_ShouldGiveNoRateAtAll", Disks_WhenAnyCounterWentBack_ShouldGiveNoRateAtAll),
            ("Nics_WhenFirstSample_ShouldGiveNoRate", Nics_WhenFirstSample_ShouldGiveNoRate),
            ("Nics_WhenSameInstant_ShouldGiveNoRate", Nics_WhenSameInstant_ShouldGiveNoRate),
            ("Total_WhenReadAndWriteKnown_ShouldAddThem", Total_WhenReadAndWriteKnown_ShouldAddThem),
            ("Total_WhenNothingKnown_ShouldBeNull", Total_WhenNothingKnown_ShouldBeNull));

        void NicKey_WhenTapNameGiven_ShouldGiveTheVmInterface()
        {
            var fautes = new List<string>();
            foreach (var (tap, expected) in NicKey_WhenTapNameGiven_ShouldGiveTheVmInterfaceCases)
            {
                try { Check(tap, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({tap}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? tap, string? expected)
            {
                Assert.That(GuestLiveRates.NicKey(tap), Is.EqualTo(expected));
            }
        }

        void Iops_WhenValueGiven_ShouldBeAWholeNumber()
        {
            var fautes = new List<string>();
            foreach (var (value, expected) in Iops_WhenValueGiven_ShouldBeAWholeNumberCases)
            {
                try { Check(value, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({value}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(double? value, string expected)
            {
                Assert.That(GuestLiveRates.Iops(value).Replace(' ', ' ').Replace(' ', ' '), Is.EqualTo(expected));
            }
        }

        void Disks_WhenTwoSamples_ShouldGiveIopsAndThroughput()
        {
            var before = Sample(0, disks: [new DiskCounters("scsi0", 100, 50, 4096, 8192)]);
            var now = Sample(4, disks: [new DiskCounters("scsi0", 500, 90, 4096 + 40960, 8192)]);

            var rate = GuestLiveRates.Disks(before, now).Single();

            Assert.Multiple(() =>
            {
                Assert.That(rate.ReadIops, Is.EqualTo(100));
                Assert.That(rate.WriteIops, Is.EqualTo(10));
                Assert.That(rate.ReadPerSecond, Is.EqualTo(10240));
                Assert.That(rate.WritePerSecond, Is.EqualTo(0));
            });
        }

        void Nics_WhenAnInterfaceIsAdded_ShouldMeasureTheOthersAndWaitForTheNewOne()
        {
            var before = Sample(0, [new NicCounters("net0", 0, 0)]);
            var now = Sample(2, [new NicCounters("net10", 50, 50), new NicCounters("net0", 400, 200), new NicCounters("net2", 10, 10)]);

            var rates = GuestLiveRates.Nics(before, now);

            Assert.Multiple(() =>
            {
                Assert.That(rates.Select(r => r.Key), Is.EqualTo(new[] { "net0", "net2", "net10" }), "ordre naturel");
                Assert.That(rates[0], Is.EqualTo(new NicRate("net0", 200, 100)));
                Assert.That(rates[1], Is.EqualTo(new NicRate("net2", null, null)), "interface ajoutée : pas encore de débit");
            });
        }

        void Disks_WhenFirstSampleOrNewDisk_ShouldGiveNoRate()
        {
            var before = Sample(0, disks: [new DiskCounters("scsi0", 1, 1, 1, 1)]);
            var now = Sample(1, disks: [new DiskCounters("scsi1", 5, 5, 5, 5), new DiskCounters("scsi0", 2, 2, 2, 2)]);

            var rates = GuestLiveRates.Disks(before, now);

            Assert.Multiple(() =>
            {
                Assert.That(GuestLiveRates.Disks(null, now).All(r => r.ReadIops is null), Is.True);
                Assert.That(rates.Select(r => r.Key), Is.EqualTo(new[] { "scsi0", "scsi1" }));
                Assert.That(rates[1].ReadIops, Is.Null);
            });
        }

        void Nics_WhenTwoSamples_ShouldDivideTheDifferenceByTheElapsedTime()
        {
            var before = Sample(0, [new NicCounters("net0", 1000, 2000)]);
            var now = Sample(5, [new NicCounters("net0", 6000, 2500)]);

            var rates = GuestLiveRates.Nics(before, now);

            Assert.That(rates.Single(), Is.EqualTo(new NicRate("net0", 1000, 100)));
        }

        void Nics_WhenCounterWentBackAfterARestart_ShouldGiveNoRate()
        {
            var before = Sample(0, [new NicCounters("net0", 900_000, 500_000)]);
            var now = Sample(5, [new NicCounters("net0", 1_200, 800)]);

            Assert.That(GuestLiveRates.Nics(before, now).Single(), Is.EqualTo(new NicRate("net0", null, null)));
        }

        void Disks_WhenAnyCounterWentBack_ShouldGiveNoRateAtAll()
        {
            var before = Sample(0, disks: [new DiskCounters("scsi0", 100, 50, 4096, 8192)]);
            var now = Sample(4, disks: [new DiskCounters("scsi0", 120, 10, 5000, 9000)]);

            Assert.That(GuestLiveRates.Disks(before, now).Single(), Is.EqualTo(new DiskRate("scsi0", null, null, null, null)));
        }

        void Nics_WhenFirstSample_ShouldGiveNoRate()
        {
            var rates = GuestLiveRates.Nics(null, Sample(0, [new NicCounters("net0", 1000, 2000)]));

            Assert.That(rates.Single(), Is.EqualTo(new NicRate("net0", null, null)));
        }

        void Nics_WhenSameInstant_ShouldGiveNoRate()
        {
            var before = Sample(3, [new NicCounters("net0", 0, 0)]);

            Assert.That(GuestLiveRates.Nics(before, before with { Nics = [new NicCounters("net0", 10, 10)] }).Single().InPerSecond, Is.Null);
        }

        void Total_WhenReadAndWriteKnown_ShouldAddThem() =>
            Assert.That(GuestLiveRates.Total(new DiskRate("scsi0", 40, 25, 1_000_000, 500_000)), Is.EqualTo(((double?)65, (double?)1_500_000)));

        void Total_WhenNothingKnown_ShouldBeNull() =>
            Assert.That(GuestLiveRates.Total(new DiskRate("scsi0", null, null, null, null)), Is.EqualTo(((double?)null, (double?)null)));
    }

    private static readonly (double? value, string expected)[] Iops_WhenValueGiven_ShouldBeAWholeNumberCases =
    [
        (null, "—"),
        (0.0, "0"),
        (0.2, "< 1"),
        (0.6, "< 1"),
        (1.4, "1"),
        (12.4, "12"),
        (1250.0, "1 250"),
    ];
}
