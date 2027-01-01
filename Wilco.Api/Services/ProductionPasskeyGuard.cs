using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Services;

/// <summary>
///     Arming of prod by passkey (<c>securite.zone.armement-passkey</c>): switched on without a valid address or an active
///     administrator passkey, nobody could arm a prod anymore. Switching it on requires both; switching it off is signed by an administrator
///     passkey (<see cref="SwitchOffRefusalAsync" />), otherwise a stolen session alone would remove the protection. Without any passkey, no
///     bypass: the administrator adds one (active at once if no administrator passkey is active, otherwise countersigned), then signs.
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
    ///     Does saving <paramref name="value" /> switch off the arming by passkey while it is on (<paramref name="passkeyOn" />)? Then it must be
    ///     signed (<see cref="IPasskeyService.SwitchOffChallengeAsync" />): the refusal message without a valid signature, null otherwise.
    /// </summary>
    public async Task<string?> SwitchOffRefusalAsync(SettingDefinition definition, string value, bool passkeyOn, PasskeyResponseRequest? signature, AppUser user,
        CancellationToken ct)
    {
        if (!SwitchesOff(definition, value, passkeyOn))
            return null;
        if (signature is null)
            return Messages.Error_Setting_ProductionPasskeyOffUnsigned;
        return await passkeys.SignerReglageAsync(signature.ChallengeId, signature.Response, user.Id, PasskeyService.IsAdmin(user), definition.Key, Off, ct)
            ? null
            : Messages.Error_Setting_ProductionPasskeyOffRefused;
    }

    /// <summary>True if this value switches off the arming of prod by passkey, on until now.</summary>
    public static bool SwitchesOff(SettingDefinition definition, string value, bool passkeyOn) =>
        passkeyOn && definition.Key == ZoneSettings.ProductionPasskey.Key && !SettingRules.AsBoolean(value);

    /// <summary>Signed value: arming by passkey off.</summary>
    internal const string Off = "false";

    /// <summary>
    ///     Refusal to take <paramref name="datacenter" /> out of production without the signature of this change
    ///     (<see cref="IPasskeyService.ProtectionChallengeAsync" />); null if it is signed. A gesture signed elsewhere opens nothing here.
    /// </summary>
    public async Task<string?> LeaveProductionRefusalAsync(DatacenterRecord datacenter, PasskeyResponseRequest? signature, AppUser user, CancellationToken ct) =>
        signature is not null && await passkeys.SignerProtectionAsync(signature.ChallengeId, signature.Response, user.Id, datacenter.Id, OutOfProduction, ct)
            ? null
            : string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_LeaveProductionUnsigned, datacenter.Name);

    /// <summary>Signed value: no longer in production.</summary>
    internal const string OutOfProduction = nameof(DatacenterProtection.Test);

    /// <summary>
    ///     Passkey address emptied or made invalid while the arming of prod by passkey is switched on: refused (nobody could
    ///     arm anymore); null otherwise.
    /// </summary>
    public string? OriginRefusal(SettingDefinition definition, string value, bool passkeyOn) =>
        definition.Key == ZoneSettings.PasskeyOrigin.Key && passkeyOn && !passkeys.Simule && (value.Length == 0 || PasskeyOriginRules.Error(value) is not null)
            ? Messages.Error_Setting_PasskeyOriginInUse
            : null;
}
