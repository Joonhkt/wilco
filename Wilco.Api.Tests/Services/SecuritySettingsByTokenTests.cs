using System.Text.Json.Nodes;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     "Close the security": a token with "Settings: write" changes no setting of the Security group (arming code and
///     durations, account lockout…), neither through the Settings line, nor through a return to default, nor through an import; the other
///     settings stay open to it; a session changes them all.
/// </summary>
[TestFixture]
public sealed class SecuritySettingsByTokenTests
{
    private static readonly AppUser _Token = new("oid-admin", "admin@x", [], null, null) { TokenId = 7 };
    private static readonly AppUser _Session = new("oid-admin", "admin@x", [], null, null);

    private static SettingsService Service() =>
        new(null!, new ConfigurationBuilder().Build(), Substitute.For<IAuditService>(), TimeProvider.System, null!, NullLogger<SettingsService>.Instance);

    [Test]
    public async Task SetAsync_WhenTokenWritesASecuritySetting_ShouldRefuseWithTheMessage()
    {
        var service = Service();
        var write = await Assert.ThrowsAsync<ApiException>(() => service.SetAsync(SecuritySettings.ArmingMinutes.Key, "60", _Token, CancellationToken.None));
        var reset = await Assert.ThrowsAsync<ApiException>(() => service.ResetAsync(SecuritySettings.ArmingCodeRequired.Key, _Token, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(write!.StatusCode, Is.EqualTo(403));
            Assert.That(write.Message, Is.EqualTo(Messages.Error_ApiToken_NoSecuritySettings));
            Assert.That(reset!.StatusCode, Is.EqualTo(403));
        });
    }

    [Test]
    public void RefuseSecurityByToken_WhenEveryCatalogSetting_ShouldCloseOnlyTheSecurityGroupToATokenAndNothingToASession()
    {
        Assert.Multiple(() =>
        {
            foreach (var definition in SettingsCatalog.All)
            {
                var security = definition.Group == SettingGroups.Security;
                Assert.That(() => SettingsService.RefuseSecurityByToken(definition, _Token),
                    security ? Throws.InstanceOf<ApiException>() : Throws.Nothing, definition.Key);
                Assert.That(() => SettingsService.RefuseSecurityByToken(definition, _Session), Throws.Nothing, definition.Key);
            }

            Assert.That(SettingsCatalog.All.Count(d => d.Group == SettingGroups.Security), Is.GreaterThan(10));
            Assert.That(Messages.ResourceManager.GetString(nameof(Messages.Error_ApiToken_NoSecuritySettings), new System.Globalization.CultureInfo("en")),
                Does.StartWith("A key"));
        });
    }

    [Test]
    public void TouchesSecuritySettings_WhenImportingSettings_ShouldOnlyFlagSecurityRowsOrReplace()
    {
        var security = Package(SecuritySettings.ArmingMinutes.Key);
        var other = Package(HealthSettings.NodeRamPercent.Key);
        var publicAddress = Package(SecuritySettings.PublicAddress.Key);

        Assert.Multiple(() =>
        {
            Assert.That(ConfigurationTransferService.TouchesSecuritySettings(Request(ConfigurationImportMode.Merge), security), Is.True);
            Assert.That(ConfigurationTransferService.TouchesSecuritySettings(Request(ConfigurationImportMode.Merge), other), Is.False);
            Assert.That(ConfigurationTransferService.TouchesSecuritySettings(Request(ConfigurationImportMode.Replace), other), Is.True);
            // Application address: never imported (retained), so nothing to refuse.
            Assert.That(ConfigurationTransferService.TouchesSecuritySettings(Request(ConfigurationImportMode.Merge), publicAddress), Is.False);
            Assert.That(ConfigurationTransferService.TouchesSecuritySettings(new ConfigurationImportRequest { ContentBase64 = "" }, security), Is.False);
            Assert.That(ConfigurationTransferService.TouchesSecuritySettings(new ConfigurationImportRequest { ContentBase64 = "", Database = true }, other),
                Is.True);
        });
    }

    private static ConfigurationImportRequest Request(ConfigurationImportMode mode) => new()
    {
        ContentBase64 = "", Modes = new Dictionary<string, ConfigurationImportMode> { [ConfigurationParts.Settings] = mode }
    };

    private static ConfigurationPackageContent Package(string key) =>
        new(new ConfigurationManifest { AppVersion = "0.50.1" }, new Dictionary<string, JsonObject>
        {
            [ConfigurationParts.Settings] = new() { ["AppSettings"] = new JsonArray(new JsonObject { ["Key"] = key, ["Value"] = "1" }) }
        });
}
