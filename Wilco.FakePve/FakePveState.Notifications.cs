namespace Wilco.FakePve;

/// <summary>
///     Cluster notifications in the real format ("Proxmox alerts"): GET·POST /cluster/notifications/endpoints/sendmail,
///     PUT·DELETE …/sendmail/{name}, GET·POST /cluster/notifications/matchers, PUT·DELETE …/matchers/{name}, POST
///     /cluster/notifications/targets/{name}/test. At the start, like Proxmox: the built-in "mail-to-root" target and the
///     "default-matcher" rule. An address ending in "@refuse.test" makes the test fail (500, relay message), like a relay that refuses.
/// </summary>
public sealed partial class FakePveState
{
    private readonly List<Dictionary<string, object?>> _NotificationTargets =
        [new() { ["name"] = "mail-to-root", ["mailto-user"] = new List<string> { "root@pam" }, ["comment"] = "Send mails to root@pam's email address", ["origin"] = "builtin" }];

    private readonly List<Dictionary<string, object?>> _NotificationMatchers =
        [new() { ["name"] = "default-matcher", ["target"] = new List<string> { "mail-to-root" }, ["comment"] = "Route all notifications to mail-to-root", ["origin"] = "builtin" }];

    /// <summary>Domain whose test mails the fake relay refuses.</summary>
    public const string RefusedMailDomain = "@refuse.test";

    /// <summary>For the tests: number of test mails sent per target.</summary>
    public int NotificationTests(string name)
    {
        lock (_Lock)
            return _NotificationTestCount.GetValueOrDefault(name);
    }

    private readonly Dictionary<string, int> _NotificationTestCount = new(StringComparer.Ordinal);

    /// <summary>For the tests: removes the created targets and rules, test counters reset (the Proxmox ones stay).</summary>
    public void ResetNotifications()
    {
        lock (_Lock)
        {
            _NotificationTargets.RemoveAll(e => (string?)e["origin"] != "builtin");
            _NotificationMatchers.RemoveAll(e => (string?)e["origin"] != "builtin");
            _NotificationTestCount.Clear();
        }
    }

    /// <summary>GET of the sendmail targets or of the rules (copies), as Proxmox returns them.</summary>
    public List<Dictionary<string, object?>> NotificationList(bool matchers)
    {
        lock (_Lock)
            return [.. (matchers ? _NotificationMatchers : _NotificationTargets).Select(e => new Dictionary<string, object?>(e))];
    }

    /// <summary>POST: free name (otherwise 500 like Proxmox), "mailto" or "target" as a list.</summary>
    internal void NotificationCreate(bool matcher, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureAllowed("/mapping/notification", "Mapping.Modify");
            var name = form.GetValueOrDefault("name");
            if (string.IsNullOrWhiteSpace(name))
                throw FakePveException.Param("name", "property is missing and it is not optional");
            var list = matcher ? _NotificationMatchers : _NotificationTargets;
            if (_NotificationTargets.Concat(_NotificationMatchers).Any(e => (string?)e["name"] == name && list.Contains(e)))
                throw new FakePveException(500, $"cannot add {(matcher ? "matcher" : "endpoint")} '{name}': entity with name '{name}' already exists");
            var entry = new Dictionary<string, object?> { ["name"] = name, ["origin"] = "user-created" };
            ApplyNotification(entry, form);
            if (matcher && entry.GetValueOrDefault("target") is List<string> targets && targets.FirstOrDefault(t => _NotificationTargets.All(e => (string?)e["name"] != t)) is { } unknown)
                throw new FakePveException(500, $"cannot add matcher '{name}': target '{unknown}' does not exist");
            list.Add(entry);
        }
    }

    internal void NotificationUpdate(bool matcher, string name, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureAllowed("/mapping/notification", "Mapping.Modify");
            var entry = (matcher ? _NotificationMatchers : _NotificationTargets).FirstOrDefault(e => (string?)e["name"] == name)
                        ?? throw new FakePveException(500, $"could not update {(matcher ? "matcher" : "endpoint")} '{name}': entity does not exist");
            ApplyNotification(entry, form);
        }
    }

    internal void NotificationDelete(bool matcher, string name)
    {
        lock (_Lock)
        {
            EnsureAllowed("/mapping/notification", "Mapping.Modify");
            var list = matcher ? _NotificationMatchers : _NotificationTargets;
            var entry = list.FirstOrDefault(e => (string?)e["name"] == name)
                        ?? throw new FakePveException(500, $"could not delete {(matcher ? "matcher" : "endpoint")} '{name}': entity does not exist");
            if ((string?)entry["origin"] == "builtin")
                throw new FakePveException(500, $"cannot delete built-in entity '{name}'");
            list.Remove(entry);
        }
    }

    /// <summary>Test mail of a target: 500 if it does not exist, or if its address is refused by the fake relay.</summary>
    internal void NotificationTest(string name)
    {
        lock (_Lock)
        {
            var target = _NotificationTargets.FirstOrDefault(e => (string?)e["name"] == name)
                         ?? throw new FakePveException(500, $"could not notify via target '{name}': target does not exist");
            if (target.GetValueOrDefault("mailto") is List<string> to && to.Any(a => a.EndsWith(RefusedMailDomain, StringComparison.OrdinalIgnoreCase)))
                throw new FakePveException(500, $"could not notify via target '{name}': 550 relay refused");
            _NotificationTestCount[name] = _NotificationTestCount.GetValueOrDefault(name) + 1;
        }
    }

    /// <summary>Fields of a POST or PUT: lists for mailto, target and match-severity; "delete" removes keys.</summary>
    private static void ApplyNotification(Dictionary<string, object?> entry, IReadOnlyDictionary<string, string> form)
    {
        foreach (var (key, value) in form)
        {
            switch (key)
            {
                case "name":
                    break;
                case "delete":
                    foreach (var removed in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        entry.Remove(removed);
                    break;
                case "mailto" or "target" or "match-severity" or "mailto-user":
                    entry[key] = value.Split(key == "match-severity" ? ';' : ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                    break;
                case "disable":
                    entry[key] = value == "1" ? 1 : 0;
                    break;
                default:
                    entry[key] = value;
                    break;
            }
        }
    }
}

/// <summary>Cluster notification routes (FakePveState.Notifications).</summary>
internal static class FakePveNotificationsApi
{
    public static void Map(RouteGroupBuilder api, FakePveState state)
    {
        api.MapGet("/cluster/notifications/endpoints/sendmail", () => FakePveApp.Data(state.NotificationList(matchers: false)));
        api.MapGet("/cluster/notifications/matchers", () => FakePveApp.Data(state.NotificationList(matchers: true)));
        api.MapPost("/cluster/notifications/endpoints/sendmail", async (HttpRequest request) =>
        {
            state.NotificationCreate(false, await FakePveApp.FormAsync(request));
            return FakePveApp.Data(null);
        });
        api.MapPost("/cluster/notifications/matchers", async (HttpRequest request) =>
        {
            state.NotificationCreate(true, await FakePveApp.FormAsync(request));
            return FakePveApp.Data(null);
        });
        api.MapPut("/cluster/notifications/endpoints/sendmail/{name}", async (string name, HttpRequest request) =>
        {
            state.NotificationUpdate(false, name, await FakePveApp.FormAsync(request));
            return FakePveApp.Data(null);
        });
        api.MapPut("/cluster/notifications/matchers/{name}", async (string name, HttpRequest request) =>
        {
            state.NotificationUpdate(true, name, await FakePveApp.FormAsync(request));
            return FakePveApp.Data(null);
        });
        api.MapDelete("/cluster/notifications/endpoints/sendmail/{name}", (string name) =>
        {
            state.NotificationDelete(false, name);
            return FakePveApp.Data(null);
        });
        api.MapDelete("/cluster/notifications/matchers/{name}", (string name) =>
        {
            state.NotificationDelete(true, name);
            return FakePveApp.Data(null);
        });
        api.MapPost("/cluster/notifications/targets/{name}/test", (string name) =>
        {
            state.NotificationTest(name);
            return FakePveApp.Data(null);
        });
    }
}
