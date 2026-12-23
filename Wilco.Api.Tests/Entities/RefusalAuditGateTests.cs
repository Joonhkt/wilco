using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class RefusalAuditGateTests
{
    private static readonly DateTimeOffset _Start = new(2026, 10, 15, 8, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan _Minute = TimeSpan.FromMinutes(1);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Admit_WhenManyCallersHitANewKeyAtOnce_ShouldAuditOnlyOne", Admit_WhenManyCallersHitANewKeyAtOnce_ShouldAuditOnlyOne),
            ("Admit_WhenALoopRefusesManyTimesInAWindow_ShouldAuditTheFirstOnlyThenSayHowManyWereGrouped", Admit_WhenALoopRefusesManyTimesInAWindow_ShouldAuditTheFirstOnlyThenSayHowManyWereGrouped),
            ("Admit_WhenTheKeyDiffers_ShouldAuditEachKeyOnItsOwn", Admit_WhenTheKeyDiffers_ShouldAuditEachKeyOnItsOwn),
            ("Admit_WhenThousandsOfAddressesPassAndTheirWindowsEnd_ShouldStillAdmitANewOne", Admit_WhenThousandsOfAddressesPassAndTheirWindowsEnd_ShouldStillAdmitANewOne));

        // <summary>Two simultaneous refusals on a new key write only one audit row (the GetOrAdd factory can run twice).</summary>
        void Admit_WhenManyCallersHitANewKeyAtOnce_ShouldAuditOnlyOne()
        {
            var gate = new RefusalAuditGate();
            const int keys = 300, callers = 8;
            var audited = new int[keys];
            using var barrier = new Barrier(callers);
            var threads = Enumerable.Range(0, callers).Select(_ => new Thread(() =>
            {
                for (var k = 0; k < keys; k++)
                {
                    barrier.SignalAndWait();
                    if (gate.Admit($"10.0.{k}|jeton-inconnu", _Start, _Minute) is not null)
                        Interlocked.Increment(ref audited[k]);
                }
            })).ToList();
            threads.ForEach(t => t.Start());
            threads.ForEach(t => t.Join());

            Assert.That(audited, Is.All.EqualTo(1));
        }

        void Admit_WhenALoopRefusesManyTimesInAWindow_ShouldAuditTheFirstOnlyThenSayHowManyWereGrouped()
        {
            var gate = new RefusalAuditGate();

            var first = gate.Admit("10.0.0.9|sans-jeton", _Start, _Minute);
            var grouped = Enumerable.Range(1, 99).Select(i => gate.Admit("10.0.0.9|sans-jeton", _Start.AddMilliseconds(i * 100), _Minute)).ToList();
            var next = gate.Admit("10.0.0.9|sans-jeton", _Start + _Minute, _Minute);
            var after = gate.Admit("10.0.0.9|sans-jeton", _Start + _Minute + TimeSpan.FromSeconds(1), _Minute);

            Assert.Multiple(() =>
            {
                Assert.That(first, Is.EqualTo(0));
                Assert.That(grouped, Is.All.Null, "comptés, pas audités");
                Assert.That(next, Is.EqualTo(99), "la fenêtre suivante dit combien ont été regroupés");
                Assert.That(after, Is.Null);
            });
        }

        void Admit_WhenTheKeyDiffers_ShouldAuditEachKeyOnItsOwn()
        {
            var gate = new RefusalAuditGate();

            Assert.Multiple(() =>
            {
                Assert.That(gate.Admit("10.0.0.9|sans-jeton", _Start, _Minute), Is.EqualTo(0));
                Assert.That(gate.Admit("10.0.0.9|jeton-inconnu", _Start, _Minute), Is.EqualTo(0));
                Assert.That(gate.Admit("10.0.0.10|sans-jeton", _Start, _Minute), Is.EqualTo(0));
            });
        }

        void Admit_WhenThousandsOfAddressesPassAndTheirWindowsEnd_ShouldStillAdmitANewOne()
        {
            var gate = new RefusalAuditGate();
            for (var i = 0; i < 1500; i++)
                gate.Admit($"10.0.{i / 256}.{i % 256}|debit", _Start, _Minute);

            Assert.That(gate.Admit("10.9.9.9|debit", _Start + TimeSpan.FromMinutes(2), _Minute), Is.EqualTo(0));
        }
    }
}

