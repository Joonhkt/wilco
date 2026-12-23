using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Wilco.Portail.Tests;

[TestFixture]
public sealed class ServicesSyncTests
{
    private string _Base = "";

    [SetUp]
    public void Preparer()
    {
        _Base = Path.Combine(Path.GetTempPath(), "portail-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_Base);
    }

    [TearDown]
    public void Nettoyer()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_Base, true);
    }

    private WebApplication Construire(bool avecEcrans)
    {
        var builder = WebApplication.CreateBuilder();
        var reglages = ReglagesPortail.Lire(builder.Configuration.GetSection("Portail")) with { DossierSession = Path.Combine(_Base, "session") };
        if (avecEcrans)
            EcransPortail.Ajouter(builder, reglages);
        ServicesSync.Ajouter(builder.Services, reglages, Path.Combine(_Base, "portail.db"));
        return builder.Build();
    }

    [Test]
    public async Task ServeurSync_WhenScreensAreOff_ShouldResolve()
    {
        await using var app = Construire(avecEcrans: false);
        Assert.Multiple(() =>
        {
            Assert.That(app.Services.GetRequiredService<ServeurSync>(), Is.Not.Null);
            Assert.That(app.Services.GetRequiredService<LienSync>(), Is.Not.Null);
        });
    }

    [Test]
    public async Task ServeurSync_WhenScreensAreOn_ShouldShareTheSingleThemeInstance()
    {
        await using var app = Construire(avecEcrans: true);
        var themes = app.Services.GetServices<ThemeActifPortail>().ToList();
        Assert.Multiple(() =>
        {
            Assert.That(app.Services.GetRequiredService<ServeurSync>(), Is.Not.Null);
            Assert.That(themes, Has.Count.EqualTo(1));
        });
    }
}
