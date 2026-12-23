using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Services;

/// <summary>
///     Arming of prod by passkey (<c>securite.zone.armement-passkey</c>): switched on without a valid address or an active
///     administrator passkey, nobody could arm a prod anymore. Switching it on requires both; switching it off is always allowed.
/// </summary>
internal sealed class ProductionPasskeyGuard(ServicePasskeys passkeys)
{
    /// <summary>Null if saving <paramref name="value" /> is allowed; otherwise the refusal message.</summary>
    public async Task<string?> RefusalAsync(SettingDefinition definition, string value, string origin, CancellationToken ct)
    {
        if (definition.Key != ZoneSettings.ProductionPasskey.Key || !SettingRules.AsBoolean(value))
            return null;
        // Simulated passkey (demo): no address to bind, as for "Add" in My account.
        var originReady = passkeys.Simule || (origin.Length > 0 && PasskeyOriginRules.Error(origin) is null);
        return originReady && await passkeys.AdminActiveAsync(ct) ? null : Messages.Error_Setting_ProductionPasskeyNotReady;
    }

    /// <summary>
    ///     Passkey address emptied or made invalid while the arming of prod by passkey is switched on: refused (nobody could
    ///     arm anymore); null otherwise.
    /// </summary>
    public string? OriginRefusal(SettingDefinition definition, string value, bool passkeyOn) =>
        definition.Key == ZoneSettings.PasskeyOrigin.Key && passkeyOn && !passkeys.Simule && (value.Length == 0 || PasskeyOriginRules.Error(value) is not null)
            ? Messages.Error_Setting_PasskeyOriginInUse
            : null;

}
