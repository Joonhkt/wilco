using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Models;
using Entities.Settings;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     First launch, in Local mode as in production: the code is only read in the logs, never returned; "Finish"
///     creates the only admin and saves the branding; an installed database (wizard completed, or a database from before the wizard with an
///     account) never reopens the wizard, even after a restart, and no call creates a second admin.
/// </summary>
[TestFixture]
[ChangesAppName]
public sealed partial class FirstLaunchIntegrationTests
{
    private const string Password = "Bleu-Horizon-2026";
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);

    [Test]
    public async Task CheckCode_WhenItIsWrong_ShouldBeAuditedAsAFailure()
    {
        await using var factory = LocalFactory();
        var logs = new LogCapture();
        var api = Started(factory, logs);
        using var web = Web(api);

        await web.PostAsJsonAsync("/api/premier-lancement/code", new FirstLaunchCodeRequest { Code = "0000-0000" });

        await using var db = await api.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        var refused = await db.AuditLog.AsNoTracking().SingleAsync(a => a.Action == AuditActions.AccessDenied);
        Assert.That(refused.Success, Is.False);
    }

    [Test]
    public async Task FirstLaunch_WhenBaseIsEmpty_ShouldTakeTheLoggedCodeOnceAndCreateTheOnlyAdmin()
    {
        await using var factory = LocalFactory();
        var logs = new LogCapture();
        var api = Started(factory, logs);
        using var web = Web(api);

        var pending = await ReadAsync<bool>(await web.GetAsync("/api/premier-lancement"));
        var code = logs.Codes.Single();
        var wrong = await web.PostAsJsonAsync("/api/premier-lancement/code", new FirstLaunchCodeRequest { Code = "0000-0000" });
        var right = await web.PostAsJsonAsync("/api/premier-lancement/code", new FirstLaunchCodeRequest { Code = code.ToLowerInvariant() });
        var done = await web.PostAsJsonAsync("/api/premier-lancement", Request(code));
        var doneBody = await done.Content.ReadAsStringAsync();
        var account = (await ReadAsync<FirstLaunchResultDto>(done))!;
        var again = await web.PostAsJsonAsync("/api/premier-lancement", Request(code) with { Login = "intrus" });
        var codeAgain = await web.PostAsJsonAsync("/api/premier-lancement/code", new FirstLaunchCodeRequest { Code = code });
        var pendingAfter = await ReadAsync<bool>(await web.GetAsync("/api/premier-lancement"));

        using var admin = Client(api, "user:" + account.UserId, account.Login!, []);
        var access = await ReadAsync<EffectiveAccessDto>(await admin.GetAsync("/api/me/access"));
        var settings = await ReadAsync<List<SettingDto>>(await admin.GetAsync("/api/settings"));
        var brand = await api.CreateClient().GetFromJsonAsync<BrandDto>("/marque", ApiFactory.Json);
        var logo = await api.CreateClient().GetAsync("/marque/logo");
        await using var db = await api.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var users = await db.Users.AsNoTracking().ToListAsync();
        var admins = await db.RoleAssignments.AsNoTracking().Where(a => a.Profile == Profiles.AdminInfra).ToListAsync();

        Assert.Multiple(() =>
        {
            Assert.That(pending, Is.True, "base vide : assistant à faire");
            Assert.That(code, Does.Match("^[0-9A-Z]{4}-[0-9A-Z]{4}$"), "code écrit dans les journaux au démarrage");
            Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(right.StatusCode, Is.EqualTo(HttpStatusCode.OK), "saisie tolérante (minuscules)");
            Assert.That(done.StatusCode, Is.EqualTo(HttpStatusCode.OK), doneBody);
            Assert.That(doneBody, Does.Not.Contain(code).And.Not.Contain(code.Replace("-", "", StringComparison.Ordinal)), "le code ne sort jamais de l'API");
            Assert.That(doneBody, Does.Not.Contain(Password));
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "jamais un deuxième « Terminer »");
            Assert.That(codeAgain.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "code consommé, assistant fermé");
            Assert.That(pendingAfter, Is.False);
            Assert.That(users.Select(u => u.Login), Is.EqualTo(new[] { "jdupont" }), "un seul compte");
            Assert.That(users.Single().PasswordHash, Does.Not.Contain(Password));
            Assert.That(admins.Select(a => (a.PrincipalId, a.ScopeType)), Is.EqualTo(new[] { (account.UserId!, ScopeType.All) }), "un seul admin");
            Assert.That(access?.Roles, Does.Contain(UserRoles.Of(Capabilities.SettingsManage)), "tous les droits");
            Assert.That(Value(settings, IdentitySettings.AppName), Is.EqualTo("wilco Exemple"));
            Assert.That(Value(settings, SecuritySettings.PublicAddress), Is.EqualTo("https://wilco.example.com:8443"));
            Assert.That(Value(settings, SecuritySettings.WebHttpsMode), Is.EqualTo("auto"));
            Assert.That(Value(settings, InstallationSettings.TunnelOpen), Is.EqualTo("true"));
            Assert.That(Value(settings, InstallationSettings.TunnelAddress), Is.EqualTo("wss://wilco.example.com:7424/tunnel"));
            Assert.That(Value(settings, InterfaceSettings.Theme), Is.EqualTo("wilco"), "thème de base d'office");
            Assert.That(Value(settings, InterfaceSettings.Language), Is.EqualTo("en"));
            Assert.That(brand?.LogoStamp, Is.Not.Null);
            Assert.That(logo.Content.Headers.ContentType?.MediaType, Is.EqualTo("image/svg+xml"));
            Assert.That(logo.Headers.GetValues("Content-Security-Policy").Single(), Does.Contain("sandbox"));
        });

        // Restart on the same database: no more code in the logs, no more wizard.
        var restartLogs = new LogCapture();
        using var webAfter = Web(Started(factory, restartLogs));
        var pendingRestart = await ReadAsync<bool>(await webAfter.GetAsync("/api/premier-lancement"));
        Assert.Multiple(() =>
        {
            Assert.That(pendingRestart, Is.False);
            Assert.That(restartLogs.Codes, Is.Empty);
        });
    }

    /// <summary>White label: the wizard first offers the values of the installation preset, not those of the catalog.</summary>
    [Test]
    public async Task FirstLaunch_WhenAPresetIsGiven_ShouldProposeItsValuesAndNothingOnceInstalled()
    {
        var path = Path.Combine(Path.GetTempPath(), $"wilco-prereglages-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, """
            { "reglages": { "identite.nom": "Maison Test", "operations.nouvelle-vm.ip-debut": "50", "operations.nouvelle-vm.ip-fin": "149" } }
            """);
        try
        {
            await using var factory = new ApiFactory(settings: new Dictionary<string, string>
            {
                ["Authentication:Mode"] = "Local",
                ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key),
                ["Authentication:ReservedLogins"] = "admin",
                ["Wilco:SettingsPreset"] = path
            });
            var logs = new LogCapture();
            var api = Started(factory, logs);
            using var web = Web(api);

            var defaults = await ReadAsync<FirstLaunchDefaultsDto>(await web.GetAsync("/api/premier-lancement/valeurs"));
            _ = await web.PostAsJsonAsync("/api/premier-lancement", Request(logs.Codes.Single()));
            var afterwards = await web.GetAsync("/api/premier-lancement/valeurs");

            Assert.Multiple(() =>
            {
                Assert.That(defaults!.Name, Is.EqualTo("Maison Test"));
                Assert.That(defaults.Skins.Select(k => k.Id), Does.Contain("wilco"), "le thème de base est toujours proposé");
                Assert.That(afterwards.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "base installée : rien n'est plus donné");
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>First installation wizard: with Entra ID, the provider is stored (secret in the vault) and the local fallback account exists anyway.</summary>
    [Test]
    public async Task FirstLaunch_WhenEntraIsChosen_ShouldStoreTheProviderAndStillCreateTheFallbackAccount()
    {
        await using var factory = LocalFactory();
        var logs = new LogCapture();
        var api = Started(factory, logs);
        using var web = Web(api);
        var code = logs.Codes.Single();
        var entra = new SignInProviderRequest
        {
            Kind = SignInProviderKind.Entra, ButtonName = "Microsoft", Tenant = "contoso.onmicrosoft.com", ClientId = "11111111-2222-3333-4444-555555555555",
            Secret = "secret-du-client-entra"
        };

        var done = await web.PostAsJsonAsync("/api/premier-lancement",
            Request(code) with
            {
                SignIn = FirstLaunchSignIn.Entra, Provider = entra, HttpsMode = "off", TrustedProxies = "10.0.0.5", RemoteConnectors = false, TunnelAddress = "",
                PresetJson = """{ "reglages": { "identite.nom": "Nom du préréglage" } }"""
            });
        var body = await done.Content.ReadAsStringAsync();
        var account = (await ReadAsync<FirstLaunchResultDto>(done))!;
        using var admin = Client(api, "user:" + account.UserId, account.Login!, []);
        var methodsResponse = await admin.GetAsync("/api/signin-methods");
        var methodsBody = await methodsResponse.Content.ReadAsStringAsync();
        var methods = await ReadAsync<SignInMethodsDto>(methodsResponse);
        var settings = await ReadAsync<List<SettingDto>>(await admin.GetAsync("/api/settings"));

        Assert.Multiple(() =>
        {
            Assert.That(done.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
            Assert.That(methods?.Providers.Select(p => (p.Kind, p.ButtonName, p.HasSecret)), Is.EqualTo(new[] { (SignInProviderKind.Entra, "Microsoft", true) }));
            Assert.That(methodsBody, Does.Not.Contain("secret-du-client-entra"), "le secret ne sort jamais de l'API");
            Assert.That(methods?.LocalAccountCount, Is.EqualTo(1), "le compte local de secours existe toujours");
            Assert.That(Value(settings, SecuritySettings.WebHttpsMode), Is.EqualTo("off"));
            Assert.That(Value(settings, SecuritySettings.WebTrustedProxies), Is.EqualTo("10.0.0.5"));
            Assert.That(Value(settings, InstallationSettings.TunnelOpen), Is.EqualTo("false"));
            Assert.That(Value(settings, IdentitySettings.AppName), Is.EqualTo("wilco Exemple"), "le choix de l'assistant l'emporte sur le préréglage");
        });
    }

    /// <summary>A refused sign-in setting stops everything before the first write: no account, no provider, and the code remains usable.</summary>
    [Test]
    public async Task FirstLaunch_WhenTheProviderIsRefused_ShouldCreateNothingAndKeepTheCodeUsable()
    {
        await using var factory = LocalFactory();
        var logs = new LogCapture();
        var api = Started(factory, logs);
        using var web = Web(api);
        var code = logs.Codes.Single();

        var refused = await web.PostAsJsonAsync("/api/premier-lancement",
            Request(code) with { SignIn = FirstLaunchSignIn.Entra, Provider = new SignInProviderRequest { Kind = SignInProviderKind.Entra, ButtonName = "Microsoft" } });
        var bad = await web.PostAsJsonAsync("/api/premier-lancement",
            Request(code) with { PresetJson = "pas du json" });
        var pending = await ReadAsync<bool>(await web.GetAsync("/api/premier-lancement"));
        var accepted = await web.PostAsJsonAsync("/api/premier-lancement", Request(code));
        await using var db = await api.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(bad.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "préréglages illisibles : refusés avant toute écriture");
            Assert.That(pending, Is.True);
            Assert.That(accepted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(db.SignInProviders.Count(), Is.Zero);
        });
    }

    [Test]
    public async Task FirstLaunch_WhenTheFirstAdminGivesTheAdminRole_ShouldNotWaitForASecondAdmin()
    {
        // Admin rules (AdminLossRules, AdminGainRules): the first admin is the only one; there is nobody to confirm.
        await using var factory = LocalFactory();
        var logs = new LogCapture();
        var api = Started(factory, logs);
        using var web = Web(api);
        _ = await web.GetAsync("/api/premier-lancement");
        var account = (await ReadAsync<FirstLaunchResultDto>(await web.PostAsJsonAsync("/api/premier-lancement", Request(logs.Codes.Single()))))!;
        using var admin = Client(api, "user:" + account.UserId, account.Login!, []);

        var created = await ReadAsync<TemporaryPasswordDto>(await admin.PostAsJsonAsync("/api/rights/users",
            new UserUpsertRequest { Login = "mdurand", DisplayName = "M. Durand" }, ApiFactory.Json));
        var grant = await admin.PostAsJsonAsync("/api/rights/assignments",
            new AssignmentRequest { PrincipalType = PrincipalType.User, PrincipalId = created!.User.Id, Profile = Profiles.AdminInfra }, ApiFactory.Json);
        await using var db = await api.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var admins = await db.RoleAssignments.AsNoTracking().Where(a => a.Profile == Profiles.AdminInfra).Select(a => a.PrincipalId).ToListAsync();

        Assert.Multiple(() =>
        {
            Assert.That(grant.StatusCode, Is.EqualTo(HttpStatusCode.OK), "seul admin : fait tout de suite, pas de demande");
            Assert.That(admins, Is.EquivalentTo(new[] { account.UserId, created.User.Id }));
        });
    }

    [Test]
    public async Task FirstLaunch_WhenBaseAlreadyHasAnAccount_ShouldNeverOpenNorCreateASecondAdmin()
    {
        await using var factory = LocalFactory();
        var first = Started(factory, new LogCapture());
        // Database from before the wizard: a local account exists, without the first launch marker.
        await using (var db = await first.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            db.Users.Add(new UserRow { Id = "ancien", Login = "ancien.admin", DisplayName = "Ancien admin", CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        var logs = new LogCapture();
        var api = Started(factory, logs);
        using var web = Web(api);
        var pending = await ReadAsync<bool>(await web.GetAsync("/api/premier-lancement"));
        var verify = await web.PostAsJsonAsync("/api/premier-lancement/code", new FirstLaunchCodeRequest { Code = "0000-0000" });
        var complete = await web.PostAsJsonAsync("/api/premier-lancement", Request("0000-0000"));
        await using var check = await api.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var users = await check.Users.CountAsync();
        var assignments = await check.RoleAssignments.CountAsync();

        Assert.Multiple(() =>
        {
            Assert.That(pending, Is.False, "base installée : jamais d'assistant");
            Assert.That(logs.Codes, Is.Empty, "aucun code écrit");
            Assert.That(verify.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(complete.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(users, Is.EqualTo(1));
            Assert.That(assignments, Is.Zero);
        });
    }

    [Test]
    public async Task FirstLaunch_WhenTooManyWrongCodes_ShouldWriteANewCodeAndRefuseTheOldOne()
    {
        await using var factory = LocalFactory();
        var logs = new LogCapture();
        var api = Started(factory, logs);
        using var web = Web(api);
        _ = await web.GetAsync("/api/premier-lancement");
        var old = logs.Codes.Single();

        HttpResponseMessage? last = null;
        for (var i = 0; i < global::Entities.Services.FirstLaunchRules.MaxAttempts; i++)
            last = await web.PostAsJsonAsync("/api/premier-lancement/code", new FirstLaunchCodeRequest { Code = "0000-0000" });
        var oldRefused = await web.PostAsJsonAsync("/api/premier-lancement/code", new FirstLaunchCodeRequest { Code = old });
        var renewed = logs.Codes[^1];
        var newAccepted = await web.PostAsJsonAsync("/api/premier-lancement/code", new FirstLaunchCodeRequest { Code = renewed });
        var lastBody = await last!.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(logs.Codes, Has.Count.EqualTo(2), "un nouveau code dans les journaux");
            Assert.That(renewed, Is.Not.EqualTo(old));
            Assert.That(lastBody, Does.Not.Contain(renewed));
            Assert.That(oldRefused.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "l'ancien ne vaut plus");
            Assert.That(newAccepted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task FirstLaunch_WhenCalledWithoutTheWebToken_ShouldBeRefused()
    {
        await using var factory = LocalFactory();
        var api = Started(factory, new LogCapture());
        using var anonymous = api.CreateClient();
        using var person = Client(api, "user:x", "x", [UserRoles.DevOps]);
        var refusedAnonymous = (await anonymous.GetAsync("/api/premier-lancement")).StatusCode;
        var refusedPerson = (await person.PostAsJsonAsync("/api/premier-lancement", Request("0000-0000"))).StatusCode;

        Assert.Multiple(() =>
        {
            Assert.That(refusedAnonymous, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(refusedPerson, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task FirstLaunch_WhenDevMode_ShouldNeverBePending()
    {
        await using var factory = new ApiFactory(roles: UserRoles.WilcoWeb);
        var logs = new LogCapture();
        using var web = Started(factory, logs).CreateClient();
        var pending = await ReadAsync<bool>(await web.GetAsync("/api/premier-lancement"));

        Assert.Multiple(() =>
        {
            Assert.That(pending, Is.False, "mode Dev : connexion automatique, jamais d'assistant");
            Assert.That(logs.Codes, Is.Empty);
        });
    }

    private static ApiFactory LocalFactory() => new(settings: new Dictionary<string, string>
    {
        ["Authentication:Mode"] = "Local",
        ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key),
        ["Authentication:ReservedLogins"] = "admin"
    });

    /// <summary>API started on the factory's database, its logs captured (a new host = a restart).</summary>
    private static WebApplicationFactory<Program> Started(ApiFactory factory, LogCapture logs)
    {
        var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<ILoggerProvider>(logs)));
        _ = host.Services;
        return host;
    }

    private static HttpClient Web(WebApplicationFactory<Program> api) => Client(api, "service:web", "web", [UserRoles.WilcoWeb]);

    private static HttpClient Client(WebApplicationFactory<Program> api, string subject, string name, string[] roles)
    {
        var client = api.CreateClient();
        var now = DateTime.UtcNow;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = LocalAuth.Issuer,
            Audience = LocalAuth.Audience,
            Claims = new Dictionary<string, object> { ["sub"] = subject, ["preferred_username"] = name, ["roles"] = roles },
            NotBefore = now,
            IssuedAt = now,
            Expires = now + LocalAuth.TokenLifetime,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(_Key), SecurityAlgorithms.HmacSha256)
        }));
        return client;
    }

    private static FirstLaunchRequest Request(string code) => new()
    {
        Code = code, Name = "wilco Exemple", Language = "en", Login = "jdupont", Password = Password, PublicAddress = "https://wilco.example.com:8443",
        HttpsMode = "auto", RemoteConnectors = true, TunnelAddress = "wss://wilco.example.com:7424/tunnel",
        LogoBase64 = Convert.ToBase64String("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 32 32\"><rect width=\"32\" height=\"32\"/></svg>"u8.ToArray())
    };

    private static string? Value(IEnumerable<SettingDto>? settings, SettingDefinition definition) => settings?.Single(s => s.Key == definition.Key).Value;

    private static async Task<T?> ReadAsync<T>(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json)) is { } body ? body.Data : default;

    /// <summary>Logs of the first launch service: the installation codes written, in order.</summary>
    private sealed partial class LogCapture : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _Messages = new();

        public IReadOnlyList<string> Codes =>
            [.. _Messages.Select(m => CodeRegex().Match(m)).Where(m => m.Success).Select(m => m.Groups[1].Value)];

        public ILogger CreateLogger(string categoryName) => categoryName == typeof(FirstLaunchService).FullName ? new Logger(_Messages) : NullLogger;

        public void Dispose()
        {
        }

        private static readonly ILogger NullLogger = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

        [GeneratedRegex("code d'installation ([0-9A-Z]{4}-[0-9A-Z]{4})")]
        private static partial Regex CodeRegex();

        private sealed class Logger(ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                messages.Enqueue(formatter(state, exception));
        }
    }
}
