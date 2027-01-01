using System.Net.Http.Json;
using System.Text.Json;

namespace Wilco.E2E.Tests.Armement;

/// <summary>
///     Preparation of the arming tests through the API of the local stack (variable <c>WILCO_E2E_API</c>, http://localhost:5078 by default):
///     a production datacenter, its arming state, the "Production arming by passkey" setting.
/// </summary>
internal sealed class ArmementApi : IDisposable
{
    private const string PasskeySetting = "securite.zone.armement-passkey";

    private readonly HttpClient _Http = new()
    {
        BaseAddress = new Uri((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/api/"),
        Timeout = TimeSpan.FromSeconds(30),
    };

    /// <summary>Production Proxmox datacenter that holds the VMs of the tests (identifier, name).</summary>
    public static async Task<(string Id, string Name)> ProductionAsync()
    {
        var main = await Support.StackApi.MainAsync();
        return (main.Id, main.Name);
    }

    public async Task DisarmAsync(string id) => (await _Http.DeleteAsync($"datacenters/{id}/arming")).EnsureSuccessStatusCode();

    /// <summary>"Production arming by passkey": turning it off is signed by a passkey of the stack's person, like on the screen.</summary>
    public async Task SetPasskeyArmingAsync(bool on)
    {
        if (on)
        {
            (await _Http.PutAsJsonAsync($"settings/{PasskeySetting}", new { value = "true" })).EnsureSuccessStatusCode();
            return;
        }

        if (!await HasActivePasskeyAsync())
            await RegisterSimulatedAsync("E2E principale");
        using var challenge = await _Http.PostAsync("settings/production-passkey/challenge", null);
        var signature = await SignedAsync(challenge);
        (await _Http.PutAsJsonAsync($"settings/{PasskeySetting}", new { value = "false", signature })).EnsureSuccessStatusCode();
    }

    /// <summary>True if the stack's person has at least one active passkey.</summary>
    public async Task<bool> HasActivePasskeyAsync()
    {
        using var doc = JsonDocument.Parse(await _Http.GetStringAsync("me/passkeys"));
        return doc.RootElement.GetProperty("data").GetProperty("items").EnumerateArray().Any(p => !p.GetProperty("pending").GetBoolean());
    }

    /// <summary>Passkeys of the stack's person: (identifier, name, pending).</summary>
    public async Task<IReadOnlyList<(string Id, string Name, bool Pending)>> PasskeysAsync()
    {
        using var doc = JsonDocument.Parse(await _Http.GetStringAsync("me/passkeys"));
        return [.. doc.RootElement.GetProperty("data").GetProperty("items").EnumerateArray()
            .Select(p => (p.GetProperty("id").GetString()!, p.GetProperty("name").GetString()!, p.GetProperty("pending").GetBoolean()))];
    }

    public async Task RemovePasskeyAsync(string id) => (await _Http.DeleteAsync($"me/passkeys/{id}")).EnsureSuccessStatusCode();

    /// <summary>Adds a simulated passkey (development authentication): the response sends back the challenge as is.</summary>
    public async Task RegisterSimulatedAsync(string name)
    {
        using var challenge = await _Http.PostAsJsonAsync("me/passkeys/challenge", new { name });
        (await _Http.PostAsJsonAsync("me/passkeys", await SignedAsync(challenge))).EnsureSuccessStatusCode();
    }

    /// <summary>Answer of the simulated passkey to a challenge: identifier of the challenge and response.</summary>
    private static async Task<object> SignedAsync(HttpResponseMessage challenge)
    {
        challenge.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await challenge.Content.ReadAsStringAsync());
        var data = doc.RootElement.GetProperty("data");
        using var options = JsonDocument.Parse(data.GetProperty("options").GetString()!);
        // Signature: the passkey that answers is one of those the challenge allows; creation: none yet.
        var id = options.RootElement.TryGetProperty("allow", out var allow) && allow.GetArrayLength() > 0 ? allow[0].GetString() : null;
        var response = JsonSerializer.Serialize(new { simule = true, id, challenge = options.RootElement.GetProperty("challenge").GetString() });
        return new { challengeId = data.GetProperty("challengeId").GetString(), response };
    }

    /// <summary>Only one active passkey (created if needed), none pending any more.</summary>
    public async Task KeepOneActivePasskeyAsync()
    {
        if (!await HasActivePasskeyAsync())
            await RegisterSimulatedAsync("E2E principale");
        foreach (var pending in (await PasskeysAsync()).Where(p => p.Pending))
            await RemovePasskeyAsync(pending.Id);
        var active = (await PasskeysAsync()).Where(p => !p.Pending).Skip(1).ToList();
        foreach (var extra in active)
            await RemovePasskeyAsync(extra.Id);
    }

    /// <summary>Arming request of <paramref name="gesture" /> on VM <paramref name="vmId" />, made by an API key created for the occasion; its number.</summary>
    public async Task<long> TokenArmingRequestAsync(string datacenterId, string gesture, int vmId)
    {
        using var created = await _Http.PostAsJsonAsync("me/tokens", new { name = "e2e-armement-" + Guid.NewGuid().ToString("N")[..6], days = 1, scope = "*:w" });
        created.EnsureSuccessStatusCode();
        using var token = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        using var request = new HttpRequestMessage(HttpMethod.Post, $"datacenters/{datacenterId}/arming-requests")
        {
            Content = JsonContent.Create(new { gestures = new[] { gesture }, vmIds = new[] { vmId } }),
        };
        request.Headers.Authorization = new("Bearer", token.RootElement.GetProperty("data").GetProperty("token").GetString());
        using var asked = await _Http.SendAsync(request);
        asked.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await asked.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("data").GetProperty("id").GetInt64();
    }

    public void Dispose() => _Http.Dispose();
}
