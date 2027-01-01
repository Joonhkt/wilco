using System.Globalization;
using System.Text.Json.Nodes;

namespace Wilco.FakePve;

/// <summary>
///     Fake Terrakube (demo and tests), in the real format of its JSON:API: <c>/api/v1/organization</c>, <c>…/workspace</c> (read and
///     creation), <c>…/workspace/{id}/variable</c>, <c>…/history</c> (state <c>output</c> link), <c>…/template</c>, <c>…/job</c> (creation,
///     status, approval or rejection by PATCH) and its steps (<c>…/job/{id}/step</c>, text output), the raw state under <c>/tfstate/v1/…</c>
///     (<c>terraform.tfstate</c> v4 format) and the discovery <c>/.well-known/terraform.json</c>. <c>Authorization: Bearer</c> token
///     required (401 otherwise). A workspace "cl-10" describes the VLANs of client no. 10 of the fake Metz Proxmox (FAKEPVE_CLIENT_VLANS)
///     with a range changed since (2103) and its last machine absent from the state (outside OpenTofu); a workspace "cl-13" keeps a single
///     VM: planning the network of no. 13 there would destroy it (plan refused by wilco). A job waits for its approval after the plan
///     (<c>waitingApproval</c>).
/// </summary>
public static class FakeTerrakubeApi
{
    public const string Organization = "8c1b2a40-0000-4000-8000-000000000001";
    public const string OrganizationName = "demo";
    public const string Workspace = "8c1b2a40-0000-4000-8000-000000000010";
    public const string WorkspaceName = "cl-10";
    public const string LoneWorkspaceName = "cl-13";
    public const string History = "8c1b2a40-0000-4000-8000-000000000100";
    public const string JobTemplateName = "Plan, approbation, application";

    public static void Map(RouteGroupBuilder terrakube, string token, FakeTerrakubeState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        terrakube.MapGet("/.well-known/terraform.json", () => Results.Json(new JsonObject
        {
            ["modules.v1"] = "/registry/v1/modules/", ["state.v2"] = "/remote/tfe/v2/", ["tfe.v2"] = "/remote/tfe/v2/", ["tfe.v2.1"] = "/remote/tfe/v2/"
        }));
        var api = terrakube.MapGroup("").AddEndpointFilter(async (context, next) =>
            context.HttpContext.Request.Headers.Authorization.ToString() == $"Bearer {token}"
                ? await next(context)
                : Results.Json(new JsonObject { ["errors"] = new JsonArray(new JsonObject { ["detail"] = "Unauthorized" }) }, statusCode: 401));
        api.MapGet("/api/v1/organization", () => Data(Item("organization", Organization, new JsonObject { ["name"] = OrganizationName, ["disabled"] = false })));
        api.MapGet("/api/v1/organization/{org}/workspace", (string org) => org == Organization ? Data([.. state.Workspaces().Select(WorkspaceItem)]) : NotFound());
        api.MapPost("/api/v1/organization/{org}/workspace", async (string org, HttpRequest request) =>
            org == Organization && await Body(request) is { } attributes && attributes["name"]?.GetValue<string>() is { Length: > 0 } name
                ? Data(WorkspaceItem(state.AddWorkspace(name)))
                : NotFound());
        api.MapGet("/api/v1/organization/{org}/template", (string org) => org == Organization
            ? Data(Item("template", "tpl-1", new JsonObject { ["name"] = JobTemplateName, ["description"] = "plan, approbation, application" }))
            : NotFound());
        api.MapGet("/api/v1/organization/{org}/workspace/{ws}/variable", (string org, string ws) =>
            org == Organization && state.Find(ws) is { } w
                ? Data([.. state.Variables(w).Select(v => Item("variable", v.Id, new JsonObject
                {
                    ["key"] = v.Key, ["value"] = v.Value, ["category"] = "TERRAFORM", ["hcl"] = v.Hcl, ["sensitive"] = false
                }))])
                : NotFound());
        api.MapPost("/api/v1/organization/{org}/workspace/{ws}/variable", async (string org, string ws, HttpRequest request) =>
            org == Organization && state.Find(ws) is { } w && await Body(request) is { } a && state.SetVariable(w, null, a) is { } id
                ? Data(Item("variable", id, a))
                : NotFound());
        api.MapMethods("/api/v1/organization/{org}/workspace/{ws}/variable/{id}", ["PATCH"], async (string org, string ws, string id, HttpRequest request) =>
            org == Organization && state.Find(ws) is { } w && await Body(request) is { } a && state.SetVariable(w, id, a) is not null ? Results.NoContent() : NotFound());
        api.MapGet("/api/v1/organization/{org}/workspace/{ws}/history", (string org, string ws, HttpRequest request) =>
            org == Organization && state.Find(ws) is { } w
                ? Data([.. state.Histories(w).Select(h => Item("history", h.Id, new JsonObject
                {
                    ["output"] = $"{request.Scheme}://{request.Host}{request.PathBase}/terrakube/tfstate/v1/organization/{org}/workspace/{ws}/state/{h.Id}.json",
                    ["serial"] = 7, ["createdDate"] = h.At, ["lineage"] = "4f3c"
                }))])
                : NotFound());
        api.MapGet("/api/v1/organization/{org}/workspace/{ws}/job", (string org, string ws) => org == Organization && state.Find(ws) is { } w
            ? Data([.. state.Jobs(w).Select(JobItem)])
            : NotFound());
        api.MapPost("/api/v1/organization/{org}/job", async (string org, HttpRequest request) =>
        {
            var body = await Json(request);
            var ws = body?["data"]?["relationships"]?["workspace"]?["data"]?["id"]?.GetValue<string>();
            return org == Organization && ws is not null && state.Find(ws) is { } w ? Data(JobItem(state.Plan(w))) : NotFound();
        });
        api.MapGet("/api/v1/organization/{org}/job/{id}", (string org, string id) => org == Organization && state.Job(id) is { } job ? Data(JobItem(job)) : NotFound());
        api.MapMethods("/api/v1/organization/{org}/job/{id}", ["PATCH"], async (string org, string id, HttpRequest request) =>
            org != Organization || state.Job(id) is not { } job || await Body(request) is not { } a || a["status"]?.GetValue<string>() is not { } status
                ? NotFound()
                : state.Decide(job, status)
                    ? Results.NoContent()
                    : Results.Json(new JsonObject { ["errors"] = new JsonArray(new JsonObject { ["detail"] = "Job is not waiting for approval" }) }, statusCode: 400));
        api.MapGet("/api/v1/organization/{org}/job/{id}/step", (string org, string id, HttpRequest request) =>
            org == Organization && state.Job(id) is { } job
                ? Data([.. state.Steps(job).Select((_, i) => Item("step", $"{id}-{i + 1}", new JsonObject
                {
                    ["stepNumber"] = (i + 1) * 100, ["status"] = "completed",
                    ["output"] = $"{request.Scheme}://{request.Host}{request.PathBase}/terrakube/tfoutput/v1/organization/{org}/job/{id}/step/{i + 1}"
                }))])
                : NotFound());
        // Like Terrakube: an output is a file, 406 to whoever asks for another type.
        api.MapGet("/tfoutput/v1/organization/{org}/job/{id}/step/{step:int}", (string org, string id, int step, HttpRequest request) =>
            !request.GetTypedHeaders().Accept.Any(a => a.MediaType == "*/*" || a.MediaType == "application/octet-stream") ? Results.StatusCode(StatusCodes.Status406NotAcceptable)
            : org == Organization && state.Job(id) is { } job && state.Steps(job) is var steps && step >= 1 && step <= steps.Count
                ? Results.Text(steps[step - 1], "text/plain")
                : NotFound());
        api.MapGet("/tfstate/v1/organization/{org}/workspace/{ws}/state/{file}", (string org, string ws, string file) =>
            org == Organization && state.Find(ws) is { } w && state.Histories(w).FirstOrDefault(h => file == $"{h.Id}.json") is { } h ? Results.Json(h.State) : NotFound());
    }

    /// <summary>State of client no. 10 (first Metz client): the VNets of its 3 zones, their ranges, its pool and its machines except the last.</summary>
    public static JsonObject State()
    {
        var client = FakeMetzClients.All[0];
        var resources = new JsonArray();
        foreach (var (suffix, zone) in FakeMetzClients.Zones)
        {
            var name = suffix + "10";
            resources.Add(Resource("proxmox_virtual_environment_sdn_vnet", "net", new JsonObject
            {
                ["id"] = name, ["zone"] = "vlans", ["tag"] = FakeMetzClients.ZoneTag(10, zone), ["alias"] = client.Code
            }));
            var network = FakeMetzClients.ZoneNetwork(10, zone);
            resources.Add(Resource("proxmox_virtual_environment_sdn_subnet", "sub", new JsonObject
            {
                ["id"] = $"vlans-{network}-24", ["vnet"] = name, ["cidr"] = network + "/24", ["gateway"] = FakeMetzClients.ZoneGateway(10, zone)
            }));
        }

        resources.Add(Resource("proxmox_virtual_environment_pool", "client", new JsonObject { ["pool_id"] = client.Code, ["comment"] = client.Name }));
        foreach (var vm in client.Vms.Take(client.Vms.Count - 1))
            resources.Add(Resource("proxmox_virtual_environment_vm", vm.Role, new JsonObject
            {
                ["vm_id"] = vm.VmId, ["name"] = vm.Name, ["node_name"] = "pve1", ["pool_id"] = client.Code,
                // A state also holds secrets: wilco must never copy them.
                ["initialization"] = new JsonArray(new JsonObject { ["user_account"] = new JsonArray(new JsonObject { ["password"] = "secret-de-l-etat" }) })
            }));
        return StateOf(resources);
    }

    internal static JsonObject StateOf(JsonArray resources) => new()
    {
        ["version"] = 4, ["terraform_version"] = "1.10.0", ["serial"] = 7, ["lineage"] = "4f3c", ["outputs"] = new JsonObject(), ["resources"] = resources
    };

    internal static JsonObject Resource(string type, string name, JsonObject attributes, string? key = null)
    {
        var instance = new JsonObject { ["schema_version"] = 0, ["attributes"] = attributes };
        if (key is not null)
            instance["index_key"] = key;
        return new JsonObject
        {
            ["mode"] = "managed", ["type"] = type, ["name"] = name, ["provider"] = "provider[\"registry.opentofu.org/bpg/proxmox\"]",
            ["instances"] = new JsonArray(instance)
        };
    }

    private static JsonObject WorkspaceItem(FakeTerrakubeWorkspace w) =>
        Item("workspace", w.Id, new JsonObject { ["name"] = w.Name, ["deleted"] = false, ["iacType"] = "tofu" });

    private static JsonObject JobItem(FakeTerrakubeJob job) =>
        Item("job", job.Id, new JsonObject { ["status"] = job.Status, ["createdDate"] = job.At });

    private static async Task<JsonObject?> Json(HttpRequest request) => await JsonNode.ParseAsync(request.Body) as JsonObject;

    private static async Task<JsonObject?> Body(HttpRequest request) => (await Json(request))?["data"]?["attributes"] as JsonObject;

    private static JsonObject Item(string type, string id, JsonObject attributes) =>
        new() { ["type"] = type, ["id"] = id, ["attributes"] = attributes.DeepClone() };

    private static IResult Data(params JsonObject[] items) => Results.Json(new JsonObject { ["data"] = new JsonArray([.. items]) }, contentType: "application/vnd.api+json");

    private static IResult NotFound() => Results.Json(new JsonObject { ["errors"] = new JsonArray(new JsonObject { ["detail"] = "Not found" }) }, statusCode: 404);
}

/// <summary>Workspaces, variables and jobs of the fake Terrakube (one instance per fake service).</summary>
public sealed class FakeTerrakubeState
{
    private readonly Lock _Lock = new();
    private readonly List<FakeTerrakubeWorkspace> _Workspaces = [];
    private readonly List<FakeTerrakubeJob> _Jobs = [];
    private int _Next = 100;

    public FakeTerrakubeState()
    {
        var client10 = new FakeTerrakubeWorkspace(FakeTerrakubeApi.Workspace, FakeTerrakubeApi.WorkspaceName);
        client10.Histories.Add(new FakeTerrakubeHistory(FakeTerrakubeApi.History, "2026-11-13T14:12:00Z", FakeTerrakubeApi.State()));
        _Jobs.Add(new FakeTerrakubeJob("42", client10, "completed", "2026-11-13T14:10:00Z", []));
        // No. 13: a workspace that keeps a single VM (no VLAN, so no client detected); planning a network there would destroy it.
        var lone = new FakeTerrakubeWorkspace("8c1b2a40-0000-4000-8000-000000000013", FakeTerrakubeApi.LoneWorkspaceName);
        lone.Histories.Add(new FakeTerrakubeHistory("8c1b2a40-0000-4000-8000-000000000113", "2026-11-12T09:00:00Z", FakeTerrakubeApi.StateOf(
            [FakeTerrakubeApi.Resource("proxmox_virtual_environment_vm", "db", new JsonObject { ["vm_id"] = 5902, ["name"] = "cl13-db-02", ["node_name"] = "pve1" })])));
        _Workspaces.AddRange([client10, lone]);
    }

    /// <summary>Jobs launched since startup (not the initial one): workspace and status, oldest to newest.</summary>
    public IReadOnlyList<(string Workspace, string Status)> Launched()
    {
        lock (_Lock)
            return [.. _Jobs.Skip(1).Select(j => (j.Workspace.Name, j.Status))];
    }

    internal IReadOnlyList<FakeTerrakubeWorkspace> Workspaces()
    {
        lock (_Lock)
            return [.. _Workspaces];
    }

    internal FakeTerrakubeWorkspace? Find(string id)
    {
        lock (_Lock)
            return _Workspaces.FirstOrDefault(w => w.Id == id);
    }

    internal FakeTerrakubeWorkspace AddWorkspace(string name)
    {
        lock (_Lock)
        {
            var workspace = new FakeTerrakubeWorkspace(Guid.NewGuid().ToString(), name);
            _Workspaces.Add(workspace);
            return workspace;
        }
    }

    internal IReadOnlyList<FakeTerrakubeHistory> Histories(FakeTerrakubeWorkspace workspace)
    {
        lock (_Lock)
            return [.. workspace.Histories];
    }

    internal IReadOnlyList<(string Key, string Id, string Value, bool Hcl)> Variables(FakeTerrakubeWorkspace workspace)
    {
        lock (_Lock)
            return [.. workspace.Variables.Select(v => (v.Key, v.Value.Id, v.Value.Value, v.Value.Hcl))];
    }

    /// <summary>Sets a variable (creation without <paramref name="id" />, otherwise modification); null if the targeted variable does not exist.</summary>
    internal string? SetVariable(FakeTerrakubeWorkspace workspace, string? id, JsonObject attributes)
    {
        lock (_Lock)
        {
            var key = attributes["key"]?.GetValue<string>() ?? workspace.Variables.FirstOrDefault(v => v.Value.Id == id).Key;
            if (key is null || (id is not null && workspace.Variables.All(v => v.Value.Id != id)))
                return null;
            id ??= (_Next++).ToString(CultureInfo.InvariantCulture);
            workspace.Variables[key] = (id, attributes["value"]?.GetValue<string>() ?? "", attributes["hcl"]?.GetValue<bool>() ?? false);
            return id;
        }
    }

    internal IReadOnlyList<FakeTerrakubeJob> Jobs(FakeTerrakubeWorkspace workspace)
    {
        lock (_Lock)
            return [.. _Jobs.Where(j => j.Workspace == workspace)];
    }

    internal FakeTerrakubeJob? Job(string id)
    {
        lock (_Lock)
            return _Jobs.FirstOrDefault(j => j.Id == id);
    }

    internal IReadOnlyList<string> Steps(FakeTerrakubeJob job)
    {
        lock (_Lock)
            return [.. job.Steps];
    }

    /// <summary>Plan job: the workspace variables compared with its last state; it waits for its approval.</summary>
    internal FakeTerrakubeJob Plan(FakeTerrakubeWorkspace workspace)
    {
        lock (_Lock)
        {
            var vars = new JsonObject();
            foreach (var (key, (_, value, hcl)) in workspace.Variables)
                vars[key] = hcl ? JsonNode.Parse(value) : JsonValue.Create(value);
            var existing = workspace.Histories.Count == 0 ? [] : workspace.Histories[^1].State["resources"]?.AsArray().Select(FakeOpenTofu.Address).ToList() ?? [];
            var job = new FakeTerrakubeJob((_Next++).ToString(CultureInfo.InvariantCulture), workspace, "waitingApproval",
                DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture), vars);
            job.Steps.Add(string.Join('\n', FakeOpenTofu.Plan(vars, existing)));
            _Jobs.Add(job);
            return job;
        }
    }

    /// <summary>PATCH of the status: "approved" applies (the workspace state becomes that of the variables), "rejected" refuses; otherwise false.</summary>
    internal bool Decide(FakeTerrakubeJob job, string status)
    {
        lock (_Lock)
        {
            if (job.Status != "waitingApproval" || status is not ("approved" or "rejected"))
                return false;
            if (status == "rejected")
            {
                job.Status = "rejected";
                return true;
            }

            var resources = FakeOpenTofu.Resources(job.Variables);
            job.Workspace.Histories.Add(new FakeTerrakubeHistory(Guid.NewGuid().ToString(), DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                FakeTerrakubeApi.StateOf(resources)));
            job.Steps.Add(string.Create(CultureInfo.InvariantCulture, $"Apply complete! Resources: {resources.Count} added, 0 changed, 0 destroyed."));
            job.Status = "completed";
            return true;
        }
    }
}

internal sealed record FakeTerrakubeHistory(string Id, string At, JsonObject State);

internal sealed class FakeTerrakubeWorkspace(string id, string name)
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public List<FakeTerrakubeHistory> Histories { get; } = [];
    public Dictionary<string, (string Id, string Value, bool Hcl)> Variables { get; } = new(StringComparer.Ordinal);
}

internal sealed class FakeTerrakubeJob(string id, FakeTerrakubeWorkspace workspace, string status, string at, JsonObject variables)
{
    public string Id { get; } = id;
    public FakeTerrakubeWorkspace Workspace { get; } = workspace;
    public string Status { get; set; } = status;
    public string At { get; } = at;
    public JsonObject Variables { get; } = variables;
    public List<string> Steps { get; } = [];
}

/// <summary>
///     Fake OpenTofu shared by the fake Terrakube and Semaphore: resources wanted by the variables of the "client network" module
///     (3 VNets, 3 subnets, the pool) and output of a plan in the real format ("# address will be created", "Plan: N to add…").
/// </summary>
internal static class FakeOpenTofu
{
    public static JsonArray Resources(JsonObject vars)
    {
        var resources = new JsonArray();
        var zone = vars["sdn_zone"]?.GetValue<string>() ?? "clients";
        foreach (var (key, vlan) in vars["vlans"] as JsonObject ?? [])
        {
            var vnet = vlan?["vnet_name"]?.GetValue<string>() ?? key;
            resources.Add(FakeTerrakubeApi.Resource("proxmox_virtual_environment_sdn_vnet", "net", new JsonObject
            {
                ["id"] = vnet, ["zone"] = zone, ["tag"] = vlan?["vlan_id"]?.DeepClone(), ["alias"] = vlan?["alias"]?.DeepClone()
            }, key));
            resources.Add(FakeTerrakubeApi.Resource("proxmox_virtual_environment_sdn_subnet", "sub", new JsonObject
            {
                ["vnet"] = vnet, ["cidr"] = vlan?["subnet"]?.DeepClone(), ["gateway"] = vlan?["gateway"]?.DeepClone()
            }, key));
        }

        // Machines of the environment: one VM or container per entry of "machines".
        foreach (var (name, machine) in vars["machines"] as JsonObject ?? [])
        {
            var lxc = machine?["kind"]?.GetValue<string>() == "lxc";
            resources.Add(FakeTerrakubeApi.Resource(lxc ? "proxmox_virtual_environment_container" : "proxmox_virtual_environment_vm", "machine", new JsonObject
            {
                ["name"] = name, ["pool_id"] = vars["pool"]?.DeepClone(), ["cores"] = machine?["cores"]?.DeepClone(), ["memory"] = machine?["memory"]?.DeepClone()
            }, name));
        }

        if (vars["pool"]?.GetValue<string>() is { Length: > 0 } pool)
        {
            resources.Add(FakeTerrakubeApi.Resource("proxmox_virtual_environment_pool", "client",
                new JsonObject { ["pool_id"] = pool, ["comment"] = vars["client_name"]?.DeepClone() }));
        }

        return resources;
    }

    /// <summary>OpenTofu address of a state resource (<c>type.nom</c>, <c>["clé"]</c> for a loop).</summary>
    public static string Address(JsonNode? resource)
    {
        var key = resource?["instances"]?[0]?["index_key"]?.GetValue<string>();
        return $"{resource?["type"]}.{resource?["name"]}{(key is null ? "" : $"[\"{key}\"]")}";
    }

    public static IReadOnlyList<string> Plan(JsonObject vars, IReadOnlyCollection<string> existing)
    {
        var wanted = Resources(vars).Select(Address).ToList();
        var add = wanted.Where(a => !existing.Contains(a)).ToList();
        var destroy = existing.Where(a => !wanted.Contains(a)).ToList();
        List<string> lines = ["OpenTofu used the selected providers to generate the following execution plan.", "", "OpenTofu will perform the following actions:", ""];
        lines.AddRange(add.Select(a => $"  # {a} will be created"));
        lines.AddRange(destroy.Select(a => $"  # {a} will be destroyed"));
        lines.Add("");
        lines.Add(add.Count + destroy.Count == 0
            ? "No changes. Your infrastructure matches the configuration."
            : string.Create(CultureInfo.InvariantCulture, $"Plan: {add.Count} to add, 0 to change, {destroy.Count} to destroy."));
        return lines;
    }
}
