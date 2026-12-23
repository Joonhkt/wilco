using Entities.Models;
using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Unreachable block: the items kept from the previous block never duplicate those the pass has just read.</summary>
[TestFixture]
public sealed class HealthUnreachableRulesTests
{
    [Test]
    public void CarryNeDoublePasLesPointsGlobaux()
    {
        var down = new DateTimeOffset(2026, 11, 18, 10, 0, 0, TimeSpan.Zero);
        var unreachable = new HealthFindingDto { Severity = HealthSeverity.Critical, Category = "Datacenter", Title = "Labo injoignable", Check = HealthCheckIds.DatacenterUnreachable };
        var gatus = new HealthFindingDto { Severity = HealthSeverity.Warning, Category = "Gatus", Title = "Gatus arrêté", Check = "gatus-down" };
        var ram = new HealthFindingDto { Severity = HealthSeverity.Warning, Category = "Nœud", Title = "RAM de pve1", Check = "node-ram", Subject = "pve1" };
        var previous = new HealthSectionDto
        {
            Kind = HealthSectionKind.Datacenter, Id = "labo", Name = "Labo", StartedAt = down.AddHours(-2), FinishedAt = down.AddHours(-2), Findings = [ram, gatus with { Title = "Gatus arrêté (avant)" }]
        };

        // First datacenter unreachable: the pass rereads the application's items (Gatus) afresh; the previous ones are not added to them.
        var first = HealthUnreachableRules.Carry([unreachable, gatus], previous, down);
        var second = HealthUnreachableRules.Carry([unreachable, gatus], previous with { Findings = first, FinishedAt = down }, down);

        Assert.Multiple(() =>
        {
            Assert.That(first.Count(f => f.Check == "gatus-down"), Is.EqualTo(1), "un seul point Gatus, lu à neuf");
            Assert.That(first.Single(f => f.Check == "gatus-down").DataAt, Is.Null, "pas marqué « données du » : il vient d'être lu");
            Assert.That(first.Single(f => f.Check == "node-ram").DataAt, Is.EqualTo(previous.FinishedAt), "le point du bloc, lui, est gardé");
            Assert.That(second.Count(f => f.Check == "gatus-down"), Is.EqualTo(1), "toujours un seul au deuxième passage");
            Assert.That(second.Count, Is.EqualTo(3));
        });
    }

    [Test]
    public void CarryNeGardePasUnPointDApplicationResoluDepuis()
    {
        var down = new DateTimeOffset(2026, 11, 18, 10, 0, 0, TimeSpan.Zero);
        var unreachable = new HealthFindingDto { Severity = HealthSeverity.Critical, Category = "Datacenter", Title = "Labo injoignable", Check = HealthCheckIds.DatacenterUnreachable };
        var gatus = new HealthFindingDto { Severity = HealthSeverity.Warning, Category = "Gatus", Title = "Gatus arrêté", Check = HealthCheckIds.GatusDown };
        var ram = new HealthFindingDto { Severity = HealthSeverity.Warning, Category = "Nœud", Title = "RAM de pve1", Check = "node-ram", Subject = "pve1" };
        var previous = new HealthSectionDto
        {
            Kind = HealthSectionKind.Datacenter, Id = "labo", Name = "Labo", StartedAt = down.AddHours(-2), FinishedAt = down.AddHours(-2), Findings = [unreachable, ram, gatus]
        };

        // Gatus is back: the pass no longer rereads it, the old item is not carried over (it would wrongly be marked "data from …").
        var carried = HealthUnreachableRules.Carry([unreachable], previous, down, HealthCheckIds.AppWide);

        Assert.Multiple(() =>
        {
            Assert.That(carried.Any(f => f.Check == HealthCheckIds.GatusDown), Is.False, "un point d'application résolu n'est pas reporté");
            Assert.That(carried.Single(f => f.Check == "node-ram").DataAt, Is.EqualTo(previous.FinishedAt), "le point du bloc est gardé");
        });
    }
}
