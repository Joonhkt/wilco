using System.Net.Http.Json;
using System.Text.Json;

namespace Wilco.E2E.Tests.Parcours;

/// <summary>
///     Base of the multi-page journeys ("fresh" stack: two production datacenters, qprod1 and qprod2). A journey chains at least three
///     pages and checks that what one page did shows up on the following ones; the API is used to set and undo the initial state.
/// </summary>
public abstract class ParcoursTest : Support.E2EPageTest
{
    protected static readonly HttpClient Http = new()
    {
        BaseAddress = new Uri((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/api/"),
        Timeout = TimeSpan.FromSeconds(30),
    };

    private readonly List<string> _Armed = [];

    /// <summary>Id of the datacenter with this name; the test is skipped if the stack does not have this datacenter (stack other than "fresh").</summary>
    protected static async Task<string> DatacenterIdAsync(string name)
    {
        try
        {
            using var list = JsonDocument.Parse(await Http.GetStringAsync("datacenters"));
            var dc = list.RootElement.GetProperty("data").EnumerateArray().FirstOrDefault(d => d.GetProperty("name").GetString() == name);
            if (dc.ValueKind != JsonValueKind.Object)
                Assert.Ignore($"datacenter « {name} » absent de la pile (relancer par pile.sh fresh).");
            return dc.GetProperty("id").GetString()!;
        }
        catch (HttpRequestException)
        {
            Assert.Ignore("pile locale absente.");
            return "";
        }
    }

    protected async Task ArmAsync(string datacenterId)
    {
        using var challenge = JsonDocument.Parse(await (await Http.PostAsync($"datacenters/{datacenterId}/arming/challenge", null)).Content.ReadAsStringAsync());
        var data = challenge.RootElement.GetProperty("data");
        using var armed = await Http.PostAsJsonAsync($"datacenters/{datacenterId}/arming",
            new { challengeId = data.GetProperty("challengeId").GetString(), code = data.GetProperty("code").GetString() });
        armed.EnsureSuccessStatusCode();
        _Armed.Add(datacenterId);
    }

    [TearDown]
    public async Task DisarmAllAsync()
    {
        foreach (var id in _Armed)
            await Http.DeleteAsync($"datacenters/{id}/arming");
        _Armed.Clear();
    }
}
