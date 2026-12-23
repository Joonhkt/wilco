namespace Wilco.FakePve;

/// <summary>
///     Fake MSRC (Windows vulnerabilities, demo and tests: never the real database): GET /msrc/cvrf/v3.0/updates and /msrc/cvrf/v3.0/cvrf/{id},
///     in the
///     real format (that of api.msrc.microsoft.com, reduced to Windows Server 2022 and 2012 R2 and a few vulnerabilities; fictitious titles and
///     descriptions,
///     no Microsoft text). The simulated Windows VMs (FakeSoftware) are at the September patch: they lack the October one.
/// </summary>
public static class FakeMsrcApi
{
    /// <summary>Sample response ("updates", "cvrf-2026-Oct"), embedded in the assembly.</summary>
    public static string Sample(string name)
    {
        using var stream = typeof(FakeMsrcApi).Assembly.GetManifestResourceStream($"Wilco.FakePve.Msrc.{name}.json")
                           ?? throw new InvalidOperationException($"Réponse MSRC {name} absente");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static void Map(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapGet("/msrc/cvrf/v3.0/updates", () => Results.Text(Sample("updates"), "application/json; charset=utf-8"));
        var bulk = int.TryParse(Environment.GetEnvironmentVariable("FAKEMSRC_BULK"), out var n) ? Math.Clamp(n, 0, 20_000) : 0;
        var october = bulk > 0 ? WithBulk(Sample("cvrf-2026-Oct"), bulk) : Sample("cvrf-2026-Oct");
        app.MapGet("/msrc/cvrf/v3.0/cvrf/{id}", (string id) => id == "2026-Oct"
            ? Results.Text(october, "application/json; charset=utf-8")
            : Results.NotFound());
    }

    /// <summary>
    ///     "FAKEMSRC_BULK=4600": the October document inflated with <paramref name="count" /> Windows Server 2022 vulnerabilities (copies of
    ///     CVE-2026-100202, alternating severities), to measure a Windows VM with thousands of vulnerabilities; 0 by default.
    /// </summary>
    public static string WithBulk(string json, int count)
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
        var list = root["Vulnerability"]!.AsArray();
        var model = list.First(v => (string?)v!["CVE"] == "CVE-2026-100202")!;
        string[] ratings = ["Critical", "Important", "Important", "Moderate", "Low"];
        for (var i = 0; i < count; i++)
        {
            var copy = model.DeepClone();
            copy["CVE"] = $"CVE-2026-{200000 + i}";
            copy["Title"] = new System.Text.Json.Nodes.JsonObject { ["Value"] = $"Windows component remote code execution vulnerability #{i + 1}" };
            foreach (var threat in copy["Threats"]!.AsArray().Where(t => (int?)t!["Type"] == 3))
                threat!["Description"] = new System.Text.Json.Nodes.JsonObject { ["Value"] = ratings[i % ratings.Length] };
            list.Add(copy);
        }

        return root.ToJsonString();
    }
}
