using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Contrats;

namespace Wilco.Portail.Tests;

/// <summary>
///     Screen test bench, shared by the tests: the portal in memory (test server, throwaway SQLite database, fixed clock, demo
///     identities allowed), its minimal browser, and the cleanup at the end.
/// </summary>
internal sealed class BancPortail : IAsyncDisposable
{
    private BancPortail(string dossier, WebApplication app, MagasinPortail magasin, HorlogeFixe horloge, Navigateur nav)
    {
        Dossier = dossier;
        App = app;
        Magasin = magasin;
        Horloge = horloge;
        Nav = nav;
    }

    /// <summary>Throwaway folder of the bench (database, session keys), erased at the end.</summary>
    public string Dossier { get; }

    public WebApplication App { get; }
    public MagasinPortail Magasin { get; }
    public HorlogeFixe Horloge { get; }
    public Navigateur Nav { get; }

    /// <summary><paramref name="reglages" />: "Portail:…" keys of the test (demo identities, time zone, contact); <paramref name="plus" />: services to override before startup.</summary>
    public static async Task<BancPortail> DemarrerAsync(DateTimeOffset debut, Dictionary<string, string?> reglages, Action<WebApplicationBuilder>? plus = null)
    {
        var dossier = Path.Combine(Path.GetTempPath(), "portail-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dossier);
        var magasin = new MagasinPortail(Path.Combine(dossier, "portail.db"));
        var horloge = new HorlogeFixe(debut);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>(reglages) { ["Portail:Identite:DemoAutorisee"] = "true" });
        var lus = ReglagesPortail.Lire(builder.Configuration.GetSection("Portail")) with { DossierSession = Path.Combine(dossier, "session") };
        builder.Services.AddSingleton(magasin);
        builder.Services.AddSingleton<TimeProvider>(horloge);
        EcransPortail.Ajouter(builder, lus);
        plus?.Invoke(builder);
        var app = builder.Build();
        EcransPortail.Utiliser(app, lus, RegleSync.Port, verifierPorts: false);
        await app.StartAsync();
        var http = app.GetTestClient();
        http.BaseAddress = new Uri("https://localhost");
        return new BancPortail(dossier, app, magasin, horloge, new Navigateur(http));
    }

    public async ValueTask DisposeAsync()
    {
        await App.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(Dossier, true);
    }
}
