using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Turns passkey arming on or off as the Settings page does: the guard requires a valid address and an active administrator
///     passkey, so the helper prepares them before turning it on and removes them when turning it off.
/// </summary>
internal static class ProductionPasskeyTestSetup
{
    private const string Origin = "https://wilco.test";
    private const string PasskeyId = "test-admin-passkey";

    public static async Task SetAsync(IServiceProvider services, bool on)
    {
        await using var scope = services.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
        var stock = services.GetRequiredService<IStockPasskeys>();
        var ct = CancellationToken.None;
        if (on)
        {
            await settings.SetAsync(ZoneSettings.PasskeyOrigin.Key, Origin, Wilco.Api.Auth.AppUser.System, ct);
            await stock.EcrireAsync(new PasskeyConnue(PasskeyId, "oid-admin-test", "Admin test", [1], [2], 0, true, EtatPasskey.Active,
                DateTimeOffset.UtcNow, null, services.GetRequiredService<ServicePasskeys>().Simule, "admin@wilco.test"), ct);
            await settings.SetAsync(ZoneSettings.ProductionPasskey.Key, "true", Wilco.Api.Auth.AppUser.System, ct);
            return;
        }

        await settings.SetAsync(ZoneSettings.ProductionPasskey.Key, "false", Wilco.Api.Auth.AppUser.System, ct);
        await stock.RetirerAsync(PasskeyId, ct);
        await settings.SetAsync(ZoneSettings.PasskeyOrigin.Key, "", Wilco.Api.Auth.AppUser.System, ct);
    }
}
