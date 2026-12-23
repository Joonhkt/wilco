using System.Globalization;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class ReportMailOutcomeTests
{
    private static string InCulture(string name, Func<string> read)
    {
        var before = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo(name);
            return read();
        }
        finally
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = before;
        }
    }

    // API shutdown during the send: the exception came out without writing the outcome, the slot's line stayed "running" forever.
    [Test]
    public async Task OfAsync_WhenTheSendThrowsWhileTheApiStops_ShouldStillGiveAFailedOutcome()
    {
        Exception? logged = null;

        var (outcome, figures) = await ReportMailOutcome.OfAsync(() => throw new OperationCanceledException("arrêt"), ex => logged = ex);

        Assert.Multiple(() =>
        {
            Assert.That(outcome, Is.EqualTo(ReportMailOutcome.Failed("arrêt")));
            Assert.That(figures, Is.EqualTo("{}"));
            Assert.That(logged, Is.InstanceOf<OperationCanceledException>());
        });
    }

    [Test]
    public async Task OfAsync_WhenTheSendEnds_ShouldGiveItsOutcomeAndFigures()
    {
        var result = await ReportMailOutcome.OfAsync(() => Task.FromResult((ReportMailOutcome.Sent, "{\"a\":1}")), _ => Assert.Fail("aucune erreur"));

        Assert.That(result, Is.EqualTo((ReportMailOutcome.Sent, "{\"a\":1}")));
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Display_WhenCodeIsStored_ShouldFollowTheCultureOfTheReader", Display_WhenCodeIsStored_ShouldFollowTheCultureOfTheReader),
            ("Display_WhenOldTextIsStored_ShouldReturnItUnchanged", Display_WhenOldTextIsStored_ShouldReturnItUnchanged),
            ("SentValues_WhenChecked_ShouldAcceptTheCodeAndTheOldFrenchText", SentValues_WhenChecked_ShouldAcceptTheCodeAndTheOldFrenchText));

        void Display_WhenCodeIsStored_ShouldFollowTheCultureOfTheReader()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InCulture("fr-FR", () => ReportMailOutcome.Display(ReportMailOutcome.Sent)), Is.EqualTo("envoyé"));
                Assert.That(InCulture("en-US", () => ReportMailOutcome.Display(ReportMailOutcome.Sent)), Is.EqualTo("sent"));
                Assert.That(InCulture("en-US", () => ReportMailOutcome.Display(ReportMailOutcome.Failed("SMTP down"))), Is.EqualTo("failed: SMTP down"));
                Assert.That(InCulture("fr-FR", () => ReportMailOutcome.Display(ReportMailOutcome.Skipped("pas de destinataire"))), Is.EqualTo("non envoyé : pas de destinataire"));
            });
        }

        void Display_WhenOldTextIsStored_ShouldReturnItUnchanged() =>
            Assert.That(ReportMailOutcome.Display("échec : délai dépassé"), Is.EqualTo("échec : délai dépassé"));

        void SentValues_WhenChecked_ShouldAcceptTheCodeAndTheOldFrenchText() =>
            Assert.That(ReportMailOutcome.SentValues, Is.EquivalentTo(new[] { "sent", "envoyé" }));
    }
}
