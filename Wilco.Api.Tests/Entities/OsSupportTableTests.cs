using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class OsSupportTableTests
{
    private static readonly DateOnly _Today = new(2026, 10, 31);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Cycles_WhenDefault_ShouldReadWindowsClientDatesFromTheTable", Cycles_WhenDefault_ShouldReadWindowsClientDatesFromTheTable),
            ("Support_WhenSoonThreshold_ShouldCountInDaysForEverySystem", Support_WhenSoonThreshold_ShouldCountInDaysForEverySystem),
            ("Cycles_WhenBadLinesOrUnknownProduct_ShouldIgnoreThemOrBeNull", Cycles_WhenBadLinesOrUnknownProduct_ShouldIgnoreThemOrBeNull),
            ("IsLocal_WhenLocalOrEndOfLifeDateProduct_ShouldTellThem", IsLocal_WhenLocalOrEndOfLifeDateProduct_ShouldTellThem),
            ("System_WhenWindows10Client_ShouldUseTheLocalProduct", System_WhenWindows10Client_ShouldUseTheLocalProduct));

        void Cycles_WhenDefault_ShouldReadWindowsClientDatesFromTheTable()
        {
            var cycles = OsSupportTable.Cycles(OsSupportTable.Default, "windows-client")!;
            Assert.That(EndOfLifeRules.Status(cycles, "10", _Today)!.Date, Is.EqualTo(new DateOnly(2025, 10, 14)));
            Assert.That(OsSupportRules.Of(EndOfLifeRules.Status(cycles, "10", _Today), _Today, 90).State, Is.EqualTo(OsSupportState.Ended));
        }

        void Support_WhenSoonThreshold_ShouldCountInDaysForEverySystem()
        {
            var support = new SupportDto { State = SupportState.Supported, Date = _Today.AddDays(60) };
            Assert.That(SoftwareSheetRules.Support(support, _Today, 90), Is.Not.Null);
            Assert.That(SoftwareSheetRules.Support(support, _Today, 30), Is.Null);
        }

        void Cycles_WhenBadLinesOrUnknownProduct_ShouldIgnoreThemOrBeNull()
        {
            Assert.That(OsSupportTable.Cycles("pfsense 2.7 fini; n'importe quoi; pfsense 2.8 31/12/2027", "pfsense")!.Select(c => c.Cycle), Is.EqualTo(new[] { "2.7" }));
            Assert.That(OsSupportTable.Cycles("pfsense 2.7 fini", "truenas-core"), Is.Null);
        }

        void IsLocal_WhenLocalOrEndOfLifeDateProduct_ShouldTellThem()
        {
            Assert.That(OsSupportTable.IsLocal("pfsense"), Is.True);
            Assert.That(OsSupportTable.IsLocal("opnsense"), Is.False);
        }

        void System_WhenWindows10Client_ShouldUseTheLocalProduct()
        {
            var system = SoftwareCatalog.System(new GuestOsRelease("windows", "10.0.19045", "Microsoft Windows 10 Pro"), null, [])!.Value;
            Assert.That((system.Known.EndOfLife, system.Cycle), Is.EqualTo(("windows-client", "10")));
        }
    }
}
