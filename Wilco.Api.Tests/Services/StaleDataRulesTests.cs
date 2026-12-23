using System.Globalization;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>"Data from …" banner of the dashboard, the Reports and Capacity.</summary>
[TestFixture]
public sealed class StaleDataRulesTests
{
    [Test]
    public void Banner_WhenASourceIsUnreachableOrSlow_ShouldSayWhichDataAndFromWhen()
    {
        var at = new DateTimeOffset(2026, 11, 18, 10, 5, 0, TimeSpan.Zero);
        var time = at.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
        var down = new InfraStatusDto { Id = "dc-1", Name = "Labo", Kind = EndpointKind.Pve, State = InfraState.Down };
        var names = StaleDataRules.UnreachableNames([down, down with { Id = "pbs", Name = "Atlas", Kind = EndpointKind.Pbs }, down with { Id = "ok", Name = "Prod", State = InfraState.Up }]);

        Assert.Multiple(() =>
        {
            Assert.That(names, Is.EqualTo(new[] { "Atlas", "Labo" }), "seuls les injoignables, rangés");
            Assert.That(StaleDataRules.Banner(at, names, slow: false), Does.Contain(time).And.Contain("Atlas, Labo").And.Contain("injoignable"));
            Assert.That(StaleDataRules.Banner(at, [], slow: true), Does.Contain(time).And.Contain("lente"), "délai dépassé sans panne");
            Assert.That(StaleDataRules.Banner(at, [], slow: false), Is.Null, "tout est frais : rien");
            Assert.That(StaleDataRules.Banner(null, [], slow: true), Is.Null, "jamais lu : pas d'heure à dire");
            Assert.That(StaleDataRules.Banner(null, ["Labo"], slow: false), Does.Contain("Labo").And.Not.Contain(time), "injoignable sans données d'avant");
            Assert.That(StaleDataRules.UnreachableNames(null), Is.Empty);
        });
    }
}
