using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Etat;

/// <summary>State of wilco with N connectors: each enrolled connector has its room, named, with its datacenters, and nothing overlaps.</summary>
[TestFixture]
public sealed class EtatWilcoSchemaTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 3, 10, 0, 0, TimeSpan.Zero);

    private static EtatConnecteurFaits Faits(int n, bool connected = true) =>
        new($"c{n}", $"Prod {n}", [$"dc-{n}b", $"dc-{n}a"], connected, "1.0.0", connected ? _Now.AddHours(-2) : null, connected ? null : _Now.AddMinutes(-10), _Now.AddDays(30), $"10.0.0.{n}");

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(3)]
    [TestCase(6)]
    public void ConnectorPieces_WhenNEnrolledConnectors_ShouldGiveNPiecesAndNBoxesThatDoNotOverlap(int count)
    {
        var pieces = EtatWilcoSchema.ConnectorPieces(Enumerable.Range(1, count).Select(n => Faits(n)), _Now);
        var boxes = EtatWilcoSchema.ConnectorBoxes(pieces.Count);
        var (width, _, _) = EtatWilcoSchema.Of(count);
        Assert.Multiple(() =>
        {
            Assert.That(pieces, Has.Count.EqualTo(count));
            Assert.That(boxes, Has.Count.EqualTo(count));
            Assert.That(pieces.Select(p => p.Id).Distinct().Count(), Is.EqualTo(count));
            Assert.That(boxes.All(b => b.X >= 0 && b.X + b.W <= width), Is.True, "tout tient dans le schéma");
            for (var i = 1; i < boxes.Count; i++)
                Assert.That(boxes[i].X, Is.GreaterThanOrEqualTo(boxes[i - 1].X + boxes[i - 1].W + EtatWilcoSchema.Gap), "ni chevauchement ni contact");
        });
    }

    [Test]
    public void ConnectorPieces_WhenEnrolled_ShouldCarryNameDatacentersVersionUptimeAndTunnelState()
    {
        var pieces = EtatWilcoSchema.ConnectorPieces([Faits(2, connected: false), Faits(1)], _Now);
        Assert.Multiple(() =>
        {
            Assert.That(pieces.Select(p => p.Name), Is.EqualTo(new[] { "Prod 1", "Prod 2" }), "triés par nom");
            Assert.That(pieces[0].Datacenters, Is.EqualTo(new[] { "dc-1a", "dc-1b" }));
            Assert.That(pieces[0].Version, Is.EqualTo("1.0.0"));
            Assert.That(pieces[0].UptimeSeconds, Is.EqualTo(7200));
            Assert.That(pieces[0].Level, Is.EqualTo(EtatNiveau.Ok));
            Assert.That(pieces[1].Level, Is.EqualTo(EtatNiveau.Down), "tunnel coupé");
            Assert.That(pieces[1].UptimeSeconds, Is.Null);
            Assert.That(pieces[1].LastContact, Is.EqualTo(_Now.AddMinutes(-10)));
        });
    }

    [Test]
    public void Of_WhenManyConnectors_ShouldWidenTheSchemaAndCenterTheRow()
    {
        var (narrow, _, _) = EtatWilcoSchema.Of(1);
        var (wide, ox, rowX0) = EtatWilcoSchema.Of(6);
        Assert.Multiple(() =>
        {
            Assert.That(narrow, Is.EqualTo(EtatWilcoSchema.BaseWidth));
            Assert.That(wide, Is.GreaterThan(EtatWilcoSchema.BaseWidth));
            Assert.That(ox, Is.EqualTo((wide - EtatWilcoSchema.BaseWidth) / 2));
            Assert.That(rowX0 * 2 + 6 * EtatWilcoSchema.ConnectorWidth + 5 * EtatWilcoSchema.Gap, Is.EqualTo(wide).Within(1));
        });
    }

    [TestCase(new string[0], "")]
    [TestCase(new[] { "a" }, "a")]
    [TestCase(new[] { "a", "b" }, "a, b")]
    [TestCase(new[] { "a", "b", "c", "d" }, "a, b +2")]
    public void DatacentersText_WhenMoreThanShown_ShouldAddTheRemainingCount(string[] datacenters, string expected) =>
        Assert.That(EtatWilcoSchema.DatacentersText(datacenters), Is.EqualTo(expected));
}
