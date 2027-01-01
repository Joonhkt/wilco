using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;

namespace Wilco.E2E.Tests.Support;

/// <summary>
///     What the tests expect of the local stack, read through its API (variable <c>WILCO_E2E_API</c>, http://localhost:5078 by default).
///     The datacenter is chosen by what it holds, never by its place in the list. Stack absent: test skipped; stack there without the
///     expected datacenter: test failed, a test that quietly skips itself hides a broken page.
/// </summary>
internal static class StackApi
{
    /// <summary>VMs of the demo that the tests act on.</summary>
    private static readonly int[] _ExpectedVms = [101, 102, 103];

    /// <summary>VM of the other datacenter (the application server of its first client).</summary>
    public const int SecondVmId = 5000;

    private static readonly HttpClient _Http = new()
    {
        BaseAddress = new Uri((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/api/"),
        Timeout = TimeSpan.FromSeconds(30),
    };

    /// <summary>Datacenter of the local stack.</summary>
    internal sealed record Datacenter(string Id, string Name, string ApiUrl, bool Production);

    /// <summary>Production Proxmox datacenter that holds VMs 101, 102 and 103.</summary>
    public static async Task<Datacenter> MainAsync()
    {
        foreach (var datacenter in (await DatacentersAsync()).Where(d => d.Production))
            if (await HoldsAsync(datacenter, _ExpectedVms))
                return datacenter;
        throw new AssertionException("aucun datacenter de production de la pile n'a les VM 101, 102 et 103.");
    }

    /// <summary>The other production datacenter, the one of the clients, with <see cref="SecondVmId" />.</summary>
    public static async Task<Datacenter> SecondAsync()
    {
        var main = await MainAsync();
        foreach (var datacenter in (await DatacentersAsync()).Where(d => d.Production && d.Id != main.Id))
            if (await HoldsAsync(datacenter, [SecondVmId]))
                return datacenter;
        throw new AssertionException($"aucun autre datacenter de production de la pile n'a la VM {SecondVmId}.");
    }

    public static async Task<IReadOnlyList<Datacenter>> DatacentersAsync() =>
    [
        .. (await DataAsync("datacenters")).EnumerateArray().Where(d => d.GetProperty("kind").GetString() == "Pve")
            .Select(d => new Datacenter(d.GetProperty("id").GetString()!, d.GetProperty("name").GetString()!, d.GetProperty("apiUrl").GetString()!,
                d.GetProperty("protection").GetString() == "Production"))
    ];

    /// <summary>The person of the stack (development authentication) as the audit log names them: "claire.dubois@example.com" is "Claire Dubois".</summary>
    public static async Task<string> PersonAsync()
    {
        var login = (await DataAsync("me/access")).GetProperty("displayName").GetString()!;
        var parts = login.Split('@')[0].Split('.');
        return parts.Length == 2 ? string.Join(' ', parts.Select(p => char.ToUpperInvariant(p[0]) + p[1..])) : login;
    }

    /// <summary>Name of a VM.</summary>
    public static async Task<string> VmNameAsync(Datacenter datacenter, int vmId) =>
        (await DataAsync($"datacenters/{datacenter.Id}/guests/{vmId}")).GetProperty("summary").GetProperty("name").GetString()!;

    /// <summary>Arms the datacenter with the code, like the window.</summary>
    public static async Task ArmAsync(string datacenterId)
    {
        using var asked = await _Http.PostAsync($"datacenters/{datacenterId}/arming/challenge", null);
        asked.EnsureSuccessStatusCode();
        var data = (await asked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        using var armed = await _Http.PostAsJsonAsync($"datacenters/{datacenterId}/arming",
            new { challengeId = data.GetProperty("challengeId").GetString(), code = data.GetProperty("code").GetString() });
        armed.EnsureSuccessStatusCode();
    }

    /// <summary>
    ///     Page of a client with everything that shows on it: Semaphore environment and update operation. Created on the pool "acme" when the
    ///     stack has none, then kept (the page of a client that has machines is not deleted).
    /// </summary>
    public static async Task<string> ClientAsync()
    {
        const string code = "acme";
        // The tests of unreachable connectors leave Semaphore switched off: back to the one of the demo.
        if (!(await DataAsync("integrations")).EnumerateArray().Any(i => i.GetProperty("type").GetString() == "Semaphore" && i.GetProperty("enabled").GetBoolean()))
        {
            using var connected = await _Http.PutAsJsonAsync("integrations/Semaphore", new
            {
                enabled = true, url = "http://semaphore.example.com:8090/semaphore", secret = "demo-semaphore-token", options = new { projectId = 1 }
            });
            connected.EnsureSuccessStatusCode();
        }

        if ((await DataAsync("clients-registry")).EnumerateArray().All(c => c.GetProperty("code").GetString() != code))
        {
            using var created = await _Http.PostAsJsonAsync("clients-registry", new
            {
                code, name = "Acme", datacenterId = (await SecondAsync()).Id, pool = code, semaphoreProjectId = 1, semaphoreEnvironmentId = 1, active = true
            });
            Assert.That(created.IsSuccessStatusCode, Is.True, await created.Content.ReadAsStringAsync());
        }

        if ((await DataAsync($"clients/{code}")).GetProperty("updateOperation").ValueKind == JsonValueKind.Null)
        {
            using var operation = await _Http.PostAsJsonAsync("clients-catalog", new
            {
                projectId = 1, templateId = 1, templateName = "client-update", label = "Mettre à jour", category = "Update", capability = "ClientsUpdate",
                confirmation = "Simple", active = true
            });
            Assert.That(operation.IsSuccessStatusCode, Is.True, await operation.Content.ReadAsStringAsync());
        }

        Assert.That((await DataAsync($"clients/{code}")).GetProperty("updateOperation").ValueKind, Is.EqualTo(JsonValueKind.Object), "la fiche propose la mise à jour");
        return code;
    }

    /// <summary>Sets the protection of a datacenter (Production, Test) and gives the previous one, to put it back.</summary>
    public static async Task<string> SetProtectionAsync(string id, string protection)
    {
        var body = System.Text.Json.Nodes.JsonNode.Parse((await DataAsync($"datacenters/{id}")).GetRawText())!.AsObject();
        var before = (string)body["protection"]!;
        body["protection"] = protection;
        using var saved = await _Http.PutAsJsonAsync($"datacenters/{id}", body);
        Assert.That(saved.IsSuccessStatusCode, Is.True, await saved.Content.ReadAsStringAsync());
        return before;
    }

    /// <summary>At least <paramref name="count" /> operations in the history: missing ones are launched (snapshot of one VM), then awaited.</summary>
    public static async Task EnsureOperationsAsync(int count)
    {
        var main = await MainAsync();
        var missing = count - (await DataAsync("jobs/history?pageSize=1")).GetProperty("total").GetInt32();
        if (missing > 0)
            await ArmAsync(main.Id);
        for (var i = 0; i < missing; i++)
        {
            using var response = await _Http.PostAsJsonAsync("guests/bulk-snapshot-job",
                new { targets = new[] { new { datacenterId = main.Id, vmId = _ExpectedVms[^1] } }, name = "e2e" + Guid.NewGuid().ToString("N")[..6] });
            response.EnsureSuccessStatusCode();
            var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString();
            for (var wait = 0; wait < 120 && !(await DataAsync($"jobs/{id}")).GetProperty("isFinished").GetBoolean(); wait++)
                await Task.Delay(500);
        }

        if (missing > 0)
            (await _Http.DeleteAsync($"datacenters/{main.Id}/arming")).EnsureSuccessStatusCode();
    }

    /// <summary>Runs SQL on the database of the stack, with the command of <c>WILCO_E2E_PSQL</c>.</summary>
    public static async Task SqlAsync(string psql, string sql)
    {
        var start = new ProcessStartInfo("bash") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(psql);
        using var process = Process.Start(start)!;
        await process.StandardInput.WriteAsync(sql);
        process.StandardInput.Close();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.That(process.ExitCode, Is.Zero, await error);
    }

    public static async Task<JsonElement> DataAsync(string path)
    {
        try
        {
            using var document = JsonDocument.Parse(await _Http.GetStringAsync(path));
            return document.RootElement.GetProperty("data").Clone();
        }
        catch (HttpRequestException ex) when (ex.StatusCode is null)
        {
            throw new IgnoreException("pile locale absente.");
        }
    }

    private static async Task<bool> HoldsAsync(Datacenter datacenter, IEnumerable<int> vms)
    {
        foreach (var vm in vms)
        {
            using var response = await _Http.GetAsync($"datacenters/{datacenter.Id}/guests/{vm}");
            if (!response.IsSuccessStatusCode)
                return false;
        }

        return true;
    }
}
