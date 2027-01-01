using System.Globalization;
using Microsoft.AspNetCore.Http.Features;

namespace Wilco.FakePve;

/// <summary>
///     Fake Proxmox VE API server (/api2/json): the endpoints used by wilco,
///     in the same format as Proxmox ("{ data }" responses, 500 errors with HTTP reason, UPID, booleans as 0/1).
///     Used for the demo (docker-compose.yml (demo profile)) and the API integration tests.
/// </summary>
public static partial class FakePveApp
{
    /// <summary>Named HTTP client to the other fake clusters (FAKEPVE_PEERS): the tests plug it into their in-memory servers.</summary>
    public const string PeersHttpClient = FakeRemoteMigration.ClientName;

    public static WebApplication Build(FakePveOptions options, string[]? args = null, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(args ?? []);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        configure?.Invoke(builder);
        // State of the fake PVE in the services: a test drives it (Ceph incident…) without an API endpoint that does not exist on Proxmox.
        var state = options.IsPbs ? null : new FakePveState(options);
        if (state is not null)
            builder.Services.AddSingleton(state);
        // Fake PBS: its state too, so that a test reads what was set (accounts, ACLs of the PBS identities).
        var pbsState = state is null ? new FakePbsState(options) : null;
        if (pbsState is not null)
            builder.Services.AddSingleton(pbsState);
        // Other fake clusters (Move: remote_migrate, shared PBS).
        builder.Services.AddHttpClient(FakeRemoteMigration.ClientName);
        // "pbs" storage linked to the fake PBS (FAKEPVE_PBS_URL): content read and backups written over there, like the real one.
        if (state is not null && options.PbsUrl is not null)
        {
            builder.Services.AddHttpClient(FakePbsLink.ClientName, client => client.Timeout = TimeSpan.FromSeconds(3));
            builder.Services.AddSingleton<FakePbsLink>();
            builder.Services.AddHostedService(sp => sp.GetRequiredService<FakePbsLink>());
        }

        var app = builder.Build();
        app.UseWebSockets();
        app.Use(async (context, next) => await HandleAsync(context, next, options, state));
        if (state is null)
            FakePbsApi.Map(app.MapGroup("/api2/json"), pbsState!);
        else
            Map(app.MapGroup("/api2/json"), state);
        app.MapGet("/", () => Results.Text($"Faux {(options.IsPbs ? "Proxmox Backup Server" : "Proxmox VE")} « {options.ClusterName} » — API sur /api2/json",
            "text/plain; charset=utf-8"));
        return app;
    }

    private static async Task HandleAsync(HttpContext context, RequestDelegate next, FakePveOptions options, FakePveState? state)
    {
        if (context.Request.Path.StartsWithSegments("/api2/json", StringComparison.Ordinal))
        {
            // Session of a root account ("wilco creates the token"): ticket, then accounts, roles, ACLs and token.
            if (state is not null && await state.RootAccessAsync(context))
                return;
            // PBS: two known tokens (the application's one and a token without rights), whose identity is used for the ACL checks.
            var authenticated = options.IsPbs
                ? FakePbsState.Authenticate(context, options)
                : string.Equals(context.Request.Headers.Authorization.ToString(), $"PVEAPIToken={options.TokenId}={options.TokenSecret}",
                    StringComparison.Ordinal) || state?.AuthenticateIdentity(context.Request.Headers.Authorization.ToString()) == true
                  || state?.AuthenticateRootToken(context.Request.Headers.Authorization.ToString()) == true;
            if (!authenticated)
            {
                await ErrorAsync(context, 401, "authentication failure");
                return;
            }

            // Silent datacenter: the request waits to be released (or cut by the caller).
            if (state?.Held is { } held)
                await held.WaitAsync(context.RequestAborted);

            // Slow datacenter (FAKEPVE_LATENCY_MS): each request, read or write, answers after this delay.
            if ((state?.Latency ?? options.Latency) is { } latency && latency > TimeSpan.Zero)
                await Task.Delay(latency, context.RequestAborted);

            // Connection badges of the demo: slow ping, lost pings (connection cut, like a lost packet), skewed clock.
            if (context.Request.Path.Equals("/api2/json/version", StringComparison.Ordinal))
            {
                if (options.PingLatency > TimeSpan.Zero)
                    await Task.Delay(options.PingLatency, context.RequestAborted);
                if (options.PingLossPercent > 0 && Random.Shared.Next(100) < options.PingLossPercent)
                {
                    context.Abort();
                    return;
                }
            }

            // Node targeted by the request (/api2/json/nodes/{nœud}/…), read once for the two refusals below.
            var path = context.Request.Path.Value ?? "";
            var node = state is not null && NodeSegment().Match(path) is { Success: true } target ? Uri.UnescapeDataString(target.Groups[1].Value) : null;

            // Node powered off (shutdown, reboot): any request targeting it is relayed to it by the entry node and fails (595), like
            // Proxmox; tasks, logs, VMs and containers included.
            if (state is not null && node is not null && state.IsOffline(node))
            {
                await ErrorAsync(context, 595, $"Connection refused (node '{node}' is offline)");
                return;
            }

            // Tests: a failing read as long as its path is set (cluster unreadable for a moment).
            if (state?.UnreadablePath is { } unreadable && HttpMethods.IsGet(context.Request.Method) && path.Contains(unreadable, StringComparison.Ordinal))
            {
                await ErrorAsync(context, 500, "got timeout");
                return;
            }

            // Tests: a write refused, or done without its answer coming back.
            if (state?.OnWrite is { } onWrite && !HttpMethods.IsGet(context.Request.Method) && onWrite(context.Request.Method, path) is var fault and not WriteFault.None)
            {
                if (fault == WriteFault.AnswerLost)
                    await WithoutAnswerAsync(context, next);
                await ErrorAsync(context, 500, fault == WriteFault.Locked ? "VM is locked (backup)" : "got timeout");
                return;
            }

            if (state?.UnreadableAfter is { } trigger && HttpMethods.IsGet(context.Request.Method) && path.EndsWith(trigger, StringComparison.Ordinal))
            {
                state.UnreadableAfter = null;
                state.UnreadablePath = state.UnreadableThen;
            }

            // Tests: firewall of a node unreadable (missing right), like Proxmox (403).
            if (state is not null && node is not null && path.Contains("/firewall/", StringComparison.Ordinal) && state.FirewallUnreadable.Contains(node))
            {
                await ErrorAsync(context, 403, $"Permission check failed (/nodes/{node}, Sys.Audit)");
                return;
            }

            if (options.ClockSkew != TimeSpan.Zero)
            {
                context.Response.OnStarting(() =>
                {
                    context.Response.Headers.Date = (DateTimeOffset.UtcNow + options.ClockSkew).ToString("R", CultureInfo.InvariantCulture);
                    return Task.CompletedTask;
                });
            }
        }

        try
        {
            await next(context);
        }
        catch (FakePveException ex)
        {
            await ErrorAsync(context, ex.Status, ex.Message, ex.Errors);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !context.Response.HasStarted)
        {
            // Failure of the fake Proxmox: a 500 response like that of a real server (the product transport never sees a raw exception), with the type
            // and the faulty line in the message so that the failure does not pass for an ordinary error.
            await ErrorAsync(context, 500, Describe(ex));
        }
    }

    /// <summary>Runs the request and throws its answer away.</summary>
    private static async Task WithoutAnswerAsync(HttpContext context, RequestDelegate next)
    {
        var body = context.Response.Body;
        await using var lost = new MemoryStream();
        context.Response.Body = lost;
        try
        {
            await next(context);
        }
        finally
        {
            context.Response.Body = body;
        }

        context.Response.Headers.Clear();
    }

    /// <summary>Type, message and first stack line of an exception of the fake Proxmox, to read it in the message of an error or of a task.</summary>
    internal static string Describe(Exception ex) => $"{ex.GetType().Name}: {ex.Message} @ {ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}";

    private static async Task ErrorAsync(HttpContext context, int status, string message, IReadOnlyDictionary<string, string>? errors = null)
    {
        context.Response.StatusCode = status;
        // Proxmox carries the message in the HTTP reason ("500 VM 100 already running") and in the body.
        if (context.Features.Get<IHttpResponseFeature>() is { } feature)
            feature.ReasonPhrase = message;
        var body = new Dictionary<string, object?> { ["data"] = null, ["message"] = message + "\n" };
        if (errors is { Count: > 0 })
            body["errors"] = errors;
        await context.Response.WriteAsJsonAsync(body, FakeJson.Proxmox);
    }

    internal static IResult Data(object? data) => Results.Json(new Dictionary<string, object?> { ["data"] = data }, FakeJson.Proxmox);

    /// <summary>Response with an attribute next to "data" (e.g. "changes" of a node's network), omitted if it is null.</summary>
    internal static IResult Data(object? data, string attribute, object? value) =>
        Results.Json(value is null ? new Dictionary<string, object?> { ["data"] = data } : new Dictionary<string, object?> { ["data"] = data, [attribute] = value }, FakeJson.Proxmox);

    /// <summary>
    ///     Page of a task log, like Proxmox (PVE and PBS): <paramref name="limit" /> lines from line
    ///     <paramref name="start" /> (0: the first one), each numbered from 1 ("n") with its text ("t").
    /// </summary>
    internal static List<Dictionary<string, object?>> LogPage(IReadOnlyList<string> lines, int start, int limit) =>
        lines.Select((line, i) => new Dictionary<string, object?> { ["n"] = i + 1, ["t"] = line })
            .Skip(Math.Max(0, start)).Take(Math.Max(0, limit)).ToList();

    internal static async Task<Dictionary<string, string>> FormAsync(HttpRequest request)
    {
        if (!request.HasFormContentType)
            return new Dictionary<string, string>(StringComparer.Ordinal);
        if (!request.ContentType!.StartsWith("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
        {
            var form = await request.ReadFormAsync();
            return form.ToDictionary(kv => kv.Key, kv => kv.Value.ToString(), StringComparer.Ordinal);
        }

        // Read by hand: the ASP.NET form reader refuses "%00", which Proxmox accepts (separator of termproxy's cmd-opts).
        using var reader = new StreamReader(request.Body);
        var body = await reader.ReadToEndAsync();
        static string Decode(string text) => Uri.UnescapeDataString(text.Replace('+', ' '));
        return body.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .GroupBy(pair => Decode(pair[0]), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => string.Join(',', g.Select(pair => pair.Length > 1 ? Decode(pair[1]) : "")), StringComparer.Ordinal);
    }

    private static bool Flag(IReadOnlyDictionary<string, string> form, string key) => form.TryGetValue(key, out var value) && value is "1" or "true";

    /// <summary>max_restart / max_relocate of an HA resource: integer from 0 to 10, otherwise 400 like Proxmox; absent: null.</summary>
    private static int? HaLimit(IReadOnlyDictionary<string, string> form, string key) =>
        !form.TryGetValue(key, out var value) ? null
        : int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var limit) && limit <= 10 ? limit
        : throw new FakePveException(400, "Parameter verification failed.");

    private static void Map(RouteGroupBuilder api, FakePveState state)
    {
        api.MapGet("/version", () => Data(FakePveState.Version()));
        api.MapGet("/cluster/status", () => Data(state.ClusterStatus()));
        api.MapGet("/nodes", () => Data(state.NodeList()));
        // type=vm (console of a VM): VMs and containers only, like Proxmox.
        // type=node (trials of the return from a maintenance): nodes only.
        api.MapGet("/cluster/resources", (string? type) => Data((type switch
        {
            "vm" => state.Resources().Where(r => r.GetValueOrDefault("type") is "qemu" or "lxc").ToList(),
            "node" => state.Resources().Where(r => r.GetValueOrDefault("type") is "node").ToList(),
            _ => state.Resources()
        }).Where(r => r.GetValueOrDefault("vmid") is not int vmId || !state.HiddenGuests.ContainsKey(vmId)).ToList()));
        api.MapGet("/cluster/tasks", () => Data(state.Tasks(null, null, 200)));
        api.MapGet("/cluster/ha/resources", () => Data(state.HaResources()));
        api.MapGet("/cluster/nextid", (int? vmid) => Data(state.NextId(vmid)));
        api.MapGet("/cluster/ha/status/current", () => Data(state.HaStatus()));
        api.MapGet("/cluster/ha/status/manager_status", () => Data(state.HaManagerStatus()));
        FakePvePoolsApi.Map(api, state);
        FakePveMaterielApi.Map(api, state);
        FakePvePbsApi.Map(api, state);
        FakePveBackupVolumesApi.Map(api, state);
        FakePvePurgeApi.Map(api, state);
        FakePveLaboApi.Map(api, state);
        FakePveClientChecksApi.Map(api, state);
        FakePveRetraitNoeudApi.Map(api, state);
        FakePveConfigClusterApi.Map(api, state);
        FakePveStorageAddApi.Map(api, state);
        FakePveNotificationsApi.Map(api, state);

        api.MapPost("/cluster/ha/status/disarm-ha", async (HttpRequest request) =>
        {
            state.SetHaArmed(false, (await FormAsync(request)).GetValueOrDefault("resource-mode"));
            return Data(null);
        });
        api.MapPost("/cluster/ha/status/arm-ha", () =>
        {
            state.SetHaArmed(true, null);
            return Data(null);
        });
        api.MapPost("/cluster/ha/resources", async (HttpRequest request) =>
        {
            var form = await FormAsync(request);
            var sid = form.GetValueOrDefault("sid") ?? throw new FakePveException(400, "sid: property is missing");
            var (restart, relocate) = (HaLimit(form, "max_restart"), HaLimit(form, "max_relocate"));
            state.SetHa(sid, form.GetValueOrDefault("state"), form.GetValueOrDefault("comment"), create: true, form.GetValueOrDefault("group"));
            state.SetHaLimits(sid, restart, relocate);
            return Data(null);
        });
        api.MapPut("/cluster/ha/resources/{sid}", async (string sid, HttpRequest request) =>
        {
            var form = await FormAsync(request);
            var (restart, relocate) = (HaLimit(form, "max_restart"), HaLimit(form, "max_relocate"));
            state.SetHa(sid, form.GetValueOrDefault("state"), form.GetValueOrDefault("comment"), create: false, form.GetValueOrDefault("group"),
                form.GetValueOrDefault("delete"));
            state.SetHaLimits(sid, restart, relocate);
            state.SetHaFailback(sid, form.GetValueOrDefault("failback"));
            return Data(null);
        });
        // Migration request to HA ("Skip" of an HA migration: reverse request towards the source): accepted, without effect in the demo.
        api.MapPost("/cluster/ha/resources/{sid}/migrate", async (string sid, HttpRequest request) =>
        {
            var form = await FormAsync(request);
            _ = form.GetValueOrDefault("node") ?? throw new FakePveException(400, "node: property is missing");
            return Data(null);
        });
        api.MapDelete("/cluster/ha/resources/{sid}", (string sid) =>
        {
            state.RemoveHa(sid);
            return Data(null);
        });

        // --- VM / CT ---
        var guest = api.MapGroup("/nodes/{node}/{type:regex(^(qemu|lxc)$)}/{vmid:int}");
        FakeVnc.Map(guest, state);
        guest.MapGet("/status/current", (string node, string type, int vmid) => Data(state.GuestStatus(state.Guest(node, type, vmid))));
        guest.MapPost("/monitor", async (string node, string type, int vmid, HttpRequest request) =>
        {
            var form = await FormAsync(request);
            state.Monitor(state.Guest(node, type, vmid), form.GetValueOrDefault("command") ?? "");
            return Data("");
        });
        // Key sent to a VM (Windows 11 template: Enter to boot from the CD in UEFI).
        guest.MapPut("/sendkey", async (string node, string type, int vmid, HttpRequest request) =>
        {
            var form = await FormAsync(request);
            if (type != "qemu")
                throw new FakePveException(501, $"Method 'PUT /nodes/{node}/lxc/{vmid}/sendkey' not implemented");
            state.SendKey(state.Guest(node, type, vmid), form.GetValueOrDefault("key"));
            return Data(null);
        });
        guest.MapPost("/status/{action}", async (string node, string type, int vmid, string action, HttpRequest request) =>
        {
            var form = await FormAsync(request);
            var timeout = int.TryParse(form.GetValueOrDefault("timeout"), CultureInfo.InvariantCulture, out var t) ? t : 180;
            state.RequireClientRight(state.Guest(node, type, vmid), "VM.PowerMgmt");
            return Data(state.Power(state.Guest(node, type, vmid), action, timeout, form.GetValueOrDefault("overrule-shutdown") == "1",
                form.GetValueOrDefault("forceStop") is "1" or "true"));
        });
        guest.MapGet("/config", (string node, string type, int vmid, string? current) =>
        {
            if (state.UnreadableConfigs.Contains(vmid))
                throw new FakePveException(500, "got timeout");
            var read = state.Guest(node, type, vmid);
            var config = state.Config(read, current is "1" or "true").ToDictionary(c => c.Key, object (c) => c.Value);
            config["digest"] = state.ConfigDigest(read);
            if (read.RawLxc.Count > 0)
                config["lxc"] = read.RawLxc;
            return Data(config);
        });
        guest.MapGet("/pending", (string node, string type, int vmid) => Data(state.PendingConfig(state.Guest(node, type, vmid))));
        guest.MapPut("/config", async (string node, string type, int vmid, HttpRequest request) =>
        {
            state.SetConfig(state.Guest(node, type, vmid), await FormAsync(request));
            return Data(null);
        });
        guest.MapGet("/agent/network-get-interfaces", (string node, string type, int vmid) =>
            Data(state.AgentInterfaces(state.Guest(node, type, vmid))));
        guest.MapGet("/agent/get-osinfo", (string node, string type, int vmid) => Data(state.AgentOsInfo(state.Guest(node, type, vmid))));
        // File from a backup put back into the VM: written then read back by the guest agent.
        guest.MapPost("/agent/file-write", async (string node, string type, int vmid, HttpRequest request) =>
        {
            var form = await FormAsync(request);
            state.AgentFileWrite(state.Guest(node, type, vmid), form.GetValueOrDefault("file"), form.GetValueOrDefault("content"), form.GetValueOrDefault("encode"));
            return Data(null);
        });
        guest.MapGet("/agent/file-read", (string node, string type, int vmid, string? file) => Data(state.AgentFileRead(state.Guest(node, type, vmid), file)));
        guest.MapGet("/cloudinit", (string node, string type, int vmid) => Data(state.CloudInitValues(state.Guest(node, type, vmid))));
        guest.MapPut("/cloudinit", (string node, string type, int vmid) =>
        {
            state.RegenerateCloudInit(state.Guest(node, type, vmid));
            return Data(null);
        });
        guest.MapGet("/cloudinit/dump", (string node, string type, int vmid, HttpRequest request) =>
            Data(state.CloudInitDump(state.Guest(node, type, vmid), request.Query["type"].ToString())));
        guest.MapGet("/interfaces", (string node, string type, int vmid) => Data(state.LxcInterfaces(state.Guest(node, type, vmid))));
        guest.MapPost("/clone", async (string node, string type, int vmid, HttpRequest request) =>
        {
            var form = await FormAsync(request);
            var newId = int.TryParse(form.GetValueOrDefault("newid"), CultureInfo.InvariantCulture, out var id)
                ? id
                : throw new FakePveException(400, "newid: property is missing");
            return Data(state.Clone(state.Guest(node, type, vmid), newId, form.GetValueOrDefault("name"), Flag(form, "full"),
                form.GetValueOrDefault("pool"), form.GetValueOrDefault("target"), form.GetValueOrDefault("storage")));
        });
        guest.MapDelete("", (string node, string type, int vmid) => Data(state.Destroy(state.Guest(node, type, vmid))));
        guest.MapPost("/template", (string node, string type, int vmid) =>
            type == "qemu"
                ? Data(state.ConvertToTemplate(state.Guest(node, type, vmid)))
                : throw new FakePveException(501, $"Method 'POST /nodes/{node}/lxc/{vmid}/template' not implemented"));
        guest.MapPut("/resize", async (string node, string type, int vmid, HttpRequest request) =>
        {
            var form = await FormAsync(request);
            return Data(state.Resize(state.Guest(node, type, vmid), form.GetValueOrDefault("disk"), form.GetValueOrDefault("size")));
        });
        guest.MapGet("/rrddata", (string node, string type, int vmid, string? timeframe) =>
            Data(state.Rrd(state.Guest(node, type, vmid), timeframe ?? "hour")));

        guest.MapGet("/snapshot", (string node, string type, int vmid) => Data(state.Snapshots(state.Guest(node, type, vmid))));
        guest.MapGet("/feature", (string node, string type, int vmid, string? feature) =>
            Data(new { hasFeature = feature == "snapshot" && FakePveState.CanSnapshot(state.Guest(node, type, vmid)) ? 1 : 0, nodes = Array.Empty<string>() }));
        guest.MapPost("/snapshot", async (string node, string type, int vmid, HttpRequest request) =>
        {
            var form = await FormAsync(request);
            var name = form.GetValueOrDefault("snapname") ?? throw new FakePveException(400, "snapname: property is missing");
            var g = state.Guest(node, type, vmid);
            // Like Proxmox: a template does not take snapshots.
            if (g.Template)
                throw new FakePveException(500, "you can't take a snapshot if it's a template");
            if (!FakePveState.CanSnapshot(g))
                throw new FakePveException(500, "snapshot feature is not available");
            return Data(state.CreateSnapshot(g, name, form.GetValueOrDefault("description"), Flag(form, "vmstate")));
        });
        guest.MapGet("/snapshot/{name}/config", (string node, string type, int vmid, string name) =>
            Data(state.SnapshotConfig(state.Guest(node, type, vmid), name)));
        guest.MapPost("/snapshot/{name}/rollback", async (string node, string type, int vmid, string name, HttpRequest request) =>
        {
            var form = await FormAsync(request);
            var g = state.Guest(node, type, vmid);
            if (g.Template)
                throw new FakePveException(500, "you can't rollback if vm is a template");
            return Data(state.RollbackSnapshot(g, name, Flag(form, "start")));
        });
        guest.MapDelete("/snapshot/{name}", (string node, string type, int vmid, string name) =>
            Data(state.DeleteSnapshot(state.Guest(node, type, vmid), name)));

        guest.MapGet("/migrate", (string node, string type, int vmid) =>
            Data(type == "qemu" ? state.MigratePrecondition(state.Guest(node, type, vmid)) : state.ContainerMigratePrecondition(state.Guest(node, type, vmid))));
        guest.MapPost("/migrate", async (string node, string type, int vmid, HttpRequest request) =>
        {
            var form = await FormAsync(request);
            var target = form.GetValueOrDefault("target") ?? throw new FakePveException(400, "target: property is missing");
            return Data(state.Migrate(state.Guest(node, type, vmid), target, Flag(form, "online"), Flag(form, "restart"), Flag(form, "with-local-disks"),
                form.GetValueOrDefault(type == "lxc" ? "target-storage" : "targetstorage")));
        });
        // Move: to another cluster (POST remote_migrate at departure, mtunnel on arrival).
        guest.MapPost("/remote_migrate", async (string node, string type, int vmid, HttpRequest request, IHttpClientFactory http) =>
            await FakeRemoteMigration.StartAsync(state, http, node, type, vmid, await FormAsync(request)));
        guest.MapPost("/mtunnel", async (string node, string type, int vmid, HttpRequest request) =>
            FakeRemoteMigration.Receive(state, node, type, vmid, await FormAsync(request)));
        guest.MapPost("/move_disk", async (string node, string type, int vmid, HttpRequest request) =>
        {
            var form = await FormAsync(request);
            return Data(state.MoveDisk(state.Guest(node, type, vmid), form.GetValueOrDefault("disk") ?? "",
                form.GetValueOrDefault("storage") ?? "", Flag(form, "delete")));
        });
        guest.MapPost("/move_volume", async (string node, string type, int vmid, HttpRequest request) =>
        {
            var form = await FormAsync(request);
            return Data(state.MoveDisk(state.Guest(node, type, vmid), form.GetValueOrDefault("volume") ?? "",
                form.GetValueOrDefault("storage") ?? "", Flag(form, "delete")));
        });

        // --- Node: storages, backups, tasks ---
        api.MapGet("/nodes/{node}/storage", (string node, string? content) => Data(state.NodeStorages(node, content)));
        api.MapGet("/nodes/{node}/syslog", (string node, string? since, string? until, int? start, int? limit, string? service) =>
            service == "pvedaemon" ? Data(FakePveState.Syslog(node, until)) : state.Syslog(node, since, until, start, limit) is var (rows, total) ? Data(rows, "total", total) : Data(null));
        api.MapGet("/nodes/{node}/storage/{storage}/content", async (string node, string storage, string? content, int? vmid, HttpContext context) =>
            Data(context.RequestServices.GetService<FakePbsLink>() is { } link
                ? await link.StorageContentAsync(node, storage, content, vmid, context.RequestAborted)
                : state.StorageContentData(node, storage, content, vmid)));
        // ISO: upload (multipart), download by the node, deletion.
        api.MapPost("/nodes/{node}/storage/{storage}/upload", async (string node, string storage, HttpRequest request) =>
        {
            if (!request.HasFormContentType)
                throw new FakePveException(400, "filename: property is missing and it is not optional");
            var form = await request.ReadFormAsync();
            var file = form.Files.GetFile("filename") ?? throw new FakePveException(400, "filename: property is missing and it is not optional");
            return Data(state.AddIso(node, storage, form["content"].ToString(), file.FileName, file.Length, false));
        });
        api.MapPost("/nodes/{node}/storage/{storage}/download-url", async (string node, string storage, HttpRequest request) =>
        {
            var form = await FormAsync(request);
            if (form.GetValueOrDefault("url") is not { Length: > 0 })
                throw new FakePveException(400, "url: property is missing and it is not optional");
            // Requested checksum: the fake file has no content, a checksum starting with eight zeros is "wrong" (refused like Proxmox).
            if (form.GetValueOrDefault("checksum") is { Length: > 0 } sum)
            {
                // Comme Proxmox : md5, sha1, sha224, sha256, sha384, sha512 (Debian publie SHA512SUMS).
                if (form.GetValueOrDefault("checksum-algorithm") is not ("md5" or "sha1" or "sha224" or "sha256" or "sha384" or "sha512"))
                    throw new FakePveException(400, "checksum-algorithm: property is missing and it is not optional");
                if (sum.StartsWith("00000000", StringComparison.Ordinal))
                    throw new FakePveException(500, "checksum verification failed - expected " + sum + ", got 9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08");
            }

            return Data(state.AddIso(node, storage, form.GetValueOrDefault("content"), form.GetValueOrDefault("filename"), 612L << 20, true));
        });
        api.MapDelete("/nodes/{node}/storage/{storage}/content/{volume}", (string node, string storage, string volume) =>
            Data(state.DeleteIso(node, storage, Uri.UnescapeDataString(volume))));
        api.MapGet("/nodes/{node}/vzdump/extractconfig", (string node, string? volume) =>
            Data(state.BackupConfig(node, volume ?? throw new FakePveException(400, "volume: property is missing and it is not optional"))));
        api.MapGet("/access/permissions", (string? path) => Data(state.Permissions(path)));
        // ACL: like a real token without Permissions.Modify, the list comes back empty ("Check rights" then writes "<rôle>").
        // API token of an account: "expire" in Unix seconds, 0 = never; refused (403) without the User.Modify right, like a real token.
        api.MapGet("/access/users/{userid}/token/{tokenid}", (string userid, string tokenid) =>
            state.Options.TokenExpiresInDays is { } days
                ? Data(new Dictionary<string, object?> { ["privsep"] = 1, ["expire"] = DateTimeOffset.UtcNow.AddDays(days).ToUnixTimeSeconds() })
                : Data(new Dictionary<string, object?> { ["privsep"] = 1, ["expire"] = 0 }));
        // Files of a PBS backup: listing of a folder, download of a file or of a folder as .zip.
        api.MapGet("/nodes/{node}/storage/{storage}/file-restore/list", async (string storage, string? volume, string? filepath, HttpContext context) =>
            Data(await state.FileRestoreListAsync(storage, volume, filepath, context.RequestAborted)));
        api.MapGet("/nodes/{node}/storage/{storage}/file-restore/download", async (string storage, string? volume, string? filepath, string? tar, HttpContext context) =>
        {
            var (content, contentType) = await state.FileRestoreDownloadAsync(storage, volume, filepath, tar, context.RequestAborted);
            return Results.Bytes(content, contentType);
        });
        api.MapPost("/nodes/{node}/vzdump", async (string node, HttpRequest request) =>
        {
            var form = await FormAsync(request);
            // vmid: a list (pve-vmid-list, "100,101" or "100 101"), like Proxmox; "Run now" sends the VMs of a node.
            state.VzdumpForms.Enqueue(form);
            var ids = (form.GetValueOrDefault("vmid") ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (ids.Length == 0 || ids.Any(i => !int.TryParse(i, CultureInfo.InvariantCulture, out _)))
                throw new FakePveException(400, "vmid: invalid format");
            var vmids = ids.Select(i => int.Parse(i, CultureInfo.InvariantCulture)).Distinct().ToList();
            var storage = form.GetValueOrDefault("storage") ?? "local";
            return Data(vmids.Count == 1
                ? state.Backup(node, vmids[0], storage, form.GetValueOrDefault("notes-template"), Flag(form, "protected"))
                : state.BackupMany(node, vmids, storage, form.GetValueOrDefault("notes-template"), Flag(form, "protected")));
        });
        // Downloadable container templates (New LXC) and their download to a storage.
        api.MapGet("/nodes/{node}/aplinfo", (string node) => Data(state.Appliances(node)));
        api.MapPost("/nodes/{node}/aplinfo", async (string node, HttpRequest request) =>
        {
            var form = await FormAsync(request);
            return Data(state.DownloadAppliance(node, form.GetValueOrDefault("storage"), form.GetValueOrDefault("template")));
        });
        // Creation: restore of a backup (archive / ostemplate + restore), empty VM ("New VM…": new disk, ISO), or
        // container from a template ("New LXC").
        api.MapPost("/nodes/{node}/{type:regex(^(qemu|lxc)$)}", async (string node, string type, HttpRequest request, IHttpClientFactory http) =>
        {
            var form = await FormAsync(request);
            if (!int.TryParse(form.GetValueOrDefault("vmid"), CultureInfo.InvariantCulture, out var vmid))
                throw new FakePveException(400, "vmid: invalid format");
            var archive = type == "lxc" ? (Flag(form, "restore") ? form.GetValueOrDefault("ostemplate") : null) : form.GetValueOrDefault("archive");
            if (archive is null && type == "qemu")
                return Data(state.CreateVm(node, vmid, form));
            if (archive is null)
                return Data(state.CreateContainer(node, vmid, form));
            // Backup of another cluster on the shared PBS (Relocate): its configuration is read where it was made.
            var remote = state.NeedsRemoteConfig(vmid, archive) ? await FakeRemoteMigration.RemoteBackupConfigAsync(http, state.Options, archive) : null;
            return Data(state.Restore(node, type, vmid, archive, form.GetValueOrDefault("storage"), Flag(form, "force"), Flag(form, "start"),
                form.GetValueOrDefault(type == "lxc" ? "hostname" : "name"), remote, !form.ContainsKey("unique") && remote is not null, form));
        });
        api.MapGet("/nodes/{node}/tasks", (string node, int? vmid, int? limit, string? typefilter, long? since, long? until, int? start, string? source, string? userfilter) =>
            source is null or "archive" or "active" or "all"
                ? Data(state.Tasks(node, vmid, limit ?? 50, typefilter, since, start ?? 0, until, source ?? "archive", userfilter))
                : throw new FakePveException(400, $"source: value '{source}' does not have a value in the enumeration 'archive, active, all'"));
        api.MapGet("/nodes/{node}/version", (string node) => Data(state.NodeVersion(node)));
        api.MapGet("/nodes/{node}/status", async (string node) =>
        {
            // Tests of the firewall's automatic rollback: read held back, or node cut off by the change that was kept.
            if (state.FirewallStatusHold is { } hold)
                await hold.Task;
            state.CheckFwApiCut(node);
            return Data(state.Audited($"/nodes/{node}", () => state.NodeStatus(node)));
        });
        api.MapGet("/nodes/{node}/capabilities/qemu/cpu", (string node) => Data(state.Audited($"/nodes/{node}", () => state.QemuCpuModels(node))));
        api.MapGet("/nodes/{node}/rrddata", (string node, string? timeframe) => Data(state.NodeRrd(node, timeframe ?? "hour")));
        api.MapGet("/nodes/{node}/storage/{storage}/rrddata", (string node, string storage, string? timeframe) =>
            Data(state.StorageRrd(node, storage, timeframe ?? "hour")));
        api.MapGet("/nodes/{node}/apt/update", (string node) => Data(state.Audited($"/nodes/{node}", () => state.AptUpdates(node))));
        // Changelog of a package (real format: { data: "apt changelog text" }), read by maintenance.
        api.MapGet("/nodes/{node}/apt/changelog", (string node, string name, string? version) => Data(state.Audited($"/nodes/{node}", () =>
            $"{name} ({version ?? "1.0-1"}) trixie; urgency=medium\n\n  * Corrige un plantage au démarrage.\n  * Sécurité : CVE-2025-12345.\n\n -- Proxmox Support Team <support@proxmox.com>  Mon, 03 Nov 2026 10:00:00 +0100\n\n{name} (0.9-1) trixie; urgency=medium\n\n  * Ancienne entrée.\n")));
        api.MapPost("/nodes/{node}/apt/update", (string node) => Data(state.AptRefresh(node)));
        api.MapGet("/nodes/{node}/certificates/info", (string node) => Data(state.Audited($"/nodes/{node}", () => state.Certificates(node))));
        FakePveCephApi.Map(api, state);
        FakePveCephSetupApi.Map(api, state);
        FakePveState.MapCephCreate(api, state);
        FakePveCephCoherenceApi.Map(api, state);
        FakePveCephDestroyApi.Map(api, state);
        api.MapGet("/nodes/{node}/tasks/{upid}/status", (string node, string upid) => Data(state.TaskStatus(node, upid)));
        api.MapGet("/nodes/{node}/tasks/{upid}/log", (string node, string upid, int? start, int? limit) =>
            Data(state.TaskLog(node, upid, start ?? 0, limit ?? 50)));
        api.MapDelete("/nodes/{node}/tasks/{upid}", (string node, string upid) =>
        {
            state.StopTask(node, upid);
            return Data(null);
        });

        FakePveResilienceApi.Map(api, state);
        FakePveNoeudsApi.Map(api, state);
        FakePveReseauNoeudApi.Map(api, state);
        FakePveCoherenceApi.Map(api, state);
        FakePveIdentityApi.Map(api, state);
        FakePveCertificatsApi.Map(api, state);
        FakePveReseauApi.Map(api, state);
        FakePveSdnApi.Map(api, state);
        FakePveMaintenanceApi.Map(api, state);
        FakePveAjoutNoeudApi.Map(api, state);
        FakePveNouvelHoteApi.Map(api, state);
        FakePvePareFeuSdnApi.Map(api, state);
    }

    /// <summary>Node targeted by a request (/api2/json/nodes/{nœud}/…).</summary>
    [System.Text.RegularExpressions.GeneratedRegex("^/api2/json/nodes/([^/]+)(?:/|$)")]
    private static partial System.Text.RegularExpressions.Regex NodeSegment();
}
