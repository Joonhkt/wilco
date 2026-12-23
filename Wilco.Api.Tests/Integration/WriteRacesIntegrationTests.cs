using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Modules.Grafana;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Read-then-write operations on the database run at the same time on the same key (muting a vulnerability, a person's preference, Grafana
///     push memory, logo): no call fails and a single row remains.
/// </summary>
[TestFixture]
public sealed class WriteRacesIntegrationTests
{
    private const int Parallel = 8;

    private ApiFactory _Factory = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp() => _Factory = new ApiFactory();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Factory.DisposeAsync();

    private IDbContextFactory<WilcoDbContext> Contexts => _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();

    private static AppUser NewUser()
    {
        var id = "user:" + Guid.NewGuid().ToString("N")[..10];
        return new AppUser(id, id[5..] + "@example.com", [], null, null);
    }

    private static Task Together(Func<Task> call) => Task.WhenAll(Enumerable.Range(0, Parallel).Select(_ => Task.Run(call)));

    [Test]
    public async Task Mute_WhenTwoConcurrent_ShouldKeepOne()
    {
        var service = _Factory.Services.GetRequiredService<IVulnerabilityService>();
        var request = new VulnerabilityMuteRequest
        {
            Kind = VulnerabilityMuteKind.Package, Value = "paquet-" + Guid.NewGuid().ToString("N")[..8], Reason = "revue",
            ReviewOn = DateOnly.FromDateTime(DateTime.Today).AddDays(2)
        };

        await Together(() => service.MuteAsync(NewUser(), request, CancellationToken.None));

        await using var db = await Contexts.CreateDbContextAsync();
        Assert.That(await db.VulnerabilityMutes.CountAsync(m => m.Value == request.Value), Is.EqualTo(1));
    }

    [Test]
    public async Task SnapshotBeforeUpdate_WhenSetTogether_ShouldKeepOneRow()
    {
        var service = _Factory.Services.GetRequiredService<ISnapshotBeforeUpdateService>();
        var user = NewUser();
        var wanted = !global::Entities.Services.SnapshotBeforeUpdatePreference.Default;

        await Together(() => service.SetAsync(user, wanted, CancellationToken.None));

        await using var db = await Contexts.CreateDbContextAsync();
        Assert.That(await db.UserSnapshotBeforeUpdates.CountAsync(r => r.OwnerId == user.Id), Is.EqualTo(1));
    }

    [Test]
    public async Task TileStyle_WhenSetTogether_ShouldKeepOneRow()
    {
        var service = _Factory.Services.GetRequiredService<ITileStyleService>();
        var user = NewUser();

        await Together(() => service.SetAsync(user, 2, true, CancellationToken.None));

        await using var db = await Contexts.CreateDbContextAsync();
        Assert.That(await db.UserTileStyles.CountAsync(r => r.OwnerId == user.Id), Is.EqualTo(1));
    }

    [Test]
    public async Task Theme_WhenSetMineTogether_ShouldKeepOneRow()
    {
        var service = _Factory.Services.GetRequiredService<IThemeService>();
        var user = NewUser();

        await Together(() => service.SetMineAsync(user, global::Entities.Services.BuiltInThemes.All[0].Id, CancellationToken.None));

        await using var db = await Contexts.CreateDbContextAsync();
        Assert.That(await db.UserThemes.CountAsync(r => r.OwnerId == user.Id), Is.EqualTo(1));
    }

    [Test]
    public async Task GrafanaPush_WhenTwoConcurrent_ShouldWriteTheMemoryOnce()
    {
        await using (var db = await Contexts.CreateDbContextAsync())
            await db.AppSettings.Where(s => s.Key == GrafanaService.RowKey).ExecuteDeleteAsync();
        var grafana = Substitute.For<IGrafanaClient>();
        grafana.IsConfigured.Returns(true);
        grafana.PushAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(1L);
        var service = new GrafanaService(grafana, Substitute.For<IGrafanaTokenStore>(), Contexts, TimeProvider.System, NullLogger<GrafanaService>.Instance);

        await Together(() => service.PushAsync(CancellationToken.None));

        await using var check = await Contexts.CreateDbContextAsync();
        Assert.That(await check.AppSettings.CountAsync(s => s.Key == GrafanaService.RowKey), Is.EqualTo(1));
    }

    [Test]
    public async Task Logo_WhenSetTogether_ShouldKeepOneRowAndServeIt()
    {
        var service = _Factory.Services.GetRequiredService<IBrandService>();
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

        await Together(() => service.SetLogoAsync(png, NewUser(), CancellationToken.None));

        await using var db = await Contexts.CreateDbContextAsync();
        Assert.Multiple(async () =>
        {
            Assert.That(await db.BrandAssets.CountAsync(), Is.EqualTo(1));
            Assert.That((await service.LogoAsync(CancellationToken.None))?.Content, Is.EqualTo(png));
        });
    }
}
