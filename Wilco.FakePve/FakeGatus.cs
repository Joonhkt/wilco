using System.Globalization;
using System.Text.Json.Nodes;

namespace Wilco.FakePve;

/// <summary>
///     Fake Gatus (demo and tests), in the real format of its REST API: <c>/health</c>, <c>/api/v1/endpoints/statuses</c> (list of probes with
///     "key", "name", "group" and "results": "success", "timestamp", "duration" in nanoseconds) and
///     <c>/api/v1/endpoints/{key}/uptimes/30d</c> (a number from 0 to 1). One probe is failing (Citadelle's portal).
/// </summary>
public static class FakeGatusApi
{
    private static readonly (string Group, string Name, bool Up, double Uptime)[] Endpoints =
    [
        ("acme", "Portail", true, 0.9998), ("acme", "MariaDB", true, 1.0), ("citadelle", "Portail", false, 0.9421), ("eole", "Portail", true, 0.9990)
    ];

    private static string Key(string group, string name) =>
        string.Join('_', new[] { group, name }.Select(p => p.Trim().ToLowerInvariant().Replace('/', '-').Replace('_', '-').Replace(' ', '-').Replace(',', '-').Replace('.', '-').Replace('#', '-').Replace('+', '-').Replace('&', '-')));

    public static void Map(RouteGroupBuilder gatus, TimeProvider? time = null)
    {
        var clock = time ?? TimeProvider.System;
        gatus.MapGet("/health", () => Results.Json(new JsonObject { ["status"] = "UP" }));
        gatus.MapGet("/api/v1/endpoints/statuses", () =>
        {
            var now = clock.GetUtcNow();
            var list = new JsonArray();
            foreach (var (group, name, up, _) in Endpoints)
                list.Add(new JsonObject
                {
                    ["name"] = name, ["group"] = group, ["key"] = Key(group, name),
                    ["results"] = new JsonArray(new JsonObject
                    {
                        ["status"] = up ? 200 : 500, ["success"] = up, ["timestamp"] = now.ToString("O", CultureInfo.InvariantCulture), ["duration"] = 38_000_000L,
                        // Expiry of the presented certificate (Go duration in nanoseconds), as Gatus gives it for an HTTPS probe.
                        ["certificateExpiration"] = (3L + name.Length * 7 % 90) * 86_400_000_000_000L
                    })
                });
            return Results.Json(list);
        });
        gatus.MapGet("/api/v1/endpoints/{key}/uptimes/{period}", (string key, string period) =>
            Endpoints.Where(e => Key(e.Group, e.Name) == key).Select(e => (double?)e.Uptime).FirstOrDefault() is { } uptime && period == "30d"
                ? Results.Text(uptime.ToString("0.####", CultureInfo.InvariantCulture), "application/json")
                : Results.NotFound());
    }
}
