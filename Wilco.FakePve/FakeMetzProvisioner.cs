using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.WebUtilities;

namespace Wilco.FakePve;

/// <summary>Continuation of a fake Semaphore task played on the fake Proxmox Metz: deployment or destruction of a client.</summary>
internal abstract record FakeMetzEffect;

/// <summary>
///     Deployment of a client: pool (comment = company name), one VM per role cloned from its template, VLAN, application version,
///     storage of the clones and size ("taille" questionnaire: S, M or L).
/// </summary>
internal sealed record FakeMetzDeployment(string Code, string Name, string Version, string Pool, int Vlan, string? Storage, string? Size,
    IReadOnlyList<FakeMetzDeployVm> Vms) : FakeMetzEffect;

/// <summary>VM to create: VMID, name, role (app, db, web) and name of the template to clone (null: absent from the rules of ".regles").</summary>
internal sealed record FakeMetzDeployVm(int VmId, string Name, string Role, string? Template);

/// <summary>Destruction of a client: VMs of its pool stopped then deleted, then the pool.</summary>
internal sealed record FakeMetzDestruction(string Code, string Pool) : FakeMetzEffect;

/// <summary>
///     Continuation of a task: timestamped log lines (after those of the script) and outcome. Written by <see cref="FakeMetzProvisioner" />
///     through <see cref="FakeSemaphoreState.Append" />, read under the lock of the fake Semaphore.
/// </summary>
internal sealed class FakeSemaphoreRun(int taskId, FakeMetzEffect effect, DateTimeOffset startAt)
{
    public int TaskId { get; } = taskId;
    public FakeMetzEffect Effect { get; } = effect;

    /// <summary>End of the script's output (checks): the playbook then carries on on the fake Proxmox.</summary>
    public DateTimeOffset StartAt { get; } = startAt;

    public List<(DateTimeOffset At, string Text)> Lines { get; } = [];
    public bool Done { get; set; }
    public bool Fails { get; set; }
}

/// <summary>Call to the fake Proxmox refused (status and message from Proxmox) or impossible (connection).</summary>
/// <param name="message">Message as proxmoxer returns it ("500 Internal Server Error: VM 9101 is locked (backup)").</param>
/// <param name="standalone">The message is enough on its own (template not found…): no prefix from the Ansible module.</param>
internal sealed class FakePveCallException(string message, bool standalone = false) : Exception(message)
{
    public bool Standalone { get; } = standalone;
}

/// <summary>
///     What the playbooks "Déployer un client" and "Détruire un environnement" do on the fake Proxmox Metz, through its real API (HTTP client
///     <see cref="HttpClientName" />, <c>PVEAPIToken</c> token of <see cref="FakeServicesOptions.SemaphorePveTokenId" />): deployment = pool,
///     full clones of the templates (waiting for each UPID), tags <c>client;&lt;code&gt;;app|mariadb</c> and VLAN on net0, start,
///     then the client enters the live registry and its probes the fake Uptime Kuma; destruction = stop and deletion of each VM of the pool,
///     deletion of the pool, removal from the registry and of the probes. Each step writes its Ansible task in the log; a refused call writes the
///     module's "fatal" line and the PLAY RECAP, and the task ends in error (what was already created stays, as with Ansible). The fake
///     Guacamole does not change.
/// </summary>
internal sealed class FakeMetzProvisioner(
    FakeSemaphoreState semaphore,
    FakeMetzRegistry registry,
    FakeUptimeKumaState kuma,
    FakeServicesOptions options,
    IHttpClientFactory http,
    ILogger<FakeMetzProvisioner> logger) : BackgroundService
{
    /// <summary>HTTP client of the fake Semaphore to the fake Proxmox Metz (the tests plug the in-memory fake Proxmox into it).</summary>
    public const string HttpClientName = "semaphore-pve";

    private static readonly TimeSpan _TaskTimeout = TimeSpan.FromMinutes(10);

    // Re-reading the status of a Proxmox task: at the pace of the simulated tasks, between 10 and 500 ms.
    private readonly TimeSpan _Poll = TimeSpan.FromMilliseconds(Math.Clamp(options.SemaphoreStep.TotalMilliseconds / 2, 10, 500));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var running = new List<Task>();
        try
        {
            // One continuation per task run, in parallel like Semaphore tasks.
            await foreach (var run in semaphore.Runs.ReadAllAsync(stoppingToken))
            {
                running.RemoveAll(t => t.IsCompleted);
                running.Add(RunAsync(run, stoppingToken));
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stop of the fake services.
        }

        await Task.WhenAll(running);
    }

    private async Task RunAsync(FakeSemaphoreRun run, CancellationToken ct)
    {
        var playbook = new Playbook(semaphore, run);
        try
        {
            var wait = run.StartAt - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero)
                await Task.Delay(wait, ct);
            using var pve = CreateClient();
            await (run.Effect switch
            {
                FakeMetzDeployment deployment => DeployAsync(playbook, pve, deployment, ct),
                FakeMetzDestruction destruction => DestroyAsync(playbook, pve, destruction, ct),
                _ => Task.CompletedTask
            });
            semaphore.Complete(run, playbook.Failed);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Fake services stopped in the middle of a task: nothing to finish.
        }
        catch (Exception ex)
        {
            // Including the HttpClient timeout (TaskCanceledException without a requested stop): otherwise the Semaphore task would stay "in progress".
            logger.LogError(ex, "Suite de la tâche Semaphore {Task} sur le faux Proxmox en échec", run.TaskId);
            playbook.Abort(ex.Message);
            semaphore.Complete(run, fails: true);
        }
    }

    private HttpClient CreateClient()
    {
        var client = http.CreateClient(HttpClientName);
        client.BaseAddress = new Uri(options.SemaphorePveUrl!.TrimEnd('/') + "/api2/json/");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", $"PVEAPIToken={options.SemaphorePveTokenId}={options.SemaphorePveTokenSecret}");
        return client;
    }

    // ============================================================================================ Deployment

    private async Task DeployAsync(Playbook playbook, HttpClient pve, FakeMetzDeployment d, CancellationToken ct)
    {
        if (!await playbook.StepAsync($"Créer le pool {d.Pool}", "localhost", async () =>
            {
                await CallAsync(pve, HttpMethod.Post, "pools", new Dictionary<string, string> { ["poolid"] = d.Pool, ["comment"] = d.Name }, ct);
                return (true, Dict(("changed", true), ("msg", $"Pool {d.Pool} successfully created"), ("poolid", d.Pool)));
            }, message => $"Failed to create pool {d.Pool}: {message}"))
            return;

        // Full clones, spread over the online nodes (ceph-vm is shared); node of each VM kept for later.
        var nodes = new Dictionary<int, string>();
        foreach (var vm in d.Vms)
        {
            string? source = null;
            if (!await playbook.StepAsync($"Cloner {vm.Name} depuis {vm.Template ?? "template_" + vm.Role}", "localhost", async () =>
                {
                    if (vm.Template is null)
                        throw new FakePveCallException($"The task includes an option with an undefined variable. The error was: 'template_{vm.Role}' is undefined", true);
                    var resources = (await CallAsync(pve, HttpMethod.Get, "cluster/resources", null, ct) as JsonArray ?? []).OfType<JsonObject>().ToList();
                    var template = resources.FirstOrDefault(r => Number(r, "template") == 1 && Text(r, "name") == vm.Template)
                                   ?? throw new FakePveCallException($"VM with name = {vm.Template} does not exist in cluster", true);
                    var node = Text(template, "node")!;
                    source = Text(template, "vmid");
                    var online = resources.Where(r => Text(r, "type") == "node" && Text(r, "status") == "online").Select(r => Text(r, "node"))
                        .OfType<string>().Order(StringComparer.Ordinal).ToList();
                    var target = online.Count == 0 ? node : online[vm.VmId % online.Count];
                    var form = new Dictionary<string, string>
                    {
                        ["newid"] = vm.VmId.ToString(CultureInfo.InvariantCulture), ["name"] = vm.Name, ["pool"] = d.Pool, ["full"] = "1"
                    };
                    if (target != node)
                        form["target"] = target;
                    if (!string.IsNullOrWhiteSpace(d.Storage))
                        form["storage"] = d.Storage;
                    await WaitAsync(pve, node, await UpidAsync(pve, HttpMethod.Post, $"nodes/{node}/qemu/{source}/clone", form, ct), ct);
                    nodes[vm.VmId] = target;
                    return (true, Dict(("changed", true), ("msg", $"VM {vm.Name} with newid {vm.VmId} cloned from vm with vmid {source}"), ("vmid", vm.VmId)));
                }, message => $"Unable to clone vm {vm.Name} from vmid {source ?? vm.Template}={message}"))
                return;
        }

        foreach (var vm in d.Vms)
        {
            if (!await playbook.StepAsync($"Configurer {vm.Name} (tags, VLAN {d.Vlan})", "localhost", async () =>
                {
                    var path = $"nodes/{nodes[vm.VmId]}/qemu/{vm.VmId}/config";
                    var config = await CallAsync(pve, HttpMethod.Get, path, null, ct);
                    var form = new Dictionary<string, string>
                    {
                        ["tags"] = $"client;{d.Code};{FakeMetzClients.RoleTag(vm.Role)}",
                        ["net0"] = WithVlan(Text(config, "net0") ?? "virtio,bridge=vmbr0,firewall=1", d.Vlan),
                        ["description"] = $"{d.Name} — {FakeMetzClients.RoleLabel(vm.Role)}",
                        ["onboot"] = "1"
                    };
                    // The chosen size sizes the application server; the database keeps that of its template.
                    if (vm.Role == "app" && Resources(d.Size) is { } size)
                    {
                        form["cores"] = size.Cores.ToString(CultureInfo.InvariantCulture);
                        form["memory"] = size.MemoryMb.ToString(CultureInfo.InvariantCulture);
                    }

                    await CallAsync(pve, HttpMethod.Put, path, form, ct);
                    return (true, Dict(("changed", true), ("msg", $"VM {vm.Name} with vmid {vm.VmId} updated"), ("vmid", vm.VmId)));
                }, message => $"Unable to update vm {vm.Name} with vmid {vm.VmId}={message}"))
                return;
        }

        foreach (var vm in d.Vms)
        {
            if (!await playbook.StepAsync($"Démarrer {vm.Name}", "localhost", async () =>
                {
                    var node = nodes[vm.VmId];
                    await WaitAsync(pve, node, await UpidAsync(pve, HttpMethod.Post, $"nodes/{node}/qemu/{vm.VmId}/status/start", null, ct), ct);
                    return (true, Dict(("changed", true), ("msg", $"VM {vm.VmId} started"), ("vmid", vm.VmId)));
                }, message => $"starting of VM {vm.VmId} failed with exception: {message}"))
                return;
        }

        // VMs created and started: the client exists for the other templates (restarts, updates, destruction…).
        var client = registry.Add(d.Code, d.Name, d.Version, d.Vlan, [.. d.Vms.Select(v => new FakeMetzClients.Vm(v.VmId, v.Name, v.Role))]);
        var appVm = (d.Vms.FirstOrDefault(v => v.Role == "app") ?? d.Vms[0]).Name;
        var db = (d.Vms.FirstOrDefault(v => v.Role == "db") ?? d.Vms[^1]).Name;
        if (!await playbook.StepAsync($"Installer l'application {d.Version}", appVm, Done)
            || !await playbook.StepAsync($"Créer la base app_{d.Code}", db, Done)
            || !await playbook.StepAsync("Enregistrer les connexions Guacamole", "localhost", Done)
            || !await playbook.StepAsync("Ajouter les sondes Uptime Kuma", "localhost", () =>
            {
                kuma.AddClient(client);
                return Task.FromResult((true, (string?)null));
            }))
            return;
        playbook.Recap();
    }

    // ============================================================================================ Destruction

    private async Task DestroyAsync(Playbook playbook, HttpClient pve, FakeMetzDestruction d, CancellationToken ct)
    {
        List<JsonObject> members = [];
        if (!await playbook.StepAsync($"Lister les VM du pool {d.Pool}", "localhost", async () =>
            {
                var pool = await CallAsync(pve, HttpMethod.Get, $"pools/{Uri.EscapeDataString(d.Pool)}", null, ct);
                members = [.. (pool?["members"] as JsonArray ?? []).OfType<JsonObject>().Where(m => Text(m, "type") is "qemu" or "lxc").OrderBy(m => Number(m, "vmid"))];
                return (false, Dict(("changed", false), ("vms", members.Select(m => Text(m, "name")).ToArray())));
            }, message => $"Failed to read pool {d.Pool}: {message}"))
            return;

        foreach (var member in members)
        {
            var (node, type, vmid) = (Text(member, "node")!, Text(member, "type")!, Number(member, "vmid")!.Value);
            var running = Text(member, "status") != "stopped";
            if (!await playbook.StepAsync($"Arrêter {Text(member, "name")}", "localhost", async () =>
                {
                    if (!running)
                        return (false, Dict(("changed", false), ("msg", $"VM {vmid} is already stopped"), ("vmid", vmid)));
                    await WaitAsync(pve, node, await UpidAsync(pve, HttpMethod.Post, $"nodes/{node}/{type}/{vmid}/status/stop", null, ct), ct);
                    return (true, Dict(("changed", true), ("msg", $"VM {vmid} is shutting down"), ("vmid", vmid)));
                }, message => $"stopping of VM {vmid} failed with exception: {message}"))
                return;
        }

        foreach (var member in members)
        {
            var (node, type, vmid) = (Text(member, "node")!, Text(member, "type")!, Number(member, "vmid")!.Value);
            if (!await playbook.StepAsync($"Supprimer {Text(member, "name")} ({vmid})", "localhost", async () =>
                {
                    await WaitAsync(pve, node, await UpidAsync(pve, HttpMethod.Delete, $"nodes/{node}/{type}/{vmid}?purge=1&destroy-unreferenced-disks=1", null, ct), ct);
                    return (true, Dict(("changed", true), ("msg", $"VM {vmid} removed"), ("vmid", vmid)));
                }, message => $"deletion of VM {vmid} failed with exception: {message}"))
                return;
        }

        if (!await playbook.StepAsync($"Supprimer le pool {d.Pool}", "localhost", async () =>
            {
                await CallAsync(pve, HttpMethod.Delete, $"pools/{Uri.EscapeDataString(d.Pool)}", null, ct);
                return (true, Dict(("changed", true), ("msg", $"Pool {d.Pool} successfully deleted"), ("poolid", d.Pool)));
            }, message => $"Failed to delete pool {d.Pool}: {message}"))
            return;

        // No more pool nor VMs: the client no longer exists for the other templates.
        var client = registry.Remove(d.Code);
        if (!await playbook.StepAsync("Retirer les connexions Guacamole", "localhost", Done)
            || !await playbook.StepAsync("Retirer les sondes Uptime Kuma", "localhost", () =>
                Task.FromResult((kuma.RemoveClient(d.Code, client?.Name) > 0, (string?)null))))
            return;
        playbook.Recap();
    }

    // ============================================================================================ Calls to the fake Proxmox

    /// <summary>Call to the API (form like the Ansible Proxmox modules): <c>data</c> of the response, or the Proxmox refusal.</summary>
    private static async Task<JsonNode?> CallAsync(HttpClient pve, HttpMethod method, string path, IReadOnlyDictionary<string, string>? form, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        if (form is not null)
            request.Content = new FormUrlEncodedContent(form);
        HttpResponseMessage response;
        try
        {
            response = await pve.SendAsync(request, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new FakePveCallException($"{pve.BaseAddress?.Authority}: {ex.Message}");
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
                throw new FakePveCallException($"{(int)response.StatusCode} {ReasonPhrases.GetReasonPhrase((int)response.StatusCode)}: {Reason(response, body)}");
            try
            {
                return JsonNode.Parse(body)?["data"];
            }
            catch (JsonException)
            {
                throw new FakePveCallException($"{(int)response.StatusCode}: unexpected response from Proxmox");
            }
        }
    }

    // Proxmox puts its message in the HTTP reason and in "message" of the body.
    private static string Reason(HttpResponseMessage response, string body)
    {
        try
        {
            if (JsonNode.Parse(body)?["message"] is JsonValue value && value.TryGetValue<string>(out var message) && message.Trim().Length > 0)
                return message.Trim();
        }
        catch (JsonException)
        {
            // Unreadable body: the HTTP reason is enough.
        }

        return response.ReasonPhrase ?? "";
    }

    private static async Task<string> UpidAsync(HttpClient pve, HttpMethod method, string path, IReadOnlyDictionary<string, string>? form, CancellationToken ct) =>
        (await CallAsync(pve, method, path, form, ct)) is JsonValue value && value.TryGetValue<string>(out var upid)
            ? upid
            : throw new FakePveCallException($"{path}: no task id (UPID) in the response");

    /// <summary>Waits for the end of a Proxmox task (UPID); an exit status other than "OK" is a failure.</summary>
    private async Task WaitAsync(HttpClient pve, string node, string upid, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow + _TaskTimeout;
        while (true)
        {
            var status = await CallAsync(pve, HttpMethod.Get, $"nodes/{node}/tasks/{Uri.EscapeDataString(upid)}/status", null, ct);
            if (Text(status, "status") == "stopped")
            {
                var exit = Text(status, "exitstatus");
                if (exit != "OK")
                    throw new FakePveCallException($"task {upid} failed: {exit}");
                return;
            }

            if (DateTimeOffset.UtcNow > deadline)
                throw new FakePveCallException($"Reached timeout while waiting for task {upid}");
            await Task.Delay(_Poll, ct);
        }
    }

    // ============================================================================================ Outils

    private static Task<(bool Changed, string? Detail)> Done() => Task.FromResult((true, (string?)null));

    /// <summary>net0 with the client's VLAN ("tag=" replaced or added), the rest kept.</summary>
    internal static string WithVlan(string net0, int vlan)
    {
        var parts = net0.Split(',', StringSplitOptions.RemoveEmptyEntries).Where(p => !p.StartsWith("tag=", StringComparison.Ordinal)).ToList();
        parts.Add("tag=" + vlan.ToString(CultureInfo.InvariantCulture));
        return string.Join(',', parts);
    }

    /// <summary>Resources of the application server according to the questionnaire size ("Petite (4 vCPU, 8 Go)"…), null if it is unknown.</summary>
    internal static (int Cores, int MemoryMb)? Resources(string? size) => size switch
    {
        "S" => (4, 8192),
        "M" => (6, 16384),
        "L" => (8, 32768),
        _ => null
    };

    /// <summary>Result of an Ansible module, as ansible-playbook displays it ("{"changed": true, "msg": "…", "vms": ["a", "b"]}").</summary>
    private static string Dict(params (string Key, object? Value)[] pairs) =>
        "{" + string.Join(", ", pairs.Select(p => $"\"{p.Key}\": {Value(p.Value)}")) + "}";

    private static string Value(object? value) => value is IEnumerable<string?> items
        ? "[" + string.Join(", ", items.Select(i => JsonSerializer.Serialize(i, FakeJson.Options))) + "]"
        : JsonSerializer.Serialize(value, FakeJson.Options);

    private static string? Text(JsonNode? node, string name) => (node as JsonObject)?[name] switch
    {
        JsonValue value when value.TryGetValue<string>(out var text) => text,
        JsonValue value => value.ToJsonString(),
        _ => null
    };

    private static int? Number(JsonNode? node, string name) =>
        int.TryParse(Text(node, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>
    ///     ansible-playbook output being written in the task log: one task (header, then its result) at a time, PLAY RECAP
    ///     counters per host (the check played by the script counts for localhost), failure, requested stop.
    /// </summary>
    private sealed class Playbook(FakeSemaphoreState semaphore, FakeSemaphoreRun run)
    {
        private readonly List<(string Host, int Ok, int Changed, int Failed)> _Hosts = [("localhost", 1, 0, 0)];
        private bool _Stopped;

        public bool Failed { get; private set; }

        /// <summary>
        ///     One task: header, then <paramref name="action" />; "changed" (or "ok") and its result, or, if the fake Proxmox refuses, the
        ///     module's "fatal" line (<paramref name="failure" />) and the PLAY RECAP. False if the playbook stops there (failure, requested stop).
        /// </summary>
        public async Task<bool> StepAsync(string name, string host, Func<Task<(bool Changed, string? Detail)>> action, Func<string, string>? failure = null)
        {
            if (!Write("", FakeSemaphoreScripts.Stars($"TASK [{name}]")))
                return false;
            (bool Changed, string? Detail) result;
            try
            {
                result = await action();
            }
            catch (FakePveCallException ex)
            {
                Count(host, 0, 0, 1);
                Failed = true;
                var message = ex.Standalone || failure is null ? ex.Message : failure(ex.Message);
                Write($"fatal: [{host}]: FAILED! => {Dict(("changed", false), ("msg", message))}");
                Recap();
                return false;
            }

            Count(host, 1, result.Changed ? 1 : 0, 0);
            return Write($"{(result.Changed ? "changed" : "ok")}: [{host}]" + (result.Detail is null ? "" : " => " + result.Detail));
        }

        public void Recap() =>
            Write(["", FakeSemaphoreScripts.Stars("PLAY RECAP"), .. _Hosts.Select(h => FakeSemaphoreScripts.RecapLine(h.Host, h.Ok, h.Changed, h.Failed))]);

        /// <summary>Unexpected error of the fake service: the current task fails with this message.</summary>
        public void Abort(string message)
        {
            Failed = true;
            Count("localhost", 0, 0, 1);
            Write($"fatal: [localhost]: FAILED! => {Dict(("changed", false), ("msg", message))}");
            Recap();
        }

        private void Count(string host, int ok, int changed, int failed)
        {
            var index = _Hosts.FindIndex(h => h.Host == host);
            if (index < 0)
                _Hosts.Add((host, ok, changed, failed));
            else
                _Hosts[index] = (host, _Hosts[index].Ok + ok, _Hosts[index].Changed + changed, _Hosts[index].Failed + failed);
        }

        private bool Write(params IEnumerable<string> lines)
        {
            if (_Stopped)
                return false;
            if (semaphore.Append(run, lines))
                return true;
            // Stop requested in Semaphore: the playbook is interrupted, nothing more is done on the fake Proxmox.
            _Stopped = true;
            Failed = true;
            return false;
        }
    }
}
