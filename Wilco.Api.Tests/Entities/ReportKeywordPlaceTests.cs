using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Keywords created from the report mail: "Where" = a datacenter gives only the figures of that datacenter, or is not offered.</summary>
[TestFixture]
public sealed class ReportKeywordPlaceTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 19, 6, 0, 0, TimeSpan.Zero);

    private static ReportView View() => new()
    {
        Now = _Now,
        Data = new ReportDataDto
        {
            Datacenters = [new ReportPlaceDto("dc1", "Paris", false), new ReportPlaceDto("dc2", "Lyon", false)],
            Packages = 15, PackagesByDatacenter = new Dictionary<string, int> { ["dc1"] = 10, ["dc2"] = 5 }, Operations = 142
        }
    };

    private static ReportKeywordDto Keyword(ReportMeasure measure, string? where) => new() { Name = "mesure", Measure = measure, Where = where };

    [Test]
    public void Created_WhenPackagesWithPlace_ShouldCountThatDatacenter()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ReportKeywordRules.Created(View(), Keyword(ReportMeasure.Packages, "dc2")).Number, Is.EqualTo(5));
            Assert.That(ReportKeywordRules.Created(View(), Keyword(ReportMeasure.Packages, null)).Number, Is.EqualTo(15));
            Assert.That(ReportKeywordRules.Created(View(), Keyword(ReportMeasure.Packages, "dc9")).Text, Is.EqualTo("—"), "datacenter sans lecture : pas de chiffre inventé");
        });
    }

    [Test]
    public void Created_WhenOperationsWithPlace_ShouldDescribeTheWholeFleet()
    {
        var withPlace = ReportKeywordRules.Created(View(), Keyword(ReportMeasure.Operations, "dc1"));
        var without = ReportKeywordRules.Created(View(), Keyword(ReportMeasure.Operations, null));

        Assert.Multiple(() =>
        {
            Assert.That(ReportKeywordRules.UsesPlace(ReportMeasure.Operations), Is.False);
            Assert.That(ReportKeywordRules.UsesPlace(ReportMeasure.Packages), Is.True);
            Assert.That(withPlace.Number, Is.EqualTo(142));
            Assert.That(withPlace.Description, Is.EqualTo(without.Description), "la description ne cite pas un datacenter que le chiffre ignore");
        });
    }
}
