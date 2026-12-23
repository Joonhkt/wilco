using Entities.Resources;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Etat;

/// <summary>Audit chain summary for the State page: changed key apart, breaks of both tables listed, bounded.</summary>
[TestFixture]
public sealed class EtatWilcoChainTests
{
    private static AuditChainReport Report(params AuditChainBreakItem[] breaks) =>
        new(breaks.Length == 0, 0, 10, 1, null, breaks.FirstOrDefault()?.Kind, breaks.FirstOrDefault()?.Id)
        {
            Breaks = breaks, BreakCount = breaks.Length, KeyChangedCount = breaks.Count(b => b.Kind == AuditChainBreak.KeyChanged)
        };

    [Test]
    public void Bilan_WhenOnlyAKeyChangeRun_ShouldRaiseTheKeyAlertWithoutTheBrokenChainOne()
    {
        var result = new AuditChainVerification(Report(new AuditChainBreakItem(AuditChainBreak.KeyChanged, 1, null, 988)), Report());

        var bilan = EtatWilcoService.Bilan(result);

        Assert.That(bilan, Is.EqualTo(new EtatChaine(false, null, KeyChanged: true, OtherBreaks: false)));
    }

    [Test]
    public void Bilan_WhenKeyChangeThenALinkBreak_ShouldPointTheChainAlertAtTheLinkLine()
    {
        var result = new AuditChainVerification(
            Report(new AuditChainBreakItem(AuditChainBreak.KeyChanged, 1, null, 988), new AuditChainBreakItem(AuditChainBreak.Link, 989, null)), Report());

        var bilan = EtatWilcoService.Bilan(result);

        Assert.That(bilan, Is.EqualTo(new EtatChaine(false, 989, KeyChanged: true, OtherBreaks: true)));
    }

    [Test]
    public void Ruptures_WhenBothTablesBreak_ShouldListTheLogFirstThenOutcomesWithinTheLimit()
    {
        var result = new AuditChainVerification(
            Report(new AuditChainBreakItem(AuditChainBreak.Modified, 3, null), new AuditChainBreakItem(AuditChainBreak.Link, 7, null)),
            Report(new AuditChainBreakItem(AuditChainBreak.Unchained, 2, null, 4)));

        var all = EtatWilcoService.Ruptures(result, 10);
        var two = EtatWilcoService.Ruptures(result, 2);

        Assert.Multiple(() =>
        {
            Assert.That(all.Select(r => (r.Outcomes, r.Kind, r.Line, r.Count)), Is.EqualTo(new[]
            {
                (false, AuditChainBreak.Modified, (long?)3, 1L), (false, AuditChainBreak.Link, (long?)7, 1L), (true, AuditChainBreak.Unchained, (long?)2, 4L)
            }));
            Assert.That(two, Has.Count.EqualTo(2));
        });
    }

    // The "key changed" break is a diagnosis by deduction (rows from before the key that no longer verify): row modification
    // and changed key cannot be told apart, the label says so.
    [Test]
    public void KeyChangedLabel_WhenShownToTheAdmin_ShouldNotClaimThatTheKeyChangedForSure()
    {
        var fr = Messages.ResourceManager.GetString(nameof(Messages.Health_AuditKey_Changed), System.Globalization.CultureInfo.GetCultureInfo("fr"));
        var en = Messages.ResourceManager.GetString(nameof(Messages.Health_AuditKey_Changed), System.Globalization.CultureInfo.GetCultureInfo("en"));
        Assert.Multiple(() =>
        {
            Assert.That(fr, Does.Contain("changée ou lignes modifiées"));
            Assert.That(en, Does.Contain("key changed or rows edited"));
        });
    }
}
