using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class AiConversationRulesTests
{
    [Test]
    public void ByCause_WhenSameAlertAskedSeveralTimes_ShouldGiveOneLineWithTheLatestAndAllIds()
    {
        var start = new DateTimeOffset(2026, 11, 6, 10, 0, 0, TimeSpan.Zero);
        AiConversationSummaryDto Row(long id, string subject, int minutes) =>
            new() { Id = id, Subject = subject, Kind = "Alerte", TargetName = "app-demo1", DatacenterName = "Labo", CreatedAt = start.AddMinutes(minutes) };

        var groups = AiConversationRules.ByCause([Row(1, "Stockage rempli", 0), Row(2, "stockage rempli", 5), Row(3, "Stockage rempli", 9), Row(4, "Disque lent", 7)]);

        Assert.Multiple(() =>
        {
            Assert.That(groups.Select(g => (g.Latest.Id, g.Count)), Is.EqualTo(new[] { (3L, 3), (4L, 1) }));
            Assert.That(groups[0].Ids, Is.EqualTo(new[] { 3L, 2L, 1L }));
        });
    }
}
