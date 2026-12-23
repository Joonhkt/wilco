using Entities.Models;

using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Task reads: what is cached never passes from one scope to another.</summary>
[TestFixture]
public sealed class TaskQueryServiceTests
{
    [Test]
    public void GuestLife_WhenTwoScopesShareCache_ShouldNotLeakMaskedText()
    {
        var wholeA = TaskQueryService.GuestLifeKey("dc1", 100, false, true, true, "user:alice");
        var wholeB = TaskQueryService.GuestLifeKey("dc1", 100, false, true, true, "user:bob");
        var limitedC = TaskQueryService.GuestLifeKey("dc1", 100, false, true, false, "user:carol");
        var limitedD = TaskQueryService.GuestLifeKey("dc1", 100, false, true, false, "user:dave");

        Assert.Multiple(() =>
        {
            Assert.That(wholeA, Is.EqualTo(wholeB), "qui lit tout le datacenter voit le même texte");
            Assert.That(limitedC, Is.Not.EqualTo(wholeA), "le compte limité ne reçoit jamais l'entrée du compte complet");
            Assert.That(limitedC, Is.Not.EqualTo(limitedD), "deux comptes limités ne se partagent rien non plus (leurs propres tâches diffèrent)");
        });
    }

    [Test]
    public async Task Failures_WhenMoreThanCap_ShouldCountAll()
    {
        var endpoint = new DatacenterRecord { Id = "dc1", Name = "Labo", ApiUrl = "https://203.0.113.10:8006", TokenId = "wilco@pve!wilco", TokenSecret = "s" };
        var since = new DateTimeOffset(2026, 11, 3, 0, 0, 0, TimeSpan.Zero);
        var archive = Enumerable.Range(1, 5).Select(i => new TaskDto
        {
            Upid = $"UPID:pve1:0000000{i}:00000001:6A00000{i}:qmstart:10{i}:root@pam:", DatacenterId = "dc1", DatacenterName = "Labo", Node = "pve1", Type = "qmstart",
            StartedAt = since.AddHours(i), State = TaskState.Error
        }).ToList();
        var reads = 0;

        var failures = await TaskQueryService.ReadFailuresAsync(query =>
        {
            reads++;
            var rows = archive.Where(t => t.StartedAt > query.After && (query.Older is not { } cursor || t.StartedAt.ToUnixTimeSeconds() < cursor.Before
                                                                             || (t.StartedAt.ToUnixTimeSeconds() == cursor.Before && string.CompareOrdinal(t.Upid, cursor.Upid) < 0)))
                .OrderByDescending(t => t.StartedAt).ThenByDescending(t => t.Upid, StringComparer.Ordinal).Take(query.Limit).ToList();
            return Task.FromResult<IReadOnlyList<TaskDto>>(rows);
        }, [endpoint], since, pageSize: 2);

        Assert.Multiple(() =>
        {
            Assert.That(failures, Has.Count.EqualTo(5), "tous les échecs de la fenêtre, pas les 2 premiers de la tranche");
            Assert.That(failures.Select(f => f.Upid).Distinct().Count(), Is.EqualTo(5));
            Assert.That(reads, Is.GreaterThan(1), "l'archive est lue tranche après tranche");
        });
    }
}
