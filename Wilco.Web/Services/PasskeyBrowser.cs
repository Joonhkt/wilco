using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using Microsoft.JSInterop;

namespace Wilco.Services;

/// <summary>Passkey of the day: signs the console of the VMs of a production datacenter until midnight, then says so.</summary>
internal static class PasskeyBrowser
{
    /// <summary>True if the scope of the day is signed (the console can be reopened), false if cancelled or refused.</summary>
    public static async Task<bool> SignConsoleAsync(IProxmoxApiClient api, IJSRuntime js, string datacenterId)
    {
        var challenge = await api.PasskeyArmChallengeAsync(datacenterId, new PasskeyScopeRequest { Console = true });
        if (challenge.Data is not { } defi)
            return false;
        var outcome = PasskeyOutcome.Parse(await js.InvokeAsync<string>("passkeyHelper.get", defi.Options));
        if (!outcome.Ok)
            return false;
        var armed = await api.PasskeyArmAsync(datacenterId, new PasskeyResponseRequest { ChallengeId = defi.ChallengeId, Response = outcome.Response });
        return armed.Data is not null;
    }
}
