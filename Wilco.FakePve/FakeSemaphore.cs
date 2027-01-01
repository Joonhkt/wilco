using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace Wilco.FakePve;

/// <summary>
///     State of the fake Semaphore: "Metz" and "Infrastructure" projects, templates with surveys, environments (".regles" and one per
///     client of the fake Metz cluster), simulated tasks. A task progresses over time (waiting → starting → running → success or
///     error), its log fills line by line (one line per <see cref="FakeServicesOptions.SemaphoreStep" />); a history of a few tasks per
///     client gives the demo some content. With a Proxmox target set (<see cref="FakeServicesOptions.SemaphorePveUrl" />):
///     "Deploy a client" and "Destroy an environment" play their follow-up on the fake Metz Proxmox (<see cref="FakeMetzProvisioner" />) and
///     only finish with it.
/// </summary>
public sealed class FakeSemaphoreState
{
    public const int MetzProject = 1;
    public const int InfraProject = 2;

    /// <summary>Environment of the deployment rules (default environment of the Metz project templates).</summary>
    public const int DeploymentEnvironment = 1;

    /// <summary>wilco's service account in Semaphore (the one of the API token).</summary>
    public const string ServiceUser = "wilco";

    /// <summary>
    ///     Client environments of the Metz project without a pool on the fake cluster, named differently from their code (nom, client_code,
    ///     client_name, version): the real case of the import from Semaphore. "jade.conseil" is not a valid code.
    /// </summary>
    public static IReadOnlyList<(string Name, string Code, string ClientName, string Version)> UnpooledClients { get; } =
    [
        ("Hélios Énergie", "helios", "Hélios Énergie", "1.1.4"), ("Iroise Marine - prod", "iroise", "Iroise Marine", "1.2.0"),
        ("Jade Conseil", "jade.conseil", "Jade Conseil", "1.0.7")
    ];

    private readonly Lock _Lock = new();
    private readonly TimeSpan _Step;
    private readonly List<FakeSemaphoreProject> _Projects = [];
    private readonly List<FakeSemaphoreTemplate> _Templates = [];
    private readonly List<FakeSemaphoreEnvironment> _Environments = [];
    private readonly List<FakeSemaphoreTask> _Tasks = [];
    private readonly FakeMetzRegistry _Registry;
    private readonly FakePackagesState _Packages;
    private readonly bool _Provisions;
    private readonly Channel<FakeSemaphoreRun> _Runs = Channel.CreateUnbounded<FakeSemaphoreRun>(new UnboundedChannelOptions { SingleReader = true });
    private int _NextEnvironment = 1;
    private int _NextTask = 1;
    private bool _HoldLaunchedTasks;

    /// <param name="options">Step of the simulated tasks; Proxmox target (deployment and destruction on the fake Metz Proxmox).</param>
    /// <param name="registry">Clients of the fake Metz cluster, kept up to date by deployments and destructions.</param>
    /// <param name="packages">Fake application package repository, read by "Check a package".</param>
    public FakeSemaphoreState(FakeServicesOptions options, FakeMetzRegistry registry, FakePackagesState? packages = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(registry);
        _Step = options.SemaphoreStep > TimeSpan.Zero ? options.SemaphoreStep : TimeSpan.FromMilliseconds(500);
        _Registry = registry;
        _Packages = packages ?? new FakePackagesState();
        _Provisions = options.SemaphoreProvisions;
        Seed(DateTimeOffset.UtcNow);
    }

    /// <summary>Task follow-ups to play on the fake Metz Proxmox (deployment, destruction), read by <see cref="FakeMetzProvisioner" />.</summary>
    internal ChannelReader<FakeSemaphoreRun> Runs => _Runs.Reader;

    /// <summary>
    ///     Appends lines to the log of a follow-up, one per time step after the previous one (like the script); false if the task has been
    ///     asked to stop: the playbook stops there.
    /// </summary>
    internal bool Append(FakeSemaphoreRun run, params IEnumerable<string> lines)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_Lock)
        {
            if (_Tasks.First(t => t.Id == run.TaskId).StopRequested is not null)
                return false;
            var last = run.Lines.Count == 0 ? run.StartAt - _Step : run.Lines[^1].At;
            foreach (var line in lines)
            {
                last = last + _Step > now ? last + _Step : now;
                run.Lines.Add((last, line));
            }

            return true;
        }
    }

    /// <summary>End of the follow-up: the task finishes (succeeded or failed) once its last lines are shown.</summary>
    internal void Complete(FakeSemaphoreRun run, bool fails)
    {
        lock (_Lock)
        {
            run.Fails = fails;
            run.Done = true;
        }
    }

    /// <summary>Tasks launched by the service account (not the initial history), for the tests and the demo.</summary>
    public IReadOnlyList<int> LaunchedTaskIds
    {
        get
        {
            lock (_Lock)
                return _Tasks.Where(t => t.UserName == ServiceUser && !t.Seeded).Select(t => t.Id).ToList();
        }
    }

    /// <summary>
    ///     Tests: tasks launched afterwards stay running until they are stopped, whatever the step (a tested stop no longer races the end of
    ///     the script under load).
    /// </summary>
    public bool HoldLaunchedTasks
    {
        get
        {
            lock (_Lock)
                return _HoldLaunchedTasks;
        }
        set
        {
            lock (_Lock)
                _HoldLaunchedTasks = value;
        }
    }

    /// <summary>Extra variables and secret variables of a launched task, as received (application package tests).</summary>
    public (string Variables, string? Secret)? TaskInputs(int id)
    {
        lock (_Lock)
            return _Tasks.FirstOrDefault(t => t.Id == id) is { } task ? (task.Variables, task.Secret) : null;
    }

    /// <summary>Environment variables ("env" field) of an environment: the tests check that an update keeps them.</summary>
    public string? EnvironmentVariables(int id)
    {
        lock (_Lock)
            return _Environments.FirstOrDefault(e => e.Id == id)?.Env;
    }

    internal JsonArray Projects()
    {
        lock (_Lock)
            return new JsonArray([.. _Projects.Select(ProjectJson)]);
    }

    internal JsonObject? Project(int id)
    {
        lock (_Lock)
            return _Projects.FirstOrDefault(p => p.Id == id) is { } project ? ProjectJson(project) : null;
    }

    internal JsonArray Templates(int projectId)
    {
        lock (_Lock)
            return new JsonArray([.. _Templates.Where(t => t.ProjectId == projectId).Select(TemplateJson)]);
    }

    internal JsonObject? Template(int projectId, int id)
    {
        lock (_Lock)
            return FindTemplate(projectId, id) is { } template ? TemplateJson(template) : null;
    }

    internal JsonArray Environments(int projectId)
    {
        lock (_Lock)
            return new JsonArray([.. _Environments.Where(e => e.ProjectId == projectId).Select(EnvironmentJson)]);
    }

    internal JsonObject? Environment(int projectId, int id)
    {
        lock (_Lock)
            return _Environments.FirstOrDefault(e => e.ProjectId == projectId && e.Id == id) is { } environment ? EnvironmentJson(environment) : null;
    }

    /// <summary>POST …/environment: name required, project of the body equal to that of the URL, extra variables as valid JSON.</summary>
    internal JsonObject AddEnvironment(int projectId, JsonObject body)
    {
        var (name, json, env) = EnvironmentFields(projectId, body);
        lock (_Lock)
        {
            var environment = new FakeSemaphoreEnvironment(_NextEnvironment++, projectId, name, json, env, []);
            _Environments.Add(environment);
            return EnvironmentJson(environment);
        }
    }

    /// <summary>PUT …/environment/{id}: replaces the name, the extra variables and the environment variables; secrets remain.</summary>
    internal bool UpdateEnvironment(int projectId, int id, JsonObject body)
    {
        if (Number(body, "id") != id)
            throw new FakeSemaphoreException(400, "Environment ID in body and URL must be the same");
        var (name, json, env) = EnvironmentFields(projectId, body);
        lock (_Lock)
        {
            var index = _Environments.FindIndex(e => e.ProjectId == projectId && e.Id == id);
            if (index < 0)
                return false;
            _Environments[index] = _Environments[index] with { Name = name, Json = json, Env = env };
            return true;
        }
    }

    /// <summary>
    ///     DELETE …/environment/{id}: null if the environment does not exist, false if it is the environment of a template (Semaphore then
    ///     refuses the deletion), true if it is deleted (its past tasks remain).
    /// </summary>
    internal bool? DeleteEnvironment(int projectId, int id)
    {
        lock (_Lock)
        {
            var index = _Environments.FindIndex(e => e.ProjectId == projectId && e.Id == id);
            if (index < 0)
                return null;
            if (_Templates.Any(t => t.EnvironmentId == id))
                return false;
            _Environments.RemoveAt(index);
            return true;
        }
    }

    /// <summary>Tasks of the project (or of a template), most recent first, with the template fields (tpl_alias…).</summary>
    internal JsonArray Tasks(int projectId, int? templateId, int? limit)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_Lock)
        {
            var tasks = _Tasks.Where(t => t.ProjectId == projectId && (templateId is null || t.TemplateId == templateId))
                .OrderByDescending(t => t.Created).ThenByDescending(t => t.Id);
            return new JsonArray([.. (limit is { } count ? tasks.Take(count) : tasks).Select(t => TaskJson(t, now, withTemplate: true))]);
        }
    }

    internal JsonObject? Task(int projectId, int id)
    {
        lock (_Lock)
            return FindTask(projectId, id) is { } task ? TaskJson(task, DateTimeOffset.UtcNow, withTemplate: false) : null;
    }

    internal JsonArray? Output(int projectId, int id)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_Lock)
        {
            if (FindTask(projectId, id) is not { } task)
                return null;
            return new JsonArray([.. Lines(task, now).Select(l => (JsonNode)new JsonObject { ["task_id"] = task.Id, ["time"] = Iso(l.Time), ["output"] = l.Text })]);
        }
    }

    /// <summary>
    ///     POST …/tasks: the template must belong to the project; "environment" (extra variables, a JSON as a string) is merged, as in
    ///     Semaphore, with the variables of the template's environment.
    /// </summary>
    internal JsonObject AddTask(int projectId, JsonObject body)
    {
        var templateId = Number(body, "template_id") ?? throw new FakeSemaphoreException(400, "template_id is required");
        var extra = body["environment"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        if (!string.IsNullOrWhiteSpace(extra) && !IsObject(extra))
            throw new FakeSemaphoreException(400, "environment: extra variables must be a valid JSON object");
        var now = DateTimeOffset.UtcNow;
        lock (_Lock)
        {
            var template = FindTemplate(projectId, templateId) ?? throw new FakeSemaphoreException(400, $"Template {templateId} not found in project {projectId}");
            var task = Create(template, extra, ServiceUser, now, failUpdate: false, seeded: false);
            task.Secret = body["secret"] is JsonValue secret && secret.TryGetValue<string>(out var secretText) ? secretText : null;
            return TaskJson(task, now, withTemplate: false);
        }
    }

    /// <summary>
    ///     POST …/tasks/{id}/confirm or …/reject: only an OpenTofu task waiting for its confirmation (plan done) can be decided;
    ///     confirmed, it applies the plan then succeeds; rejected, it ends "rejected". Otherwise a confirmation answers 400, and a rejection
    ///     answers done without doing anything, like Semaphore.
    /// </summary>
    internal bool Decide(int projectId, int id, bool confirm)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_Lock)
        {
            if (FindTask(projectId, id) is not { } task)
                return false;
            if (Status(task, now) != "waiting_confirmation")
                return confirm ? throw new FakeSemaphoreException(400, "Task is not waiting for confirmation") : true;
            if (confirm)
                task.ConfirmedAt = now;
            else
                task.Rejected = true;
            return true;
        }
    }

    /// <summary>POST …/tasks/{id}/stop: a finished task can no longer be stopped (400).</summary>
    internal bool Stop(int projectId, int id)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_Lock)
        {
            if (FindTask(projectId, id) is not { } task)
                return false;
            if (Finished(Status(task, now)))
                throw new FakeSemaphoreException(400, "Task is not running");
            task.StopRequested ??= now;
            return true;
        }
    }

    private FakeSemaphoreTemplate? FindTemplate(int projectId, int id) => _Templates.FirstOrDefault(t => t.ProjectId == projectId && t.Id == id);

    private FakeSemaphoreTask? FindTask(int projectId, int id) => _Tasks.FirstOrDefault(t => t.ProjectId == projectId && t.Id == id);

    private static (string Name, string Json, string Env) EnvironmentFields(int projectId, JsonObject body)
    {
        if (Number(body, "project_id") != projectId)
            throw new FakeSemaphoreException(400, "Project ID in body and URL must be the same");
        var name = Text(body, "name");
        if (string.IsNullOrWhiteSpace(name))
            throw new FakeSemaphoreException(400, "Environment name can not be empty");
        var json = Text(body, "json");
        var env = Text(body, "env");
        if ((!string.IsNullOrWhiteSpace(json) && !IsObject(json)) || (!string.IsNullOrWhiteSpace(env) && !IsObject(env)))
            throw new FakeSemaphoreException(400, "Extra variables and environment variables must be valid JSON objects");
        return (name, string.IsNullOrWhiteSpace(json) ? "{}" : json, string.IsNullOrWhiteSpace(env) ? "{}" : env);
    }

    // ------------------------------------------------------------------------------------------------ Simulated tasks

    private FakeSemaphoreTask Create(FakeSemaphoreTemplate template, string? extraVars, string user, DateTimeOffset created, bool failUpdate, bool seeded,
        FakeSemaphoreScript? seededScript = null)
    {
        var id = _NextTask++;
        // Like Semaphore: variables of the template's environment, then those of the launch (which take precedence).
        var variables = Merge(_Environments.FirstOrDefault(e => e.Id == template.EnvironmentId)?.Json, extraVars);
        // Initial history: never replayed on the fake Proxmox. Task launched with the target set: deployment and destruction act on it.
        var script = seededScript ?? FakeSemaphoreScripts.Build(template, variables, failUpdate, _Registry, _Provisions && !seeded, _Packages);
        if (_HoldLaunchedTasks && !seeded)
            script = script with { Endless = true };
        var task = new FakeSemaphoreTask(id, template.ProjectId, template.Id, created, extraVars ?? "", user, script, seeded);
        if (script.Effect is { } effect)
        {
            task.Run = new FakeSemaphoreRun(id, effect, Start(task) + script.Lines.Count * _Step);
            _Runs.Writer.TryWrite(task.Run);
        }

        _Tasks.Add(task);
        return task;
    }

    private DateTimeOffset Start(FakeSemaphoreTask task) => task.Created + 2 * _Step;

    // Follow-up on the fake Proxmox: the task runs until it is finished and its last lines are shown.
    private DateTimeOffset End(FakeSemaphoreTask task) =>
        task.StopRequested is { } stop ? stop + _Step
        : task.Script.Endless ? DateTimeOffset.MaxValue
        : task.Run is { } run ? run.Done ? (run.Lines.Count == 0 ? run.StartAt : run.Lines[^1].At + _Step) : DateTimeOffset.MaxValue
        : Start(task) + task.Script.Lines.Count * _Step;

    private string Status(FakeSemaphoreTask task, DateTimeOffset now)
    {
        if (task.StopRequested is { } stop)
            return now < stop + _Step ? "stopping" : "stopped";
        if (now < task.Created + _Step)
            return "waiting";
        if (now < Start(task))
            return "starting";
        if (task.Script.AwaitsConfirmation)
        {
            if (now < Start(task) + task.Script.Lines.Count * _Step)
                return "running";
            if (task.Rejected)
                return "rejected";
            return task.ConfirmedAt is not { } confirmed ? "waiting_confirmation" : now < confirmed + 2 * _Step ? "running" : "success";
        }

        return now < End(task) ? "running" : task.Script.Fails || task.Run?.Fails == true ? "error" : "success";
    }

    private static bool Finished(string status) => status is "success" or "error" or "stopped" or "rejected";

    /// <summary>Log visible at this moment: queuing, start, then one script line per time step.</summary>
    private IEnumerable<(DateTimeOffset Time, string Text)> Lines(FakeSemaphoreTask task, DateTimeOffset now)
    {
        var template = _Templates.First(t => t.Id == task.TemplateId);
        var visibleUntil = task.StopRequested is { } stop && stop < now ? stop : now;
        if (task.Created <= now)
            yield return (task.Created, $"Task {task.Id} added to queue");
        if (task.Created + _Step <= now)
            yield return (task.Created + _Step, $"Started: {task.Id}");
        if (task.Created + _Step <= now)
            yield return (task.Created + _Step, $"Run TaskRunner with template: {template.Name}");
        for (var i = 0; i < task.Script.Lines.Count; i++)
        {
            var at = Start(task) + i * _Step;
            if (at > visibleUntil)
                break;
            yield return (at, task.Script.Lines[i]);
        }

        // Then what the follow-up played on the fake Proxmox, line by line.
        foreach (var (at, text) in task.Run?.Lines ?? [])
        {
            if (at > visibleUntil)
                break;
            yield return (at, text);
        }

        if (task.ConfirmedAt is { } confirmed && confirmed + _Step <= now)
            yield return (confirmed + _Step, "Apply complete! Resources applied as planned.");
        if (task.StopRequested is { } stopped && stopped + _Step <= now)
            yield return (stopped + _Step, $"Task {task.Id} stopped by user");
    }

    private JsonObject TaskJson(FakeSemaphoreTask task, DateTimeOffset now, bool withTemplate)
    {
        var status = Status(task, now);
        var started = status is "waiting" or "starting" ? (DateTimeOffset?)null : Start(task);
        var json = new JsonObject
        {
            ["id"] = task.Id, ["template_id"] = task.TemplateId, ["project_id"] = task.ProjectId, ["status"] = status, ["debug"] = false,
            ["dry_run"] = false, ["diff"] = false, ["playbook"] = "", ["environment"] = task.Variables, ["limit"] = "",
            ["user_id"] = task.UserName.Length == 0 ? null : task.UserName == ServiceUser ? 2 : 1, ["created"] = Iso(task.Created), ["start"] = started is { } s ? Iso(s) : null,
            ["end"] = Finished(status) ? Iso(End(task)) : null, ["message"] = "", ["commit_hash"] = "3f9c2e1a7b", ["commit_message"] = "Rôles application et base",
            ["build_task_id"] = null, ["version"] = null, ["arguments"] = null, ["inventory_id"] = null
        };
        if (!withTemplate)
            return json;
        var template = _Templates.First(t => t.Id == task.TemplateId);
        json["tpl_playbook"] = template.Playbook;
        json["tpl_alias"] = template.Name;
        json["tpl_type"] = "";
        json["tpl_app"] = "ansible";
        json["user_name"] = task.UserName;
        json["build_task"] = null;
        return json;
    }

    // ------------------------------------------------------------------------------------------------ Contenu initial

    private void Seed(DateTimeOffset now)
    {
        _Projects.Add(new FakeSemaphoreProject(MetzProject, "Metz", now.AddYears(-2)));
        _Projects.Add(new FakeSemaphoreProject(InfraProject, "Infrastructure", now.AddYears(-2).AddDays(3)));

        var deployment = new JsonObject
        {
            ["vmid_base"] = FakeMetzClients.VmIdBase, ["vmid_step"] = FakeMetzClients.VmIdStep, ["vm_name"] = "{code}-{role}-01",
            ["roles"] = new JsonArray("app", "db"), ["pool"] = "{code}", ["vlan_base"] = FakeMetzClients.VlanBase, ["template_app"] = "tpl-win2022-app",
            ["template_db"] = "tpl-debian12-mariadb", ["storage"] = "ceph-vm", ["datacenter"] = "Metz"
        };
        _Environments.Add(new FakeSemaphoreEnvironment(_NextEnvironment++, MetzProject, ".regles", deployment.ToJsonString(FakeJson.Options), "{}",
            [new FakeSemaphoreSecret(1, "proxmox_api_token", "var")]));
        // One environment per deployed client (except the demo page to be completed), and per unfinished deployment (created before deploying).
        foreach (var client in FakeMetzClients.All.Concat(FakeMetzClients.Partial).Where(c => c.Code != FakeMetzClients.NoEnvironment))
        {
            var variables = new JsonObject
            {
                ["client_code"] = client.Code, ["client_name"] = client.Name, ["app_version"] = client.Version, ["pool"] = client.Code,
                ["vlan"] = client.Vlan,
                ["vms"] = new JsonArray([.. client.Vms.Select(v => (JsonNode)new JsonObject { ["vmid"] = v.VmId, ["name"] = v.Name, ["role"] = v.Role })])
            };
            FakeClientChecks.AddVariables(variables, client);
            _Environments.Add(new FakeSemaphoreEnvironment(_NextEnvironment++, MetzProject, client.Code, variables.ToJsonString(FakeJson.Options), "{\"TZ\":\"Europe/Paris\"}",
                [new FakeSemaphoreSecret(10 + client.Index, "mariadb_root_password", "var")]));
        }

        _Environments.Add(new FakeSemaphoreEnvironment(_NextEnvironment++, MetzProject, FakeClientChecks.ModelName,
            FakeClientChecks.ModelVariables().ToJsonString(FakeJson.Options), "{}", []));
        var proxmoxEnvironment = _NextEnvironment++;
        _Environments.Add(new FakeSemaphoreEnvironment(proxmoxEnvironment, InfraProject, "proxmox", "{\"cluster\":\"pve-metz\"}", "{}", []));

        // As in production: environments named differently from their pool (client_code and client_name in their variables),
        // whose pools are not on the fake cluster, and an invalid code (after the others: their numbers do not move).
        foreach (var (name, code, clientName, version) in UnpooledClients)
        {
            var variables = new JsonObject { ["client_code"] = code, ["client_name"] = clientName, ["app_version"] = version, ["datacenter"] = "Metz" };
            _Environments.Add(new FakeSemaphoreEnvironment(_NextEnvironment++, MetzProject, name, variables.ToJsonString(FakeJson.Options), "{\"TZ\":\"Europe/Paris\"}", []));
        }

        var id = 1;
        FakeSemaphoreTemplate Add(int project, string name, string playbook, string description, FakeSemaphoreKind kind, int environment,
            params FakeSemaphoreSurveyVar[] survey)
        {
            var template = new FakeSemaphoreTemplate(id++, project, name, playbook, description, environment, kind, survey);
            _Templates.Add(template);
            return template;
        }

        var clientCode = new FakeSemaphoreSurveyVar("client_code", "Code client", "Code du client (nom du pool Proxmox)", "", true);
        var deploy = Add(MetzProject, "Déployer un client", "deploy-client.yml", "Crée le pool, les VM de l'application et MariaDB, la base, Guacamole et la supervision.",
            FakeSemaphoreKind.Deploy, DeploymentEnvironment, clientCode,
            new FakeSemaphoreSurveyVar("client_name", "Raison sociale", null, "", true),
            new FakeSemaphoreSurveyVar("app_version", "Version de l'application", null, "", true, "1.2.0"),
            new FakeSemaphoreSurveyVar("taille", "Taille", "Ressources des VM", "enum", true, "M",
                [new FakeSemaphoreChoice("Petite (4 vCPU, 8 Go)", "S"), new FakeSemaphoreChoice("Moyenne (6 vCPU, 16 Go)", "M"),
                    new FakeSemaphoreChoice("Grande (8 vCPU, 32 Go)", "L")]));
        Add(MetzProject, "Détruire un environnement", "destroy-env.yml", "Arrête et supprime les VM et le pool d'un client. Irréversible.", FakeSemaphoreKind.Destroy,
            DeploymentEnvironment, clientCode, new FakeSemaphoreSurveyVar("confirmation", "Confirmation", "Ressaisir le code du client", "", true));
        var update = Add(MetzProject, "Mettre à jour l'application", "update-app.yml", "Met à jour l'application sur le serveur du client.", FakeSemaphoreKind.Update,
            DeploymentEnvironment, new FakeSemaphoreSurveyVar("version_cible", "Version cible", "Version de l'application à installer", "", true),
            new FakeSemaphoreSurveyVar("redemarrer", "Redémarrer le serveur", null, "enum", false, "non",
                [new FakeSemaphoreChoice("Oui", "oui"), new FakeSemaphoreChoice("Non", "non")]));
        var restart = Add(MetzProject, "Redémarrer le service de l'application", "restart-app.yml", "Arrête puis relance le service de l'application.",
            FakeSemaphoreKind.RestartApp, DeploymentEnvironment);
        // Client management: checks on the clients' firewall (launched from a client's page, or by a schedule).
        var vpn = Add(MetzProject, "Contrôler le tunnel VPN", "check-vpn.yml", "État du tunnel IPsec du client (swanctl --list-sas) et ping de l'IP distante.",
            FakeSemaphoreKind.VpnCheck, DeploymentEnvironment);
        var firewall = Add(MetzProject, "Lire les règles du pare-feu", "read-firewall-rules.yml",
            "Affiche le modèle des règles du pare-feu et les règles du client, pour comparaison.", FakeSemaphoreKind.FirewallRead, DeploymentEnvironment);
        // "Operator view" client page: big "Restart the services" and "Restart the VPN" buttons.
        Add(MetzProject, "Relancer les services", "relaunch-app.yml", "Relance les services de l'application du client (web, API, planificateur) sans redémarrer ses VM.",
            FakeSemaphoreKind.RelaunchApp, DeploymentEnvironment);
        Add(MetzProject, "Relancer le tunnel VPN", "relaunch-vpn.yml", "Relance le tunnel IPsec du client sur le pare-feu (swanctl --terminate puis --initiate).",
            FakeSemaphoreKind.RelaunchVpn, DeploymentEnvironment);
        // Restore test (scheduled in Semaphore, never launched by the application: only its last success is read), last.
        var restore = Add(MetzProject, "Essai de restauration", "test-restore.yml",
            "Restaure la dernière sauvegarde de la base du client dans une VM temporaire, vérifie la base, puis supprime la VM.", FakeSemaphoreKind.RestoreTest,
            DeploymentEnvironment);
        // Infrastructure project last: the templates of the clients' project are numbered in sequence (1, 2, 3…).
        var node = Add(InfraProject, "Mise à jour d'un nœud Proxmox", "pve-node-upgrade.yml", "apt full-upgrade d'un nœud, puis redémarrage si nécessaire.",
            FakeSemaphoreKind.NodeUpdate, proxmoxEnvironment, new FakeSemaphoreSurveyVar("node", "Nœud", "Nom du nœud Proxmox", "", true),
            new FakeSemaphoreSurveyVar("reboot", "Redémarrer", null, "enum", false, "oui", [new FakeSemaphoreChoice("Oui", "oui"), new FakeSemaphoreChoice("Non", "non")]));
        // A client's network by OpenTofu: plan, then wait for confirmation before applying.
        Add(InfraProject, "Réseau d'un environnement", "reseau-environnement", "Crée les VLAN des zones, leurs plages et le pool d'un client (module OpenTofu).", FakeSemaphoreKind.Tofu,
            proxmoxEnvironment);
        Add(InfraProject, "Installer un paquet", "install-package.yml", "Télécharge un paquet, vérifie sa somme SHA-256 et lance la commande de sa fiche.",
            FakeSemaphoreKind.Package, proxmoxEnvironment);
        Add(InfraProject, "Contrôler un paquet", "check-package.yml", "Télécharge un paquet sans l'installer et rend sa somme SHA-256 et sa fiche.",
            FakeSemaphoreKind.PackageCheck, proxmoxEnvironment);

        // One month of history, per client: in Semaphore, an older failed update and a service restart (client operator), the scheduled
        // checks (nobody); from the application (service account: the demo puts the person there), the recent update, an application
        // restart. Clients not yet in the register, just imported, disabled or without an environment have had nothing launched from the
        // application.
        var relaunch = _Templates.First(t => t.Kind == FakeSemaphoreKind.RelaunchApp);
        var history = new List<(DateTimeOffset At, FakeSemaphoreTemplate Template, string Vars, string User, bool Fail)>();
        foreach (var client in FakeMetzClients.All)
        {
            var c = client.Index;
            var k = c % 6;
            var vars = ClientVars(client);
            var fromApp = client.Code is not (FakeMetzClients.NoEnvironment or FakeMetzClients.Disabled or "opale" or "pleiade") && !FakeClientChecks.NeverChecked(client);
            history.Add((now.AddDays(-(12 + 2 * k)).AddHours(-5), update, With(vars, "version_cible", client.Version), Operator, true));
            history.Add((now.AddDays(-(4 + k)).AddHours(-7), restart, vars, Operator, false));
            if (fromApp)
            {
                var code = new JsonObject { ["client_code"] = client.Code };
                history.Add((now.AddDays(-(1 + k)).AddHours(-3), update, With(code.ToJsonString(FakeJson.Options), "version_cible", client.Version), ServiceUser, false));
                history.Add((now.AddDays(-(6 + k)).AddHours(-2), relaunch, code.ToJsonString(FakeJson.Options), ServiceUser, false));
            }
            else
                history.Add((now.AddDays(-(1 + k)).AddHours(-3), update, With(vars, "version_cible", client.Version), Operator, false));

            if (!FakeClientChecks.NeverChecked(client) && client.Code != FakeMetzClients.NoEnvironment)
            {
                history.Add((now.AddMinutes(-(15 + 4 * k)), vpn, vars, Scheduled, false));
                history.Add((now.AddHours(-(3 + k)), firewall, vars, Scheduled, false));
            }
        }

        var fjord = FakeMetzClients.Find("fjord")!;
        history.Add((now.AddDays(-120), deploy, new JsonObject
        {
            ["client_code"] = fjord.Code, ["client_name"] = fjord.Name, ["app_version"] = "1.0.0", ["taille"] = "M"
        }.ToJsonString(FakeJson.Options), Operator, false));
        history.Add((now.AddDays(-30), node, "{\"node\":\"metz-pve-01\",\"reboot\":\"oui\"}", Operator, false));
        foreach (var (at, template, vars, user, fail) in history.OrderBy(h => h.At))
            Create(template, vars, user, at, fail, seeded: true);

        // Restore tests, created after the history (the numbers of the initial tasks do not move): recent for most clients, too old for
        // Boréal, succeeded long ago then failed for Delta, never launched for Iris or Horizon.
        var restores = new List<(DateTimeOffset At, string Vars, bool Fail)>();
        foreach (var client in FakeMetzClients.All.Where(c => !FakeClientChecks.NeverChecked(c) && c.Code != FakeMetzClients.NoEnvironment))
        {
            var vars = ClientVars(client);
            switch (client.Code)
            {
                case "boreal":
                    restores.Add((now.AddDays(-124).AddHours(-2), vars, false));
                    break;
                case "delta":
                    restores.Add((now.AddDays(-97).AddHours(-4), vars, false));
                    restores.Add((now.AddDays(-6).AddHours(-1), vars, true));
                    break;
                default:
                    restores.Add((now.AddDays(-(9 + 7 * (client.Index % 6))).AddHours(-3), vars, false));
                    break;
            }
        }

        foreach (var (at, vars, fail) in restores.OrderBy(r => r.At))
            Create(restore, vars, Scheduled, at, fail, seeded: true);

        // Register demo, after the rest (the numbers of the initial tasks do not move): a deployment failed while cloning the database,
        // a deployment in progress (cloning the application server), the destruction of a former client; launched from the application.
        var destroy = _Templates.First(t => t.Kind == FakeSemaphoreKind.Destroy);
        foreach (var client in FakeMetzClients.Partial)
        {
            var failed = client.Code == FakeMetzClients.DeployFailed;
            var vars = new JsonObject
            {
                ["client_code"] = client.Code, ["client_name"] = client.Name, ["app_version"] = client.Version, ["taille"] = "M"
            }.ToJsonString(FakeJson.Options);
            var at = failed ? now.AddDays(-2).AddHours(-4) : now.AddMinutes(-25);
            Create(deploy, vars, ServiceUser, at, false, seeded: true, FakeSemaphoreScripts.UnfinishedDeploy(deploy, client, failed));
        }

        var gone = FakeMetzClients.Destroyed;
        Create(destroy, new JsonObject { ["client_code"] = gone.Code, ["confirmation"] = gone.Code }.ToJsonString(FakeJson.Options), ServiceUser,
            now.AddDays(-27).AddHours(-2), false, seeded: true, FakeSemaphoreScripts.PastDestruction(destroy, gone));
    }

    /// <summary>Client operator of the demo (fictional person): their tasks launched directly in Semaphore.</summary>
    private const string Operator = "marc.dupuis";

    /// <summary>Task scheduled in Semaphore: nobody (empty user_name, null user_id).</summary>
    private const string Scheduled = "";

    // Variables of the client's environment; client without an environment: its code, company name and version only.
    private string ClientVars(FakeMetzClients.Client client) =>
        _Environments.FirstOrDefault(e => e.ProjectId == MetzProject && e.Name == client.Code)?.Json
        ?? new JsonObject { ["client_code"] = client.Code, ["client_name"] = client.Name, ["app_version"] = client.Version }.ToJsonString(FakeJson.Options);

    private static string With(string json, string key, string value)
    {
        var node = JsonNode.Parse(json)!.AsObject();
        node[key] = value;
        return node.ToJsonString(FakeJson.Options);
    }

    // ------------------------------------------------------------------------------------------------ JSON in Semaphore's format

    private static JsonObject ProjectJson(FakeSemaphoreProject p) => new()
    {
        ["id"] = p.Id, ["name"] = p.Name, ["created"] = Iso(p.Created), ["alert"] = false, ["alert_chat"] = null, ["max_parallel_tasks"] = 0,
        ["type"] = "", ["default_secret_storage_id"] = null
    };

    private JsonObject TemplateJson(FakeSemaphoreTemplate t) => new()
    {
        ["id"] = t.Id, ["project_id"] = t.ProjectId, ["inventory_id"] = t.ProjectId, ["repository_id"] = t.ProjectId, ["environment_id"] = t.EnvironmentId,
        ["view_id"] = null, ["name"] = t.Name, ["playbook"] = t.Playbook, ["arguments"] = null, ["allow_override_args_in_task"] = false,
        ["description"] = t.Description, ["vault_key_id"] = null, ["type"] = "", ["start_version"] = null, ["build_template_id"] = null, ["autorun"] = false,
        ["survey_vars"] = new JsonArray([.. t.Survey.Select(v => (JsonNode)new JsonObject
        {
            ["name"] = v.Name, ["title"] = v.Title, ["description"] = v.Description ?? "", ["type"] = v.Type, ["required"] = v.Required,
            ["values"] = new JsonArray([.. (v.Values ?? []).Select(c => (JsonNode)new JsonObject { ["name"] = c.Name, ["value"] = c.Value })]),
            ["default_value"] = v.Default ?? ""
        })]),
        ["suppress_success_alerts"] = false, ["app"] = t.Kind == FakeSemaphoreKind.Tofu ? "tofu" : "ansible", ["git_branch"] = null, ["task_params"] = new JsonObject(),
        ["tasks"] = _Tasks.Count(task => task.TemplateId == t.Id)
    };

    // Like Semaphore: secrets are only described by their name and type, never their value; "password" is empty.
    private static JsonObject EnvironmentJson(FakeSemaphoreEnvironment e) => new()
    {
        ["id"] = e.Id, ["name"] = e.Name, ["project_id"] = e.ProjectId, ["password"] = null, ["json"] = e.Json, ["env"] = e.Env,
        ["secrets"] = new JsonArray([.. e.Secrets.Select(s => (JsonNode)new JsonObject { ["id"] = s.Id, ["name"] = s.Name, ["type"] = s.Type })])
    };

    // Horodatage de Go (RFC 3339, UTC).
    internal static string Iso(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);

    private static string Merge(string? environment, string? extra)
    {
        var merged = string.IsNullOrWhiteSpace(environment) ? new JsonObject() : JsonNode.Parse(environment) as JsonObject ?? [];
        if (!string.IsNullOrWhiteSpace(extra) && JsonNode.Parse(extra) is JsonObject values)
            foreach (var (key, value) in values.ToList())
                merged[key] = value?.DeepClone();
        return merged.ToJsonString(FakeJson.Options);
    }

    private static bool IsObject(string json)
    {
        try
        {
            return JsonNode.Parse(json) is JsonObject;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static int? Number(JsonObject body, string name) =>
        body[name] is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;

    private static string? Text(JsonObject body, string name) =>
        body[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}

/// <summary>Refusal of the fake Semaphore: HTTP status and message (body <c>{"error": …}</c>).</summary>
internal sealed class FakeSemaphoreException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

internal enum FakeSemaphoreKind
{
    Deploy,
    Destroy,
    Update,
    RestartApp,
    NodeUpdate,
    VpnCheck,
    FirewallRead,
    RelaunchApp,
    RelaunchVpn,
    RestoreTest,
    Tofu,

    /// <summary>Generic playbook of application packages: downloads, checks the checksum, runs the command from the manifest.</summary>
    Package,

    /// <summary>Package check: downloads the archive from the fake repository, returns its checksum and manifest, without installing anything.</summary>
    PackageCheck
}

internal sealed record FakeSemaphoreProject(int Id, string Name, DateTimeOffset Created);

internal sealed record FakeSemaphoreChoice(string Name, string Value);

internal sealed record FakeSemaphoreSurveyVar(
    string Name,
    string Title,
    string? Description,
    string Type,
    bool Required,
    string? Default = null,
    IReadOnlyList<FakeSemaphoreChoice>? Values = null);

internal sealed record FakeSemaphoreTemplate(
    int Id,
    int ProjectId,
    string Name,
    string Playbook,
    string Description,
    int EnvironmentId,
    FakeSemaphoreKind Kind,
    IReadOnlyList<FakeSemaphoreSurveyVar> Survey);

internal sealed record FakeSemaphoreSecret(int Id, string Name, string Type);

internal sealed record FakeSemaphoreEnvironment(int Id, int ProjectId, string Name, string Json, string Env, IReadOnlyList<FakeSemaphoreSecret> Secrets);

/// <summary>A task: its launch variables, its script (log lines, failure or not) and a possible stop.</summary>
internal sealed class FakeSemaphoreTask(int id, int projectId, int templateId, DateTimeOffset created, string variables, string userName,
    FakeSemaphoreScript script, bool seeded)
{
    public int Id { get; } = id;
    public int ProjectId { get; } = projectId;
    public int TemplateId { get; } = templateId;
    public DateTimeOffset Created { get; } = created;

    /// <summary>Extra variables passed at launch ("environment" field of the task), as received.</summary>
    public string Variables { get; } = variables;

    public string UserName { get; } = userName;
    public FakeSemaphoreScript Script { get; } = script;
    public bool Seeded { get; } = seeded;
    public DateTimeOffset? StopRequested { get; set; }

    /// <summary>OpenTofu plan confirmed (apply launched), or rejected.</summary>
    public DateTimeOffset? ConfirmedAt { get; set; }

    public bool Rejected { get; set; }

    /// <summary>Secret variables received at launch ("secret" field), never returned by the API.</summary>
    public string? Secret { get; set; }

    /// <summary>Follow-up played on the fake Metz Proxmox after the script (deployment, destruction), null otherwise.</summary>
    public FakeSemaphoreRun? Run { get; set; }
}

/// <summary>
///     /semaphore/api routes of the fake Semaphore, in the real format: "Authorization: Bearer" token required (401 without a body
///     otherwise), objects in snake_case, RFC 3339 timestamps, 404 and 400 with <c>{"error": …}</c>, 201 on creation, 204 on update,
///     deletion and stop.
/// </summary>
internal static class FakeSemaphoreApi
{
    public static void Map(RouteGroupBuilder semaphore, FakeSemaphoreState state, FakeServicesOptions options)
    {
        semaphore.MapGet("/api/ping", () => Results.Text("pong", "text/plain"));
        // Web interface ("Semaphore" link of the client page, opened by the browser): the list of the project's environments.
        semaphore.MapGet("/project/{projectId:int}/environment", (int projectId) => Results.Content(FakeWebPage.List("Semaphore",
            $"Environnements du projet {projectId}", state.Environments(projectId).Select(e => e?["name"]?.GetValue<string>() ?? "?")), "text/html; charset=utf-8"));
        var api = semaphore.MapGroup("/api");
        api.AddEndpointFilter(async (context, next) =>
        {
            var header = context.HttpContext.Request.Headers.Authorization.ToString();
            return header == $"Bearer {options.SemaphoreToken}" ? await next(context) : Results.StatusCode(StatusCodes.Status401Unauthorized);
        });

        api.MapGet("/info", () => Json(new JsonObject
        {
            ["version"] = "v2.10.43", ["ansible"] = "ansible [core 2.16.3]", ["web_host"] = "", ["use_remote_runner"] = false
        }));
        api.MapGet("/projects", () => Json(state.Projects()));
        api.MapGet("/project/{projectId:int}", (int projectId) => Found(state.Project(projectId), "Project"));
        api.MapGet("/project/{projectId:int}/templates", (int projectId) => WithProject(state, projectId, () => Json(state.Templates(projectId))));
        api.MapGet("/project/{projectId:int}/templates/{templateId:int}",
            (int projectId, int templateId) => WithProject(state, projectId, () => Found(state.Template(projectId, templateId), "Template")));
        api.MapGet("/project/{projectId:int}/templates/{templateId:int}/tasks",
            (int projectId, int templateId) => WithProject(state, projectId, () => Json(state.Tasks(projectId, templateId, null))));
        api.MapGet("/project/{projectId:int}/templates/{templateId:int}/tasks/last",
            (int projectId, int templateId) => WithProject(state, projectId, () => Json(state.Tasks(projectId, templateId, 200))));

        api.MapGet("/project/{projectId:int}/environment", (int projectId) => WithProject(state, projectId, () => Json(state.Environments(projectId))));
        api.MapGet("/project/{projectId:int}/environment/{environmentId:int}",
            (int projectId, int environmentId) => WithProject(state, projectId, () => Found(state.Environment(projectId, environmentId), "Environment")));
        api.MapPost("/project/{projectId:int}/environment", async (int projectId, HttpRequest request) =>
            await WithBodyAsync(state, projectId, request, body => Json(state.AddEnvironment(projectId, body), StatusCodes.Status201Created)));
        api.MapPut("/project/{projectId:int}/environment/{environmentId:int}", async (int projectId, int environmentId, HttpRequest request) =>
            await WithBodyAsync(state, projectId, request, body => state.UpdateEnvironment(projectId, environmentId, body)
                ? Results.NoContent()
                : NotFound("Environment")));
        // Like Semaphore: 204, or 400 with "inUse" when a template uses the environment.
        api.MapDelete("/project/{projectId:int}/environment/{environmentId:int}", (int projectId, int environmentId) =>
            WithProject(state, projectId, () => state.DeleteEnvironment(projectId, environmentId) switch
            {
                true => Results.NoContent(),
                false => Json(new JsonObject { ["error"] = "Environment is in use by one or more templates", ["inUse"] = true },
                    StatusCodes.Status400BadRequest),
                null => NotFound("Environment")
            }));

        api.MapGet("/project/{projectId:int}/tasks", (int projectId) => WithProject(state, projectId, () => Json(state.Tasks(projectId, null, null))));
        api.MapGet("/project/{projectId:int}/tasks/last", (int projectId) => WithProject(state, projectId, () => Json(state.Tasks(projectId, null, 200))));
        api.MapGet("/project/{projectId:int}/tasks/{taskId:int}",
            (int projectId, int taskId) => WithProject(state, projectId, () => Found(state.Task(projectId, taskId), "Task")));
        api.MapGet("/project/{projectId:int}/tasks/{taskId:int}/output",
            (int projectId, int taskId) => WithProject(state, projectId, () => state.Output(projectId, taskId) is { } output ? Json(output) : NotFound("Task")));
        api.MapPost("/project/{projectId:int}/tasks", async (int projectId, HttpRequest request) =>
            await WithBodyAsync(state, projectId, request, body => Json(state.AddTask(projectId, body), StatusCodes.Status201Created)));
        api.MapPost("/project/{projectId:int}/tasks/{taskId:int}/stop", (int projectId, int taskId) =>
            WithProject(state, projectId, () => state.Stop(projectId, taskId) ? Results.NoContent() : NotFound("Task")));
        api.MapPost("/project/{projectId:int}/tasks/{taskId:int}/confirm", (int projectId, int taskId) =>
            WithProject(state, projectId, () => state.Decide(projectId, taskId, confirm: true) ? Results.NoContent() : NotFound("Task")));
        api.MapPost("/project/{projectId:int}/tasks/{taskId:int}/reject", (int projectId, int taskId) =>
            WithProject(state, projectId, () => state.Decide(projectId, taskId, confirm: false) ? Results.NoContent() : NotFound("Task")));
    }

    private static IResult WithProject(FakeSemaphoreState state, int projectId, Func<IResult> action)
    {
        if (state.Project(projectId) is null)
            return NotFound("Project");
        try
        {
            return action();
        }
        catch (FakeSemaphoreException ex)
        {
            return Error(ex.Status, ex.Message);
        }
    }

    private static async Task<IResult> WithBodyAsync(FakeSemaphoreState state, int projectId, HttpRequest request, Func<JsonObject, IResult> action)
    {
        JsonObject? body;
        try
        {
            body = await JsonNode.ParseAsync(request.Body) as JsonObject;
        }
        catch (JsonException)
        {
            body = null;
        }

        return body is null ? Error(StatusCodes.Status400BadRequest, "Invalid JSON body") : WithProject(state, projectId, () => action(body));
    }

    private static IResult Found(JsonObject? json, string what) => json is null ? NotFound(what) : Json(json);

    private static IResult NotFound(string what) => Error(StatusCodes.Status404NotFound, $"{what} not found");

    private static IResult Error(int status, string message) =>
        Results.Text(new JsonObject { ["error"] = message }.ToJsonString(FakeJson.Options), "application/json", statusCode: status);

    private static IResult Json(JsonNode json, int status = StatusCodes.Status200OK) => Results.Text(json.ToJsonString(FakeJson.Options), "application/json", statusCode: status);
}
