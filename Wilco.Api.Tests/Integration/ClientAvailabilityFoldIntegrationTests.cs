using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Two simultaneous reads of the same client count the erased days only once in the month's average.</summary>
[TestFixture]
public sealed class ClientAvailabilityFoldIntegrationTests
{
    private ApiFactory _Factory = null!;
    private IDbContextFactory<WilcoDbContext> _Contexts = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakeMetzAsync();
        _Contexts = _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Factory.DisposeAsync();

    [Test]
    public async Task FoldAndPurgeAsync_WhenReadSimultaneously_ShouldCountEachErasedDayOnce()
    {
        var code = "fold-" + Guid.NewGuid().ToString("N");
        var old = new DateOnly(2026, 3, 10);
        await using (var db = await _Contexts.CreateDbContextAsync())
        {
            for (var i = 0; i < 5; i++)
                db.ClientServiceDays.Add(new ClientServiceDayRow { ClientCode = code, MonitorId = 7, Day = old.AddDays(i), Uptime = 1, ReadAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
            ClientAvailabilityFolder.FoldAndPurgeAsync(_Contexts, code, new DateOnly(2026, 4, 1), new DateOnly(2026, 1, 1), CancellationToken.None))));

        await using var check = await _Contexts.CreateDbContextAsync();
        var month = await check.ClientServiceMonths.AsNoTracking().SingleAsync(r => r.ClientCode == code);
        Assert.Multiple(async () =>
        {
            Assert.That(month.Count, Is.EqualTo(5));
            Assert.That(month.Sum, Is.EqualTo(5));
            Assert.That(await check.ClientServiceDays.CountAsync(r => r.ClientCode == code), Is.Zero);
        });
    }
}
