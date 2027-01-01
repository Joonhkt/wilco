using System.Text.Json.Nodes;
using Entities.Constants;
using Entities.Interfaces;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Wilco.Api.Auth;
using Wilco.Api.Configuration;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Security: exporting the secrets took out the nodes' SSH key and the Proxmox tokens without arming; importing rights
///     with only the "Export / import" function was worth administrator, unvalidated lines. Refusals happen before any database read.
/// </summary>
[TestFixture]
public sealed class ConfigurationTransferGuardTests
{
    private static readonly AppUser _Alice = new("alice", "alice@example.com", [], null, null);

    private IDbContextFactory<WilcoDbContext> _Contexts = null!;
    private IArmingService _Arming = null!;
    private IAccessContext _Caller = null!;
    private ConfigurationTransferService _Service = null!;

    [SetUp]
    public void SetUp()
    {
        _Contexts = Substitute.For<IDbContextFactory<WilcoDbContext>>();
        _Arming = Substitute.For<IArmingService>();
        _Caller = Substitute.For<IAccessContext>();
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(ConfigurationTransferSettings.PasswordMinLength).Returns(8);
        settings.GetInteger(ConfigurationTransferSettings.ImportMaxMegabytes).Returns(10);
        settings.GetInteger(ConfigurationTransferSettings.CipherMinutes).Returns(5);
        settings.GetInteger(ConfigurationTransferSettings.ImportErrorsShown).Returns(50);
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([TestData.Datacenter("dc-prod")]);
        _Service = new ConfigurationTransferService(_Contexts, Substitute.For<IEncryptionService>(), settings, Substitute.For<IAuditService>(),
            Substitute.For<IConfigurationDatabaseService>(), datacenters, _Arming, Substitute.For<IAccessResolver>(), Substitute.For<IAiKeyStore>(),
            Substitute.For<IBrandService>(), Options.Create(new WilcoOptions()), new MemoryCache(new MemoryCacheOptions()), TimeProvider.System, null!,
            Substitute.For<Wilco.Connecteur.Coffre.ICoffreSecrets>(), _Caller, null!,
            new EndpointUrlRules(allowsPlainHttp: false, (_, _) => Task.FromResult(Array.Empty<System.Net.IPAddress>()), allowsLocalAddresses: false));
    }

    // Address guard: a forged file does not set a datacenter on the loopback or the cloud metadata (the token would go there).
    [TestCase("https://169.254.169.254:8006", null)]
    [TestCase("https://127.0.0.1:8006", null)]
    [TestCase("https://pve.example.test:8006", "https://localhost:8006")]
    [TestCase("https://pve.example.test:8006/api?x=1", null)]
    public async Task ImportAsync_WhenADatacenterAddressIsForbidden_ShouldRefuseTheFileEvenToVerify(string apiUrl, string? fallback)
    {
        var row = new JsonObject { ["Id"] = "dc-forge", ["Name"] = "Forgé", ["ApiUrl"] = apiUrl, ["TokenId"] = "root@pam!wilco" };
        if (fallback is not null)
            row["FallbackUrls"] = new JsonArray(fallback);
        var request = Import(ConfigurationParts.Datacenters, new JsonObject { ["Endpoints"] = new JsonArray(row) });

        var refusal = await Assert.ThrowsAsync<ApiException>(() => _Service.ImportAsync(request, apply: false, _Alice, CancellationToken.None));

        Assert.That(refusal?.Message, Does.Contain("Forgé"));
        _ = _Contexts.DidNotReceiveWithAnyArgs().CreateDbContextAsync(default);
    }

    [Test]
    public async Task ExportAsync_WhenSecretsAreAskedWithoutRightsManage_ShouldBeRefusedBeforeTheDatabase()
    {
        var refusal = await Assert.ThrowsAsync<ApiException>(() => _Service.ExportAsync(Export(ConfigurationSecrets.Encrypted), _Alice, CancellationToken.None));

        Assert.Multiple(async () =>
        {
            Assert.That(refusal?.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
            Assert.That(refusal?.Message, Is.EqualTo(Messages.Configuration_RightsNeeded));
            await _Contexts.DidNotReceiveWithAnyArgs().CreateDbContextAsync(default);
        });
    }

    [Test]
    public async Task ExportAsync_WhenSecretsAreAskedUnarmed_ShouldBeRefusedWithTheDatacenterToArm()
    {
        _Caller.Allows(Capabilities.RightsManage).Returns(true);

        var refusal = await Assert.ThrowsAsync<ApiException>(() => _Service.ExportAsync(Export(ConfigurationSecrets.Encrypted), _Alice, CancellationToken.None));

        Assert.Multiple(async () =>
        {
            Assert.That(refusal?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(refusal?.Message, Does.Contain("Paris dc-prod"));
            await _Contexts.DidNotReceiveWithAnyArgs().CreateDbContextAsync(default);
        });
    }

    [Test]
    public async Task ExportAsync_WhenSecretsAreAskedWithoutEveryFunction_ShouldBeRefusedBeforeTheDatabase()
    {
        _Caller.Allows(Capabilities.RightsManage).Returns(true);
        _Caller.Current.Returns(new EffectiveAccessDto { PrincipalId = "alice", Grants = [new AccessGrant(Capabilities.RightsManage, ScopeType.All, null, null)] });
        _Arming.IsArmed(Arg.Any<string>(), Arg.Any<DatacenterRecord>()).Returns(true);

        var refusal = await Assert.ThrowsAsync<ApiException>(() => _Service.ExportAsync(Export(ConfigurationSecrets.Encrypted), _Alice, CancellationToken.None));

        Assert.That(refusal?.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
        Assert.That(refusal?.Message, Does.StartWith("Exporter").And.Contain("Admin infra"));
        await _Contexts.DidNotReceiveWithAnyArgs().CreateDbContextAsync(default);
    }

    [Test]
    public async Task ImportAsync_WhenRightsAreImportedWithoutRightsManage_ShouldBeRefusedBeforeTheDatabase()
    {
        _Arming.IsArmed(Arg.Any<string>(), Arg.Any<DatacenterRecord>()).Returns(true);
        var request = Import(new JsonObject { ["Roles"] = new JsonArray(Role("Exploitant", Capabilities.VmPower)) });

        var refusal = await Assert.ThrowsAsync<ApiException>(() => _Service.ImportAsync(request, apply: true, _Alice, CancellationToken.None));

        Assert.Multiple(async () =>
        {
            Assert.That(refusal?.Message, Is.EqualTo(Messages.Configuration_RightsNeeded));
            await _Contexts.DidNotReceiveWithAnyArgs().CreateDbContextAsync(default);
        });
    }

    [Test]
    public async Task ImportAsync_WhenRightsAreImportedUnarmed_ShouldBeRefused()
    {
        _Caller.Allows(Capabilities.RightsManage).Returns(true);
        var request = Import(new JsonObject { ["Roles"] = new JsonArray(Role("Exploitant", Capabilities.VmPower)) });

        var refusal = await Assert.ThrowsAsync<ApiException>(() => _Service.ImportAsync(request, apply: true, _Alice, CancellationToken.None));

        Assert.That(refusal?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
    }

    [Test]
    public async Task ImportAsync_WhenARoleCarriesAnUnknownFunction_ShouldRefuseTheFileEvenToVerify()
    {
        var request = Import(new JsonObject { ["Roles"] = new JsonArray(Role("Forgé", "Wilco.ToutPouvoir")) });

        var refusal = await Assert.ThrowsAsync<ApiException>(() => _Service.ImportAsync(request, apply: false, _Alice, CancellationToken.None));

        Assert.That(refusal?.Message, Does.Contain("Wilco.ToutPouvoir"));
    }

    // Old direct rights (datacenter, pool, VM) refused when importing the Permissions part, as by the API; "all", groups, lab pass.
    [Test]
    public void LegacyRights_WhenTheRightsPartGivesDatacenterPoolOrVmRights_ShouldCountThemOnlyWhenImported()
    {
        var package = new ConfigurationPackageContent(new ConfigurationManifest { AppVersion = "0.50.2" }, new Dictionary<string, JsonObject>
        {
            [ConfigurationParts.Rights] = new()
            {
                ["RoleAssignments"] = new JsonArray(new JsonObject { ["ScopeType"] = (int)ScopeType.Datacenter }, new JsonObject { ["ScopeType"] = "Pool" },
                    new JsonObject { ["ScopeType"] = (int)ScopeType.Vm }, new JsonObject { ["ScopeType"] = (int)ScopeType.All },
                    new JsonObject { ["ScopeType"] = (int)ScopeType.Group }, new JsonObject { ["ScopeType"] = (int)ScopeType.Labo })
            }
        });
        ConfigurationImportRequest Request(string part) =>
            new() { ContentBase64 = "", Modes = new Dictionary<string, ConfigurationImportMode> { [part] = ConfigurationImportMode.Merge } };

        Assert.Multiple(() =>
        {
            Assert.That(ConfigurationTransferService.LegacyRights(Request(ConfigurationParts.Rights), package), Is.EqualTo(3));
            Assert.That(ConfigurationTransferService.LegacyRights(Request(ConfigurationParts.Settings), package), Is.Zero, "partie Droits pas importée");
        });
    }

    [Test]
    public void Rules_WhenSecretsOrSensitivePartsAreInvolved_ShouldAskForGuards() =>
        Assert.Multiple(() =>
        {
            Assert.That(ConfigurationImportRules.ExportGuarded(ConfigurationSecrets.Encrypted, false), Is.True);
            Assert.That(ConfigurationImportRules.ExportGuarded(ConfigurationSecrets.Excluded, true), Is.True);
            Assert.That(ConfigurationImportRules.ExportGuarded(ConfigurationSecrets.Excluded, false), Is.False);
            Assert.That(ConfigurationImportRules.ImportNeedsArming([ConfigurationParts.Themes, ConfigurationParts.Integrations]), Is.True);
            Assert.That(ConfigurationImportRules.ImportNeedsArming([ConfigurationParts.Themes, ConfigurationParts.Schedules]), Is.False);
            Assert.That(ConfigurationImportRules.ImportNeedsRights([ConfigurationParts.Rights]), Is.True);
            Assert.That(ConfigurationImportRules.UnknownFunction([Capabilities.VmPower]), Is.Null);
        });

    private static ConfigurationExportRequest Export(ConfigurationSecrets secrets) =>
        new() { Parts = [ConfigurationParts.Integrations], Secrets = secrets, Password = "un-mot-de-passe-long" };

    private static JsonObject Role(string name, string function) =>
        new() { ["Id"] = name, ["Name"] = name, ["Functions"] = new JsonArray(function) };

    // Settings of the file checked as on the Settings screen: a "javascript:" link or an out-of-bounds value refuses the file.
    [TestCase("operations.failles.debian-site", "javascript:alert(1)")]
    [TestCase("operations.failles.debian-site", 12)]
    [TestCase(null, "x")]
    public async Task ImportAsync_WhenASettingWouldBeRefusedOnScreen_ShouldRefuseTheFileEvenToVerify(string? key, object value)
    {
        var row = new JsonObject { ["Key"] = key, ["Value"] = value is int n ? JsonValue.Create(n) : JsonValue.Create((string)value) };
        var request = Import(ConfigurationParts.Settings, new JsonObject { ["AppSettings"] = new JsonArray(row) });

        var refusal = await Assert.ThrowsAsync<ApiException>(() => _Service.ImportAsync(request, apply: false, _Alice, CancellationToken.None));

        Assert.That(refusal?.Message, Does.StartWith("Fichier refusé"));
    }

    [TestCase("operations.failles.debian-site", "https://tracker.example.test/t", ExpectedResult = null)]
    public string? SettingRefusal_WhenTheValueIsAcceptedOrTheKeyIsUnknown_ShouldLetItThrough(string key, string value) =>
        ConfigurationTransferService.SettingRefusal(new JsonObject { ["Key"] = key, ["Value"] = value });

    // Key outside the catalog: refused and named (it used to be written, counted as "added", and went out again in every export).
    [Test]
    public void SettingRefusal_WhenTheKeyIsUnknown_ShouldRefuseItByName() =>
        Assert.That(ConfigurationTransferService.SettingRefusal(new JsonObject { ["Key"] = "reglage.retire-du-catalogue", ["Value"] = "x" }),
            Does.StartWith("Fichier refusé").And.Contain("reglage.retire-du-catalogue"));

    // https outside the demo, as when entering a datacenter: a file does not put a token on a clear-text address.
    [Test]
    public async Task ImportAsync_WhenADatacenterAddressIsPlainHttpOutsideTheDemo_ShouldRefuseTheFile()
    {
        var row = new JsonObject { ["Id"] = "dc-http", ["Name"] = "En clair", ["ApiUrl"] = "http://pve.example.test:8006", ["TokenId"] = "root@pam!wilco" };
        var request = Import(ConfigurationParts.Datacenters, new JsonObject { ["Endpoints"] = new JsonArray(row) });

        var refusal = await Assert.ThrowsAsync<ApiException>(() => _Service.ImportAsync(request, apply: false, _Alice, CancellationToken.None));

        Assert.That(refusal?.Message, Does.StartWith("Fichier refusé").And.Contain("En clair"));
    }

    // All errors together (bounded), not only the first.
    [Test]
    public async Task ImportAsync_WhenSeveralRowsAreInvalid_ShouldListThemAllBeforeTheDatabase()
    {
        var rows = new JsonArray(new JsonObject { ["Key"] = "operations.failles.debian-site", ["Value"] = "javascript:alert(1)" },
            new JsonObject { ["Key"] = "nope.inconnu", ["Value"] = "3" });
        var dc = new JsonObject { ["Id"] = "dc-http", ["Name"] = "En clair", ["ApiUrl"] = "http://pve.example.test:8006", ["TokenId"] = "root@pam!wilco" };
        var manifest = new ConfigurationManifest
        {
            AppVersion = "0.0.1", Secrets = ConfigurationSecrets.Excluded,
            Parts = [new ConfigurationPartInfo(ConfigurationParts.Settings, ConfigurationParts.FileOf(ConfigurationParts.Settings), 2),
                new ConfigurationPartInfo(ConfigurationParts.Datacenters, ConfigurationParts.FileOf(ConfigurationParts.Datacenters), 1)]
        };
        var content = ConfigurationPackage.Write(manifest, new Dictionary<string, JsonObject>
        {
            [ConfigurationParts.Settings] = new() { ["AppSettings"] = rows }, [ConfigurationParts.Datacenters] = new() { ["Endpoints"] = new JsonArray(dc) }
        });
        var request = new ConfigurationImportRequest
        {
            ContentBase64 = Convert.ToBase64String(content),
            Modes = new Dictionary<string, ConfigurationImportMode> { [ConfigurationParts.Settings] = ConfigurationImportMode.Merge }
        };

        var refusal = await Assert.ThrowsAsync<ApiException>(() => _Service.ImportAsync(request, apply: false, _Alice, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(refusal?.Message, Does.StartWith("Fichier refusé : 3 erreurs"));
            Assert.That(refusal?.Message, Does.Contain("traqueur Debian").And.Contain("nope.inconnu").And.Contain("En clair"));
            _ = _Contexts.DidNotReceiveWithAnyArgs().CreateDbContextAsync(default);
        });
    }

    [Test]
    public void ErrorList_WhenMoreErrorsThanShown_ShouldGiveTheTotalTheFirstOnesAndTheRest()
    {
        var text = ConfigurationTransferService.ErrorList(["Fichier refusé : a", "Fichier refusé : b", "c"], 2);

        Assert.That(text.Split('\n'), Is.EqualTo(new[] { "Fichier refusé : 3 erreurs, rien n'est écrit.", "• a", "• b", "Et 1 autre." }));
    }

    private static ConfigurationImportRequest Import(JsonObject rights) => Import(ConfigurationParts.Rights, rights);

    private static ConfigurationImportRequest Import(string part, JsonObject tables)
    {
        var manifest = new ConfigurationManifest
        {
            AppVersion = "0.0.1", Secrets = ConfigurationSecrets.Excluded,
            Parts = [new ConfigurationPartInfo(part, ConfigurationParts.FileOf(part), 1)]
        };
        var content = ConfigurationPackage.Write(manifest, new Dictionary<string, JsonObject> { [part] = tables });
        return new ConfigurationImportRequest
        {
            ContentBase64 = Convert.ToBase64String(content),
            Modes = new Dictionary<string, ConfigurationImportMode> { [part] = ConfigurationImportMode.Merge }
        };
    }
}
