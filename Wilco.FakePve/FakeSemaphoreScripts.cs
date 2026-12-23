using System.Globalization;
using System.Text.Json.Nodes;

namespace Wilco.FakePve;

/// <summary>
///     Log of a simulated task: lines in order, outcome, and the follow-up played on the fake Metz Proxmox (deployment or destruction of
///     a client, fake Semaphore target set): the task only finishes with it. Demo (<c>Endless</c>): the task stays running unless a stop
///     is requested (deployment whose cloning never ends).
/// </summary>
internal sealed record FakeSemaphoreScript(IReadOnlyList<string> Lines, bool Fails, FakeMetzEffect? Effect = null, bool Endless = false,
    bool AwaitsConfirmation = false);

/// <summary>
///     Realistic outputs of the fake Semaphore templates: Semaphore preparation (repository, inventory), then the ansible-playbook output
///     (PLAY, TASK, ok / changed / fatal, PLAY RECAP) on the VMs of the client designated by <c>client_code</c>.
/// </summary>
internal static class FakeSemaphoreScripts
{
    /// <param name="template">Launched template.</param>
    /// <param name="variablesJson">Effective variables (template environment, then launch variables).</param>
    /// <param name="failUpdate">History: the update fails at the service restart, the restore test at the database check.</param>
    /// <param name="registry">Clients of the fake Metz cluster at this moment (deployed included, destroyed excluded).</param>
    /// <param name="provisions">Deployment and destruction act on the fake Metz Proxmox (target set, task launched through the API).</param>
    /// <param name="packages">Fake application package repository (package check).</param>
    public static FakeSemaphoreScript Build(FakeSemaphoreTemplate template, string variablesJson, bool failUpdate,
        FakeMetzRegistry registry, bool provisions, FakePackagesState? packages = null)
    {
        var vars = JsonNode.Parse(variablesJson) as JsonObject ?? [];
        var output = new Output(template);
        return template.Kind switch
        {
            FakeSemaphoreKind.NodeUpdate => NodeUpdate(output, vars),
            // OpenTofu: the plan (nothing existing for the fake), then the task waits for its confirmation.
            FakeSemaphoreKind.Tofu => new FakeSemaphoreScript(FakeOpenTofu.Plan(vars, []), false, AwaitsConfirmation: true),
            FakeSemaphoreKind.Deploy => Deploy(output, vars, registry, provisions),
            FakeSemaphoreKind.Package => Package(output, vars),
            FakeSemaphoreKind.PackageCheck => PackageCheck(output, vars, packages ?? new FakePackagesState()),
            _ => ForClient(output, template.Kind, vars, failUpdate, registry, provisions)
        };
    }

    private static FakeSemaphoreScript ForClient(Output output, FakeSemaphoreKind kind, JsonObject vars, bool failUpdate,
        FakeMetzRegistry registry, bool provisions)
    {
        var code = Text(vars, "client_code");
        if (string.IsNullOrWhiteSpace(code))
            return output.Undefined("client_code");
        if (registry.Find(code) is not { } client)
            return output.Fatal("Vérifier le client", "localhost", $"Client inconnu de l'inventaire : {code} (aucun pool ni VM à ce nom)");

        // A deployed client has the roles of the deployment rules: application server and database, at least one VM.
        var appVm = (client.Of("app") ?? client.Vms[0]).Name;
        var db = (client.Of("db") ?? client.Vms[^1]).Name;
        switch (kind)
        {
            case FakeSemaphoreKind.RestartApp:
                output.Play("Redémarrer le service de l'application");
                output.Task("Gathering Facts", $"ok: [{appVm}]");
                output.Task("Arrêter le service de l'application", $"changed: [{appVm}]");
                output.Task("Démarrer le service de l'application", $"changed: [{appVm}]");
                output.Task("Attendre la page d'accueil de l'application", $"ok: [{appVm}]");
                return output.Recap((appVm, 4, 2, 0));

            case FakeSemaphoreKind.Update:
            {
                var version = Text(vars, "version_cible");
                if (string.IsNullOrWhiteSpace(version))
                    return output.Undefined("version_cible", appVm);
                output.Play($"Mise à jour de l'application {version}");
                output.Task("Gathering Facts", $"ok: [{appVm}]");
                output.Task($"Télécharger l'application {version}", $"changed: [{appVm}]");
                output.Task("Arrêter le service de l'application", $"changed: [{appVm}]");
                output.Task($"Installer l'application {version}", $"changed: [{appVm}]");
                if (failUpdate)
                {
                    output.Task("Démarrer le service de l'application",
                        $"fatal: [{appVm}]: FAILED! => {{\"changed\": false, \"msg\": \"Le service de l'application n'a pas démarré dans le délai imparti (300 s)\"}}");
                    return output.Recap((appVm, 4, 3, 1)) with { Fails = true };
                }

                output.Task("Démarrer le service de l'application", $"changed: [{appVm}]");
                output.Task("Vérifier la version installée", $"ok: [{appVm}] => {{\"msg\": \"application {version}\"}}");
                if (Text(vars, "redemarrer") == "oui")
                    output.Task("Redémarrer le serveur", $"changed: [{appVm}]");
                return output.Recap((appVm, Text(vars, "redemarrer") == "oui" ? 7 : 6, Text(vars, "redemarrer") == "oui" ? 5 : 4, 0));
            }

            case FakeSemaphoreKind.Destroy:
            {
                if (Text(vars, "confirmation") != client.Code)
                    return output.Fatal("Vérifier la confirmation", "localhost", "La confirmation ne correspond pas au code client : rien n'a été supprimé");
                if (provisions)
                {
                    // The follow-up (stop and removal of the pool's VMs, of the pool, of the probes) is played on the fake Proxmox by FakeMetzProvisioner.
                    output.Play($"Destruction de l'environnement {client.Code}");
                    output.Task("Vérifier la confirmation", "ok: [localhost]");
                    var pool = Text(vars, "pool") is { Length: > 0 } text ? text.Replace("{code}", client.Code, StringComparison.Ordinal) : client.Code;
                    return output.Partial(new FakeMetzDestruction(client.Code, pool));
                }

                output.Play($"Destruction de l'environnement {client.Code}");
                output.Task($"Arrêter les VM du pool {client.Code}", [.. client.Vms.Select(v => $"changed: [localhost] => (item={v.Name})")]);
                output.Task("Supprimer les VM", [.. client.Vms.Select(v => $"changed: [localhost] => (item={v.VmId})")]);
                output.Task($"Supprimer le pool {client.Code}", "changed: [localhost]");
                output.Task("Retirer les connexions Guacamole", "changed: [localhost]");
                output.Task("Retirer les sondes Uptime Kuma", "changed: [localhost]");
                return output.Recap(("localhost", 5, 5, 0));
            }

            case FakeSemaphoreKind.VpnCheck:
                output.Play($"Vérifier le VPN de {client.Code}");
                output.Raw(FakeClientChecks.VpnLines(client));
                return output.Recap((FakeClientChecks.Firewall, 4, 2, 0));

            case FakeSemaphoreKind.RelaunchApp:
                output.Play($"Relancer les services chez {client.Code}");
                output.Task("Gathering Facts", $"ok: [{appVm}]");
                output.Task("Relancer le service web", $"changed: [{appVm}]");
                output.Task("Relancer l'API", $"changed: [{appVm}]");
                output.Task("Relancer le planificateur", $"changed: [{appVm}]");
                output.Task("Attendre la page d'accueil de l'application", $"ok: [{appVm}]");
                return output.Recap((appVm, 5, 3, 0));

            case FakeSemaphoreKind.RelaunchVpn:
                output.Play($"Relancer le VPN de {client.Code}");
                output.Task("Gathering Facts", $"ok: [{FakeClientChecks.Firewall}]");
                output.Task($"Couper le tunnel {client.Code}-ipsec", $"changed: [{FakeClientChecks.Firewall}]");
                output.Task($"Relancer le tunnel {client.Code}-ipsec", $"changed: [{FakeClientChecks.Firewall}]");
                return output.Recap((FakeClientChecks.Firewall, 3, 2, 0));

            case FakeSemaphoreKind.RestoreTest:
            {
                // Restore of the last database backup into a temporary VM, database check, then cleanup.
                var temporary = $"{client.Code}-restore-test";
                output.Play($"Tester la restauration de {client.Code}");
                output.Task("Gathering Facts", "ok: [localhost]");
                output.Task($"Choisir la dernière sauvegarde de {db}", $"ok: [localhost] => {{\"msg\": \"vzdump-qemu-{db}\"}}");
                output.Task($"Restaurer dans la VM temporaire {temporary}", "changed: [localhost]");
                if (failUpdate)
                {
                    output.Task("Vérifier la base restaurée",
                        $"fatal: [{temporary}]: FAILED! => {{\"changed\": false, \"msg\": \"La base restaurée ne répond pas (mysqladmin ping)\"}}");
                    return output.Recap(("localhost", 3, 1, 0), (temporary, 0, 0, 1)) with { Fails = true };
                }

                output.Task("Vérifier la base restaurée", $"ok: [{temporary}] => {{\"msg\": \"Base restaurée lisible\"}}");
                output.Task($"Supprimer la VM temporaire {temporary}", "changed: [localhost]");
                return output.Recap(("localhost", 4, 2, 0), (temporary, 1, 0, 0));
            }

            case FakeSemaphoreKind.FirewallRead:
                output.Play($"Lire les règles du pare-feu de {client.Code}");
                output.Raw(FakeClientChecks.FirewallLines(client));
                return output.Recap((FakeClientChecks.Firewall, 3, 0, 0));

            default:
                return output.Fatal("Lancer le playbook", "localhost", "Template non simulé");
        }
    }

    /// <summary>
    ///     Register demo: half-done deployment, launched from the application. Failed: the database cloning failed after that of the
    ///     application server; in progress: the application server cloning never ends (the task stays running).
    /// </summary>
    internal static FakeSemaphoreScript UnfinishedDeploy(FakeSemaphoreTemplate template, FakeMetzClients.Client client, bool failed)
    {
        var output = new Output(template);
        var appVm = client.Of("app") ?? client.Vms[0];
        var db = client.Of("db") ?? client.Vms[^1];
        output.Play($"Déploiement du client {client.Code}");
        output.Task("Vérifier que le client n'existe pas", "ok: [localhost]");
        output.Task($"Créer le pool {client.Code}", "changed: [localhost]");
        if (!failed)
        {
            output.Task($"Cloner le template tpl-win2022-app ({FakeMetzClients.RoleLabel("app")})");
            return new FakeSemaphoreScript(output.Lines, false, Endless: true);
        }

        output.Task($"Cloner le template tpl-win2022-app ({FakeMetzClients.RoleLabel("app")})",
            $"changed: [localhost] => {{\"vmid\": {appVm.VmId}, \"name\": \"{appVm.Name}\"}}");
        output.Task($"Cloner le template tpl-debian12-mariadb ({FakeMetzClients.RoleLabel("db")})",
            $"fatal: [localhost]: FAILED! => {{\"changed\": false, \"msg\": \"Clonage de {db.Name} impossible : stockage ceph-vm plein\"}}");
        return output.Recap(("localhost", 3, 2, 1));
    }

    /// <summary>Register demo: successful destruction of a former client (launched from the application, a few weeks ago).</summary>
    internal static FakeSemaphoreScript PastDestruction(FakeSemaphoreTemplate template, FakeMetzClients.Client client)
    {
        var output = new Output(template);
        output.Play($"Destruction de l'environnement {client.Code}");
        output.Task("Vérifier la confirmation", "ok: [localhost]");
        output.Task($"Arrêter les VM du pool {client.Code}", [.. client.Vms.Select(v => $"changed: [localhost] => (item={v.Name})")]);
        output.Task("Supprimer les VM", [.. client.Vms.Select(v => $"changed: [localhost] => (item={v.VmId})")]);
        output.Task($"Supprimer le pool {client.Code}", "changed: [localhost]");
        output.Task("Retirer les connexions Guacamole", "changed: [localhost]");
        output.Task("Retirer les sondes Uptime Kuma", "changed: [localhost]");
        return output.Recap(("localhost", 6, 5, 0));
    }

    /// <summary>
    ///     Deployment of a new client: VMs, pool and VLAN from the client's environment (computed by the wizard), otherwise from the rules of
    ///     ".regles" (next free slice of the register); code already taken → failure. With a Proxmox target set: the script stops after the
    ///     checks, the rest (pool, clones, network, start, probes) is played on the fake Proxmox by <see cref="FakeMetzProvisioner" />.
    /// </summary>
    private static FakeSemaphoreScript Deploy(Output output, JsonObject vars, FakeMetzRegistry registry, bool provisions)
    {
        var code = Text(vars, "client_code");
        if (string.IsNullOrWhiteSpace(code))
            return output.Undefined("client_code");
        if (registry.Find(code) is not null)
            return output.Fatal("Vérifier que le client n'existe pas", "localhost", $"Le pool {code} existe déjà : déploiement annulé");

        var deployment = Deployment(vars, code, registry);
        if (provisions)
        {
            output.Play($"Déploiement du client {code}");
            output.Task("Vérifier que le client n'existe pas", "ok: [localhost]");
            return output.Partial(deployment);
        }

        var vms = deployment.Vms;
        output.Play($"Déploiement du client {code}");
        output.Task($"Créer le pool {deployment.Pool}", "changed: [localhost]");
        foreach (var vm in vms)
            output.Task($"Cloner le template {vm.Template ?? "?"} ({FakeMetzClients.RoleLabel(vm.Role)})", $"changed: [localhost] => {{\"vmid\": {vm.VmId}, \"name\": \"{vm.Name}\"}}");
        output.Task($"Configurer le réseau (VLAN {deployment.Vlan})", "changed: [localhost]");
        var appVm = (vms.FirstOrDefault(v => v.Role == "app") ?? vms[0]).Name;
        var db = (vms.FirstOrDefault(v => v.Role == "db") ?? vms[^1]).Name;
        output.Task($"Installer l'application {deployment.Version}", $"changed: [{appVm}]");
        output.Task($"Créer la base app_{code}", $"changed: [{db}]");
        output.Task("Enregistrer les connexions Guacamole", "changed: [localhost]");
        output.Task("Ajouter les sondes Uptime Kuma", "changed: [localhost]");
        return output.Recap(("localhost", 4 + vms.Count, 4 + vms.Count, 0), (appVm, 1, 1, 0), (db, 1, 1, 0));
    }

    /// <summary>What the deployment creates: VMs of the client's environment ("vms"), otherwise computed from the rules of ".regles".</summary>
    private static FakeMetzDeployment Deployment(JsonObject vars, string code, FakeMetzRegistry registry)
    {
        var vmidBase = Number(vars, "vmid_base") ?? FakeMetzClients.VmIdBase;
        var step = Number(vars, "vmid_step") ?? FakeMetzClients.VmIdStep;
        var roles = vars["roles"] is JsonArray list ? [.. list.Select(r => r?.ToString()).OfType<string>().Where(r => r.Length > 0)] : new List<string> { "app", "db" };
        if (roles.Count == 0)
            roles = ["app", "db"];
        var rank = registry.FreeSlot(vmidBase, step, roles.Count);
        var pattern = Text(vars, "vm_name") ?? "{code}-{role}-01";
        string Expand(string text, string? role = null) => text.Replace("{code}", code, StringComparison.Ordinal).Replace("{role}", role ?? "", StringComparison.Ordinal);

        var planned = vars["vms"] is JsonArray vms
            ? vms.OfType<JsonObject>().Select(v => (VmId: Number(v, "vmid"), Name: Text(v, "name"), Role: Text(v, "role"))).ToList()
            : [];
        var machines = planned.Count > 0 && planned.All(v => v.VmId is not null && !string.IsNullOrWhiteSpace(v.Name) && !string.IsNullOrWhiteSpace(v.Role))
            ? planned.Select(v => new FakeMetzDeployVm(v.VmId!.Value, v.Name!, v.Role!, Text(vars, "template_" + v.Role))).ToList()
            : roles.Select((role, i) => new FakeMetzDeployVm(vmidBase + rank * step + i, Expand(pattern, role), role, Text(vars, "template_" + role))).ToList();
        return new FakeMetzDeployment(code, Text(vars, "client_name") ?? code, Text(vars, "app_version") ?? "?", Expand(Text(vars, "pool") ?? "{code}"),
            Number(vars, "vlan") ?? (Number(vars, "vlan_base") ?? FakeMetzClients.VlanBase) + rank, Text(vars, "storage"), Text(vars, "taille"), machines);
    }

    private static FakeSemaphoreScript Package(Output output, JsonObject vars)
    {
        var host = Text(vars, "target_host");
        if (string.IsNullOrWhiteSpace(host))
            return output.Undefined("target_host");
        output.Play($"Paquet d'application sur {host}");
        output.Task("Télécharger le paquet", $"ok: [{host}]");
        output.Task("Vérifier la somme SHA-256", $"ok: [{host}] => {{\"sha256\": \"{Text(vars, "package_sha256")}\"}}");
        output.Task("Lancer la commande de la fiche", $"changed: [{host}]");
        return output.Recap((host, 3, 1, 0));
    }

    // Like the real playbook: get_url, sha256sum, unzip -p manifest.yaml | base64; marks read by AppPackageRules.ReadCheck.
    private static FakeSemaphoreScript PackageCheck(Output output, JsonObject vars, FakePackagesState packages)
    {
        var url = Text(vars, "package_url");
        if (string.IsNullOrWhiteSpace(url))
            return output.Undefined("package_url");
        var file = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Segments[^1] : "";
        if (packages.Archive(file) is not { } archive)
            return output.Fatal("Télécharger le paquet", "localhost", $"Request failed: HTTP Error 404: Not Found ({url})");
        string? manifest = null;
        using (var zip = new System.IO.Compression.ZipArchive(new MemoryStream(archive), System.IO.Compression.ZipArchiveMode.Read))
        {
            if (zip.GetEntry("manifest.yaml") is { } entry)
            {
                using var copy = new MemoryStream();
                using (var stream = entry.Open())
                    stream.CopyTo(copy);
                manifest = Convert.ToBase64String(copy.ToArray());
            }
        }

        output.Play("Vérifier un paquet d'application");
        output.Task("Télécharger le paquet", "changed: [localhost]");
        output.Task("Calculer la somme SHA-256", $"ok: [localhost] => {{\"msg\": \"WILCO_PAQUET_SHA256={Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(archive))}\"}}");
        output.Task("Lire la fiche", manifest is null ? "ok: [localhost] => {\"msg\": \"manifest.yaml absent\"}" : $"ok: [localhost] => {{\"msg\": \"WILCO_PAQUET_FICHE={manifest}\"}}");
        return output.Recap(("localhost", 3, 1, 0));
    }

    private static FakeSemaphoreScript NodeUpdate(Output output, JsonObject vars)
    {
        var node = Text(vars, "node");
        if (string.IsNullOrWhiteSpace(node))
            return output.Undefined("node");
        output.Play($"Mise à jour du nœud {node}");
        output.Task("Gathering Facts", $"ok: [{node}]");
        output.Task("apt update", $"changed: [{node}]");
        output.Task("apt full-upgrade", $"changed: [{node}] => {{\"msg\": \"12 upgraded, 0 newly installed, 0 to remove and 0 not upgraded.\"}}");
        output.Task("Vérifier si un redémarrage est nécessaire", $"ok: [{node}] => {{\"msg\": \"Nouveau noyau installé : redémarrage nécessaire\"}}");
        var reboot = Text(vars, "reboot") != "non";
        if (reboot)
            output.Task("Redémarrer le nœud", $"changed: [{node}]");
        return output.Recap((node, reboot ? 5 : 4, reboot ? 3 : 2, 0));
    }

    private static string? Text(JsonObject vars, string name) => vars[name] switch
    {
        JsonValue value when value.TryGetValue<string>(out var text) => text,
        JsonValue value => value.ToJsonString(),
        _ => null
    };

    private static int? Number(JsonObject vars, string name) =>
        int.TryParse(Text(vars, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>Output being built: Semaphore preparation, then that of ansible-playbook.</summary>
    private sealed class Output
    {
        private readonly List<string> _Lines = [];

        /// <summary>Lines written so far.</summary>
        public IReadOnlyList<string> Lines => [.. _Lines];

        public Output(FakeSemaphoreTemplate template)
        {
            _Lines.Add($"Preparing: {template.Playbook}");
            _Lines.Add($"Updating Repository {Repository(template)}");
            _Lines.Add("Get current commit hash");
            _Lines.Add("Get current commit message");
            _Lines.Add("installing static inventory");
            _Lines.Add("No collections/requirements.yml file found. Skip galaxy install process.");
            _Lines.Add("No roles/requirements.yml file found. Skip galaxy install process.");
        }

        public void Play(string name)
        {
            _Lines.Add("");
            _Lines.Add(Stars($"PLAY [{name}]"));
        }

        /// <summary>Already formatted lines (tasks and their output), appended as is.</summary>
        public void Raw(IEnumerable<string> lines) => _Lines.AddRange(lines);

        public void Task(string name, params string[] results)
        {
            _Lines.Add("");
            _Lines.Add(Stars($"TASK [{name}]"));
            _Lines.AddRange(results);
        }

        public FakeSemaphoreScript Recap(params (string Host, int Ok, int Changed, int Failed)[] hosts)
        {
            _Lines.Add("");
            _Lines.Add(Stars("PLAY RECAP"));
            foreach (var (host, ok, changed, failed) in hosts)
                _Lines.Add(RecapLine(host, ok, changed, failed));
            return new FakeSemaphoreScript([.. _Lines], hosts.Any(h => h.Failed > 0));
        }

        /// <summary>Script interrupted after the checks: <paramref name="effect" /> plays the rest on the fake Metz Proxmox.</summary>
        public FakeSemaphoreScript Partial(FakeMetzEffect effect) => new([.. _Lines], false, Effect: effect);

        /// <summary>Missing survey variable: Ansible fails at the first task that uses it.</summary>
        public FakeSemaphoreScript Undefined(string variable, string host = "localhost")
        {
            Play("Vérification des variables");
            Task("Vérifier les variables du questionnaire",
                $"fatal: [{host}]: FAILED! => {{\"msg\": \"The task includes an option with an undefined variable. The error was: '{variable}' is undefined\"}}");
            return Recap((host, 0, 0, 1));
        }

        private static readonly System.Text.Json.JsonSerializerOptions _RawJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        public FakeSemaphoreScript Fatal(string task, string host, string message)
        {
            Play("Vérifications");
            Task(task, $"fatal: [{host}]: FAILED! => {{\"changed\": false, \"msg\": {System.Text.Json.JsonSerializer.Serialize(message, _RawJson)}}}");
            return Recap((host, 0, 0, 1));
        }

        private static string Repository(FakeSemaphoreTemplate template) =>
            template.ProjectId == FakeSemaphoreState.InfraProject ? "https://forgejo.example.com/demo/ansible-demo.git" : "https://forgejo.example.com/demo/ansible-clients.git";
    }

    /// <summary>ansible-playbook header ("TASK [name]"…): Ansible pads it with asterisks up to 80 columns.</summary>
    internal static string Stars(string text) => text + " " + new string('*', Math.Max(3, 79 - text.Length));

    /// <summary>Line of a host in the ansible-playbook PLAY RECAP.</summary>
    internal static string RecapLine(string host, int ok, int changed, int failed) =>
        $"{host,-26}: ok={ok,-4} changed={changed,-4} unreachable=0    failed={failed,-4} skipped=0    rescued=0    ignored=0";
}
