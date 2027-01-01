using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Entities.Constants;
using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Connecteur.Coffre;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Vault recovery code: encrypted copy in the database, code shown once and never stored, restore after loss of the vault
///     (secrets and audit chain key), wrong code counted then lockout, new code that makes the old one useless, infra admin and arming.
/// </summary>
[TestFixture]
public sealed class CoffreSecoursIntegrationTests
{
    private static readonly AppUser Admin = new("dev-tester", "dev-tester@example.com", [UserRoles.DevOps], null, null);

    private static async Task<(ApiFactory Factory, HttpClient Client, string Datacenter)> ArmedAsync()
    {
        var factory = new ApiFactory();
        await factory.InitializeFakePveAsync();
        var client = factory.CreateClient();
        var dc = (await ApiFactory.CreateDatacenterAsync(client)).Id;
        await client.ArmAsync(dc);
        return (factory, client, dc);
    }

    private static async Task<string?> RowAsync(ApiFactory factory)
    {
        await using var db = await factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        return await db.CoffreSecours.AsNoTracking().Select(s => s.Value).FirstOrDefaultAsync();
    }

    private static async Task<CoffreSecoursCreeDto> CreateAsync(HttpClient client)
    {
        using var response = await client.PostAsync("/api/coffre/secours", null);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ApiResponse<CoffreSecoursCreeDto>>(ApiFactory.Json))!.Data!;
    }

    [Test]
    public async Task Create_WhenDone_ShouldShowTheCodeOnceAndNeverStoreAuditOrReturnItAgain()
    {
        var (factory, client, dc) = await ArmedAsync();
        await using var _ = factory;
        using var __ = client;

        var created = await CreateAsync(client);
        var row = await RowAsync(factory);
        var state = await client.GetStringAsync("/api/coffre/secours");
        var audit = await client.GetStringAsync($"/api/audit?action={AuditActions.VaultRescueCreate}");
        var bare = created.Code.Replace("-", "", StringComparison.Ordinal);
        var secret = factory.Services.GetRequiredService<ICoffreSecrets>().Lire(CleSecret.DuPointAcces(dc));

        Assert.Multiple(() =>
        {
            Assert.That(created.Code, Does.Match("^([A-HJKMNP-Z2-9]{5}-){4}[A-HJKMNP-Z2-9]{5}$"));
            Assert.That(created.State.Exists, Is.True);
            Assert.That(created.State.Secrets, Is.GreaterThanOrEqualTo(2), "jeton du datacenter et clé de l'audit au moins");
            Assert.That(row, Is.Not.Null);
            Assert.That(row, Does.Not.Contain(created.Code).And.Not.Contain(bare), "le code n'est jamais rangé en clair");
            Assert.That(row, Does.Not.Contain(secret!), "la copie est chiffrée");
            Assert.That(state, Does.Not.Contain(created.Code).And.Not.Contain(bare).And.Contain("\"exists\":true"), "l'état ne rend jamais le code");
            Assert.That(audit, Does.Contain(AuditActions.VaultRescueCreate).And.Not.Contain(created.Code).And.Not.Contain(bare), "audité sans le code");
        });
    }

    [Test]
    public async Task Create_WhenDone_ShouldRelaunchTheHealthOfTheFirstDatacenterSoTheMissingCodeWarningGoes()
    {
        var (factory, client, dc) = await ArmedAsync();
        await using var __ = factory;
        using var ___ = client;
        var sp = factory.Services;
        var health = Substitute.For<IHealthService>();
        var provider = Substitute.For<IServiceProvider>();
        provider.GetService(typeof(IHealthService)).Returns(health);
        using var secours = new CoffreSecoursService(sp.GetRequiredService<IDbContextFactory<WilcoDbContext>>(), sp.GetRequiredService<ICoffreSecrets>(),
            sp.GetRequiredService<CoffreTransfert>(), sp.GetRequiredService<AuditChainVault>(), sp.GetRequiredService<IEtatWilcoService>(),
            sp.GetRequiredService<IAuditService>(), sp.GetRequiredService<ISettingsService>(), TimeProvider.System, NullLogger<CoffreSecoursService>.Instance,
            sp.GetRequiredService<IDatacenterRepository>(), new HealthAfterChange(provider));

        await secours.CreerAsync(Admin, CancellationToken.None);

        health.Received(1).RefreshAfterChange(dc);
    }

    [Test]
    public async Task Create_WhenTheDatabaseRefusesTheRow_ShouldPutThePreviousDataKeyBackInTheVault()
    {
        var (factory, client, _) = await ArmedAsync();
        await using var __ = factory;
        using var ___ = client;
        var coffre = factory.Services.GetRequiredService<ICoffreSecrets>();
        var sp = factory.Services;
        await CreateAsync(client);
        var before = coffre.Lire(CoffreSecoursService.DataKey);
        var rowBefore = await RowAsync(factory);

        // Same service, but a database that refuses to write the row when creating a new code.
        var down = Substitute.For<IDbContextFactory<WilcoDbContext>>();
        down.CreateDbContextAsync(Arg.Any<CancellationToken>()).Returns<Task<WilcoDbContext>>(_ => throw new InvalidOperationException("base indisponible"));
        using var secours = new CoffreSecoursService(down, coffre, sp.GetRequiredService<CoffreTransfert>(), sp.GetRequiredService<AuditChainVault>(),
            sp.GetRequiredService<IEtatWilcoService>(), sp.GetRequiredService<IAuditService>(), sp.GetRequiredService<ISettingsService>(), TimeProvider.System,
            NullLogger<CoffreSecoursService>.Instance);
        Assert.That(async () => await secours.CreerAsync(Admin, CancellationToken.None), Throws.InstanceOf<InvalidOperationException>());
        var rowAfter = await RowAsync(factory);

        Assert.Multiple(() =>
        {
            Assert.That(coffre.Lire(CoffreSecoursService.DataKey), Is.EqualTo(before), "la clé d'avant est revenue au coffre");
            Assert.That(rowAfter, Is.EqualTo(rowBefore), "la ligne d'avant n'a pas bougé");
        });
    }

    [Test]
    public async Task Restore_WhenTheVaultWasLost_ShouldBringBackSecretsAndChainKeyAndClearTheKeyChangedAlert()
    {
        var (factory, client, dc) = await ArmedAsync();
        await using var _ = factory;
        using var __ = client;
        var coffre = factory.Services.GetRequiredService<ICoffreSecrets>();
        var chaine = factory.Services.GetRequiredService<AuditChainVault>();
        var etat = factory.Services.GetRequiredService<IEtatWilcoService>();
        var created = await CreateAsync(client);
        var secret = coffre.Lire(CleSecret.DuPointAcces(dc));
        var original = chaine.Key!.ToArray();

        // Loss of the vault: secrets and data key erased, new chain key drawn as at startup on an empty vault.
        coffre.Effacer(CleSecret.DuPointAcces(dc));
        coffre.Effacer(CoffreSecoursService.DataKey);
        chaine.RestaurerCle(RandomNumberGenerator.GetBytes(AuditChain.KeyLength));
        etat.RelireChaine();
        var lost = await etat.GetAsync(CancellationToken.None);
        var refreshed = await factory.Services.GetRequiredService<ICoffreSecours>().RafraichirAsync(CancellationToken.None);

        using var response = await client.PostAsJsonAsync("/api/coffre/secours/restaurer", new CoffreSecoursRestaurerRequest { Code = created.Code.ToLowerInvariant() });
        var restored = (await response.Content.ReadFromJsonAsync<ApiResponse<CoffreSecoursRestaureDto>>(ApiFactory.Json))!.Data;
        var after = await etat.GetAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(lost.Alerts.Select(a => a.Kind), Does.Contain(EtatAlerteKind.AuditKeyChanged), "clé perdue : l'alerte est là");
            Assert.That(refreshed, Is.False, "coffre sans clé de données : la copie d'avant n'est pas écrasée");
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(restored!.Restored, Is.GreaterThanOrEqualTo(1));
            Assert.That(restored.ChainKeyRestored, Is.True);
            Assert.That(coffre.Lire(CleSecret.DuPointAcces(dc)), Is.EqualTo(secret), "le jeton revient au coffre");
            Assert.That(chaine.Key, Is.EqualTo(original), "la clé de la chaîne revient");
            Assert.That(after.Alerts.Select(a => a.Kind), Does.Not.Contain(EtatAlerteKind.AuditKeyChanged), "l'alerte de clé changée tombe");
        });
    }

    /// <summary>One destination that cannot be read leaves its own secret aside, never the whole copy.</summary>
    [TestCase("""{"Addresses":null,"Terms":[]}""")]
    [TestCase("""{"Terms":[]}""")]
    [TestCase("""{"Addresses":[],"Terms":null}""")]
    [TestCase("{}")]
    [TestCase("null")]
    [TestCase("[]")]
    public async Task Restore_WhenOneDestinationCannotBeRead_ShouldLeaveOnlyThatSecretAside(string destination)
    {
        var (factory, client, dc) = await ArmedAsync();
        await using var _ = factory;
        using var __ = client;
        var other = (await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test)).Id;
        var coffre = factory.Services.GetRequiredService<ICoffreSecrets>();
        var created = await CreateAsync(client);
        var kept = coffre.Lire(CleSecret.DuPointAcces(other));
        await using (var db = await factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            var row = await db.CoffreSecours.SingleAsync();
            var line = JsonSerializer.Deserialize<CoffreSecoursLigne>(row.Value)!;
            var key = Convert.FromBase64String(coffre.Lire(CoffreSecoursService.DataKey)!);
            var copy = JsonSerializer.Deserialize<Dictionary<string, string>>(CoffreSecoursCrypto.Open(key, Convert.FromBase64String(line.Copy))!)!;
            copy[$"Destination:{CleSecret.DuPointAcces(dc).Texte}"] = destination;
            row.Value = JsonSerializer.Serialize(line with { Copy = Convert.ToBase64String(CoffreSecoursCrypto.Seal(key, JsonSerializer.SerializeToUtf8Bytes(copy))) });
            await db.SaveChangesAsync();
        }

        coffre.Effacer(CleSecret.DuPointAcces(dc));
        coffre.Effacer(CleSecret.DuPointAcces(other));
        using var response = await client.PostAsJsonAsync("/api/coffre/secours/restaurer", new CoffreSecoursRestaurerRequest { Code = created.Code });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        var restored = (await response.Content.ReadFromJsonAsync<ApiResponse<CoffreSecoursRestaureDto>>(ApiFactory.Json))!.Data!;
        Assert.Multiple(() =>
        {
            Assert.That(restored.SetAside, Is.EqualTo(1));
            Assert.That(coffre.Lire(CleSecret.DuPointAcces(dc)), Is.Null.Or.Empty);
            Assert.That(coffre.Lire(CleSecret.DuPointAcces(other)), Is.EqualTo(kept).And.Not.Empty);
        });
    }

    // Whole way of a repair: vault gone with the key of the audit, API restarted, nobody armed yet. Writes are refused only while the audit
    // cannot be written: a lost key must not close arming, which the restore asks for.
    [Test]
    public async Task Restore_WhenTheApiRestartsWithoutItsVault_ShouldLetProductionBeArmedAndTheAuditKeyComeBack()
    {
        var (factory, client, dc) = await ArmedAsync();
        await using var _ = factory;
        using var __ = client;
        var created = await CreateAsync(client);
        var original = factory.Services.GetRequiredService<AuditChainVault>().Key!.ToArray();
        // Same database and same master key, another data folder: an empty vault.
        await using var restarted = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["ConnectionStrings:Wilco"] = factory.ConnectionString,
            ["Encryption:MasterKey"] = factory.Services.GetRequiredService<IConfiguration>()["Encryption:MasterKey"]!
        });
        await restarted.InitializeFakePveAsync();
        using var again = restarted.CreateClient();
        var chain = restarted.Services.GetRequiredService<AuditChainVault>();
        var lost = chain.Key!.ToArray();

        await again.ArmAsync(dc);
        using var response = await again.PostAsJsonAsync("/api/coffre/secours/restaurer", new CoffreSecoursRestaurerRequest { Code = created.Code });
        var restored = (await response.Content.ReadFromJsonAsync<ApiResponse<CoffreSecoursRestaureDto>>(ApiFactory.Json))!;

        Assert.Multiple(() =>
        {
            Assert.That(lost, Is.Not.EqualTo(original), "the key was lost");
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), restored.Error?.Message);
            Assert.That(restored.Data?.ChainKeyRestored, Is.True);
            Assert.That(chain.Key, Is.EqualTo(original));
            Assert.That(async () => await restarted.Services.GetRequiredService<IAuditService>().EnsureWritableAsync(CancellationToken.None), Throws.Nothing);
        });
    }

    [Test]
    public async Task Restore_WhenTheCodeIsWrong_ShouldRefuseCountAndLockAfterTheSetting()
    {
        await using var factory = new ApiFactory();
        var secours = factory.Services.GetRequiredService<ICoffreSecours>();
        var created = await secours.CreerAsync(Admin, CancellationToken.None);
        var wrong = CoffreSecoursCrypto.Generate();

        var refusals = new List<int>();
        for (var i = 0; i < 5; i++)
            refusals.Add((await Refusal(() => secours.RestaurerAsync(Admin, wrong, CancellationToken.None))).StatusCode);
        var rightButLocked = await Refusal(() => secours.RestaurerAsync(Admin, created.Code, CancellationToken.None));
        var state = await secours.EtatAsync(CancellationToken.None);
        var malformed = await Refusal(() => secours.RestaurerAsync(Admin, "abc", CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(refusals.Take(4), Is.All.EqualTo(StatusCodes.Status400BadRequest), "code faux : refusé et compté");
            Assert.That(refusals[4], Is.EqualTo(StatusCodes.Status403Forbidden), "5e code faux (réglage par défaut) : bloqué (refus d'armement, comme un verrou)");
            Assert.That(rightButLocked.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden), "même le bon code attend la fin du blocage");
            Assert.That(state.LockedUntil, Is.Not.Null);
            Assert.That(malformed.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
        });
    }

    [Test]
    public async Task Create_WhenRegenerated_ShouldMakeTheOldCodeUseless()
    {
        await using var factory = new ApiFactory();
        var secours = factory.Services.GetRequiredService<ICoffreSecours>();
        var first = await secours.CreerAsync(Admin, CancellationToken.None);
        var second = await secours.CreerAsync(Admin, CancellationToken.None);

        var old = await Refusal(() => secours.RestaurerAsync(Admin, first.Code, CancellationToken.None));
        var fresh = await secours.RestaurerAsync(Admin, second.Code, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(second.Code, Is.Not.EqualTo(first.Code));
            Assert.That(old.StatusCode, Is.EqualTo(StatusCodes.Status400BadRequest), "l'ancien code n'ouvre plus rien");
            Assert.That(fresh.ChainKeyRestored, Is.False, "coffre intact : la clé est déjà la bonne");
        });
    }

    [Test]
    public async Task Create_WhenTheVaultLostASecret_ShouldKeepItInTheNewCopy()
    {
        var (factory, client, dc) = await ArmedAsync();
        await using var _ = factory;
        using var __ = client;
        var coffre = factory.Services.GetRequiredService<ICoffreSecrets>();
        var key = CleSecret.DuPointAcces(dc);
        var token = coffre.Lire(key);
        await CreateAsync(client);
        coffre.Effacer(key);

        var second = await CreateAsync(client);
        await factory.Services.GetRequiredService<ICoffreSecours>().RestaurerAsync(Admin, second.Code, CancellationToken.None);

        Assert.That(coffre.Lire(key), Is.EqualTo(token));
    }

    [Test]
    public async Task Create_WhenTheVaultCannotOpenTheOldCopy_ShouldNameTheLossAndWaitForItsAcceptance()
    {
        var (factory, client, dc) = await ArmedAsync();
        await using var _ = factory;
        using var __ = client;
        var coffre = factory.Services.GetRequiredService<ICoffreSecrets>();
        var secours = factory.Services.GetRequiredService<ICoffreSecours>();
        var key = CleSecret.DuPointAcces(dc);
        await CreateAsync(client);
        var row = await RowAsync(factory);
        coffre.Effacer(key);
        coffre.Effacer(CoffreSecoursService.DataKey);

        var refused = await Refusal(() => secours.CreerAsync(Admin, CancellationToken.None));
        var otherWord = await Refusal(() => secours.CreerAsync(Admin, CancellationToken.None, "autre"));
        var rowAfter = await RowAsync(factory);
        var accepted = await secours.CreerAsync(Admin, CancellationToken.None, refused.Context);

        Assert.Multiple(() =>
        {
            Assert.That(refused.Code, Is.EqualTo(ApiErrorCodes.RescueCopyWouldBeLost));
            Assert.That(refused.Message, Does.Contain(key.Texte), "le secret perdu est nommé");
            Assert.That(otherWord.Code, Is.EqualTo(ApiErrorCodes.RescueCopyWouldBeLost));
            Assert.That(rowAfter, Is.EqualTo(row), "l'ancienne copie n'a pas bougé");
            Assert.That(accepted.Code, Is.Not.Empty);
        });
    }

    [TestCase(UserRoles.Proxmox)]
    [TestCase(UserRoles.Support)]
    public async Task Api_WhenNotAnInfraAdmin_ShouldRefuseStateCreateAndRestore(string role)
    {
        await using var factory = new ApiFactory(roles: role);
        using var client = factory.CreateClient();

        using var state = await client.GetAsync("/api/coffre/secours");
        using var create = await client.PostAsync("/api/coffre/secours", null);
        using var restore = await client.PostAsJsonAsync("/api/coffre/secours/restaurer", new CoffreSecoursRestaurerRequest { Code = "x" });

        Assert.Multiple(() =>
        {
            Assert.That(state.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(create.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(restore.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task Create_WhenNotArmed_ShouldBeRefusedAndCreateNothing()
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        await ApiFactory.CreateDatacenterAsync(client);

        using var create = await client.PostAsync("/api/coffre/secours", null);

        Assert.Multiple(async () =>
        {
            Assert.That(create.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "non armé : refus d'armement (DATACENTER_LOCKED)");
            Assert.That(await create.Content.ReadAsStringAsync(), Does.Contain(ApiErrorCodes.DatacenterLocked));
            Assert.That(await RowAsync(factory), Is.Null);
        });
    }

    [Test]
    public async Task Tokens_WhenThePersonCannotReadMetrics_ShouldNeitherOfferNorAcceptTheMetricsRight()
    {
        await using var proxmox = new ApiFactory(roles: UserRoles.Proxmox);
        using var limited = proxmox.CreateClient();
        await using var devops = new ApiFactory();
        using var admin = devops.CreateClient();

        var offered = (await limited.GetFromJsonAsync<ApiResponse<ApiTokenListDto>>("/api/me/tokens", ApiFactory.Json))!.Data!.Available;
        using var refused = await limited.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = "mesures", Days = 7, Scope = "metrics:r" });
        var offeredToAdmin = (await admin.GetFromJsonAsync<ApiResponse<ApiTokenListDto>>("/api/me/tokens", ApiFactory.Json))!.Data!.Available;
        using var accepted = await admin.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = "mesures", Days = 7, Scope = "metrics:r" });

        Assert.Multiple(() =>
        {
            Assert.That(offered, Does.Not.Contain("metrics:r"), "lecture de l'infrastructure sans être admin : « Mesures » n'est pas proposé");
            Assert.That(offered, Does.Contain("vms:r"), "le reste de la lecture reste proposé");
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "refusé aussi par l'API");
            Assert.That(offeredToAdmin, Does.Contain("metrics:r"));
            Assert.That(accepted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [TestCase(" abcde-fghjk-mnpqr-stuvw-xyz23 ", "ABCDEFGHJKMNPQRSTUVWXYZ23")]
    [TestCase("ABCDE FGHJK MNPQR STUVW XYZ23", "ABCDEFGHJKMNPQRSTUVWXYZ23")]
    [TestCase("ABCDE-FGHJK-MNPQR-STUVW-XYZ2", null)]
    [TestCase("ABCDE-FGHJK-MNPQR-STUVW-XYZ2O", null)]
    [TestCase(null, null)]
    public void Normalize_WhenTyped_ShouldAcceptOnlyTheCodeShape(string? typed, string? expected) =>
        Assert.That(CoffreSecoursCrypto.Normalize(typed), Is.EqualTo(expected));

    private static async Task<ApiException> Refusal(Func<Task> act)
    {
        try
        {
            await act();
        }
        catch (ApiException ex)
        {
            return ex;
        }

        Assert.Fail("refus attendu");
        throw new InvalidOperationException();
    }
}
