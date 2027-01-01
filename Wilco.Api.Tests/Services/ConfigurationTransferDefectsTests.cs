using System.Text.Json.Nodes;
using Entities.Interfaces;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Wilco.Api.Auth;
using Wilco.Api.Configuration;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Configuration import: only the parts present in the file count for rights and arming, passkey arming of production is
///     not imported without an administrator passkey, the limits of the file encryption are enforced.
/// </summary>
[TestFixture]
public sealed class ConfigurationTransferDefectsTests
{
    private static readonly AppUser _Alice = new("alice", "alice@example.com", [], null, null);

    private IDbContextFactory<WilcoDbContext> _Contexts = null!;
    private IArmingService _Arming = null!;
    private IAccessContext _Caller = null!;
    private ISettingsService _Settings = null!;
    private IAuditService _Audit = null!;
    private ConfigurationTransferService _Service = null!;

    [SetUp]
    public void SetUp()
    {
        _Contexts = Substitute.For<IDbContextFactory<WilcoDbContext>>();
        _Arming = Substitute.For<IArmingService>();
        _Caller = Substitute.For<IAccessContext>();
        var settings = _Settings = Substitute.For<ISettingsService>();
        _Audit = Substitute.For<IAuditService>();
        settings.GetInteger(ConfigurationTransferSettings.PasswordMinLength).Returns(8);
        settings.GetInteger(ConfigurationTransferSettings.ImportMaxMegabytes).Returns(10);
        settings.GetInteger(ConfigurationTransferSettings.CipherMinutes).Returns(5);
        var stock = Substitute.For<IStockPasskeys>();
        stock.ListerAsync(Arg.Any<CancellationToken>()).Returns([]);
        var verifier = Substitute.For<IVerificateurPasskey>();
        verifier.Simule.Returns(false);
        var guard = new ProductionPasskeyGuard(new ServicePasskeys("local", stock, verifier, new DefisPasskey(TimeProvider.System),
            new RegistrePortees(TimeProvider.System), TimeProvider.System, NullLogger.Instance));
        _Service = new ConfigurationTransferService(_Contexts, Substitute.For<IEncryptionService>(), settings, _Audit,
            Substitute.For<IConfigurationDatabaseService>(), Substitute.For<IDatacenterRepository>(), _Arming, Substitute.For<IAccessResolver>(),
            Substitute.For<IAiKeyStore>(), Substitute.For<IBrandService>(), Options.Create(new WilcoOptions()), new MemoryCache(new MemoryCacheOptions()),
            TimeProvider.System, null!, Substitute.For<Wilco.Connecteur.Coffre.ICoffreSecrets>(), _Caller, guard);
    }

    [Test]
    public async Task Import_WhenFileHoldsOnlyThemes_ShouldNotRequireRightsNorArming()
    {
        // The client checks all seven parts; the file holds only one: rights and arming are only required for what is written.
        var request = Import(new Dictionary<string, JsonObject> { [ConfigurationParts.Themes] = new() }, ConfigurationParts.All);

        var failure = await CatchAsync(request);

        Assert.That(failure is ApiException { Message: var message } && (message == Messages.Configuration_RightsNeeded || message == Messages.Configuration_SecretsLocked), Is.False,
            "ni « droits et comptes » ni armement pour un fichier de thèmes");
    }

    [Test]
    public async Task Import_WhenFileHoldsRights_ShouldStillRequireRights()
    {
        var request = Import(new Dictionary<string, JsonObject> { [ConfigurationParts.Rights] = new() }, ConfigurationParts.All);

        var failure = await CatchAsync(request);

        Assert.That(failure, Is.TypeOf<ApiException>().And.Property(nameof(ApiException.Message)).EqualTo(Messages.Configuration_RightsNeeded));
    }

    [Test]
    public async Task Import_WhenPasskeyProductionSettingWithoutAdminPasskey_ShouldBeRefused()
    {
        var settings = new JsonObject
        {
            ["AppSettings"] = new JsonArray(new JsonObject { ["Key"] = ZoneSettings.ProductionPasskey.Key, ["Value"] = "true", ["UpdatedAt"] = "2026-01-01T00:00:00+00:00" })
        };
        var request = Import(new Dictionary<string, JsonObject> { [ConfigurationParts.Settings] = settings }, [ConfigurationParts.Settings]);

        var refusal = await Assert.ThrowsAsync<ApiException>(() => _Service.ImportAsync(request, apply: false, _Alice, CancellationToken.None));

        Assert.That(refusal?.Message, Is.EqualTo(Messages.Error_Setting_ProductionPasskeyNotReady));
    }

    [TestCase("", ConfigurationImportMode.Merge)]
    [TestCase("pas une adresse", ConfigurationImportMode.Merge)]
    public async Task Import_WhenFileEmptiesPasskeyOriginWhilePasskeyOn_ShouldBeRefused(string origin, ConfigurationImportMode mode)
    {
        // Passkey arming is already on; the file does not touch it but empties (or breaks) the passkey address.
        _Settings.GetBoolean(ZoneSettings.ProductionPasskey).Returns(true);
        var settings = new JsonObject
        {
            ["AppSettings"] = new JsonArray(new JsonObject { ["Key"] = ZoneSettings.PasskeyOrigin.Key, ["Value"] = origin, ["UpdatedAt"] = "2026-01-01T00:00:00+00:00" })
        };
        var request = Import(new Dictionary<string, JsonObject> { [ConfigurationParts.Settings] = settings }, [ConfigurationParts.Settings]);
        request = request with { Modes = new Dictionary<string, ConfigurationImportMode> { [ConfigurationParts.Settings] = mode } };

        var refusal = await Assert.ThrowsAsync<ApiException>(() => _Service.ImportAsync(request, apply: false, _Alice, CancellationToken.None));

        Assert.That(refusal?.Message, Is.EqualTo(Messages.Error_Setting_PasskeyOriginInUse));
    }

    // Arming by passkey on: no import turns it off without the signature of the Settings page, whatever the way.
    [TestCase("ligne", ConfigurationImportMode.Merge, false)]
    [TestCase("absente", ConfigurationImportMode.Replace, false)]
    [TestCase("base complète", ConfigurationImportMode.Merge, true)]
    public async Task Import_WhenItWouldTurnOffPasskeyArming_ShouldBeRefused(string way, ConfigurationImportMode mode, bool database)
    {
        _Settings.GetBoolean(ZoneSettings.ProductionPasskey).Returns(true);
        _Settings.GetText(ZoneSettings.PasskeyOrigin).Returns("https://wilco.example.com");
        // "ligne": two rows of the same key, the last one off; "absente": Replace removes what the file does not hold.
        string[] values = way == "ligne" ? ["true", "false"] : [];
        var settings = new JsonObject
        {
            ["AppSettings"] = new JsonArray([.. values.Select(v => (JsonNode)new JsonObject
                { ["Key"] = ZoneSettings.ProductionPasskey.Key, ["Value"] = v, ["UpdatedAt"] = "2026-01-01T00:00:00+00:00" })])
        };
        var request = Import(new Dictionary<string, JsonObject> { [ConfigurationParts.Settings] = settings }, [ConfigurationParts.Settings]) with
        {
            Database = database, Modes = new Dictionary<string, ConfigurationImportMode> { [ConfigurationParts.Settings] = mode }
        };

        Exception? refusal = null;
        try
        {
            await _Service.ImportAsync(request, apply: false, _Alice, CancellationToken.None);
        }
        catch (Exception ex)
        {
            refusal = ex;
        }

        Assert.That(refusal?.Message, Does.Contain(Messages.Error_Setting_ProductionPasskeyOffImport));
    }

    [Test]
    public async Task Import_WhenItFails_ShouldAuditOnlyThePartsOfTheFile()
    {
        var request = Import(new Dictionary<string, JsonObject> { [ConfigurationParts.Themes] = new() }, ConfigurationParts.All, new ConfigurationManifest
        {
            AppVersion = "0.0.1", Secrets = ConfigurationSecrets.Encrypted, Iterations = 50, Salt = Convert.ToBase64String(new byte[16]), Check = "x",
            Parts = [new ConfigurationPartInfo(ConfigurationParts.Themes, ConfigurationParts.FileOf(ConfigurationParts.Themes), 0)]
        }) with { Password = "un-mot-de-passe-long" };

        await Assert.ThrowsAsync<ApiException>(() => _Service.ImportAsync(request, apply: true, _Alice, CancellationToken.None));

        await _Audit.Received(1).LogAsync(_Alice, AuditActions.ConfigurationImport, Arg.Any<string>(), Arg.Any<string>(),
            Arg.Is<AuditContext>(c => !c.Success && c.CurrentDetail!.Render(null).Contains(ConfigurationParts.Themes, StringComparison.Ordinal)
                                      && !c.CurrentDetail!.Render(null).Contains(ConfigurationParts.Rights + " (", StringComparison.Ordinal)));
    }

    [Test]
    public async Task Import_WhenIterationsOutOfBounds_ShouldRefuse()
    {
        var request = Import(new Dictionary<string, JsonObject> { [ConfigurationParts.Themes] = new() }, [ConfigurationParts.Themes], new ConfigurationManifest
        {
            AppVersion = "0.0.1", Secrets = ConfigurationSecrets.Encrypted, Iterations = 50, Salt = Convert.ToBase64String(new byte[16]), Check = "x",
            Parts = [new ConfigurationPartInfo(ConfigurationParts.Themes, ConfigurationParts.FileOf(ConfigurationParts.Themes), 0)]
        }) with { Password = "un-mot-de-passe-long" };

        var refusal = await Assert.ThrowsAsync<ApiException>(() => _Service.ImportAsync(request, apply: false, _Alice, CancellationToken.None));

        Assert.That(refusal?.Message, Is.EqualTo(Messages.Configuration_NotAPackage));
    }

    [TestCase(99_999, false)]
    [TestCase(100_000, true)]
    [TestCase(600_000, true)]
    [TestCase(10_000_000, true)]
    [TestCase(10_000_001, false)]
    [TestCase(int.MaxValue, false)]
    public void KdfInBounds_WhenIterations_ShouldKeepTheRange(int iterations, bool expected) =>
        Assert.That(ConfigurationImportRules.KdfInBounds(iterations, Convert.ToBase64String(new byte[16])), Is.EqualTo(expected));

    [TestCase(null)]
    [TestCase("")]
    [TestCase("pas du base64 !")]
    public void KdfInBounds_WhenSaltIsNotBase64_ShouldRefuse(string? salt) =>
        Assert.That(ConfigurationImportRules.KdfInBounds(600_000, salt), Is.False);

    private async Task<Exception?> CatchAsync(ConfigurationImportRequest request)
    {
        try
        {
            await _Service.ImportAsync(request, apply: true, _Alice, CancellationToken.None);
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    private static ConfigurationImportRequest Import(Dictionary<string, JsonObject> parts, IEnumerable<string> modes, ConfigurationManifest? manifest = null)
    {
        manifest ??= new ConfigurationManifest
        {
            AppVersion = "0.0.1", Secrets = ConfigurationSecrets.Excluded,
            Parts = [.. parts.Keys.Select(p => new ConfigurationPartInfo(p, ConfigurationParts.FileOf(p), 0))]
        };
        var content = ConfigurationPackage.Write(manifest, parts);
        return new ConfigurationImportRequest
        {
            ContentBase64 = Convert.ToBase64String(content),
            Modes = modes.ToDictionary(p => p, _ => ConfigurationImportMode.Merge)
        };
    }
}
