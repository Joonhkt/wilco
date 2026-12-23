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

    /// <summary>First production Proxmox datacenter (identifier, name), otherwise null.</summary>
    public async Task<(string Id, string Name)?> ProductionAsync()
    {
        using var doc = JsonDocument.Parse(await _Http.GetStringAsync("datacenters"));
        foreach (var dc in doc.RootElement.GetProperty("data").EnumerateArray())
        {
            if (dc.GetProperty("protection").GetString() == "Production" && dc.GetProperty("kind").GetString() == "Pve")
                return (dc.GetProperty("id").GetString()!, dc.GetProperty("name").GetString()!);
        }

        return null;
    }

    public async Task DisarmAsync(string id) => (await _Http.DeleteAsync($"datacenters/{id}/arming")).EnsureSuccessStatusCode();

    public async Task SetPasskeyArmingAsync(bool on) =>
        (await _Http.PutAsJsonAsync($"settings/{PasskeySetting}", new { value = on ? "true" : "false" })).EnsureSuccessStatusCode();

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
        challenge.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await challenge.Content.ReadAsStringAsync());
        var data = doc.RootElement.GetProperty("data");
        using var options = JsonDocument.Parse(data.GetProperty("options").GetString()!);
        var response = JsonSerializer.Serialize(new { simule = true, challenge = options.RootElement.GetProperty("challenge").GetString() });
        (await _Http.PostAsJsonAsync("me/passkeys", new { challengeId = data.GetProperty("challengeId").GetString(), response })).EnsureSuccessStatusCode();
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
