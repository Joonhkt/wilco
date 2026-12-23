namespace Wilco.FakePve;

/// <summary>
///     Starting clients of the fake Metz cluster: same codes, company names, VMIDs, VM names and VLANs as <see cref="FakePveState" /> (seed
///     <see cref="FakePveState.MetzSeed" />), plus the installed application version, the contact and the maintenance window. The fake Guacamole
///     sticks to this list; the fake Semaphore and Uptime Kuma start from it, then follow the live registry (<see cref="FakeMetzRegistry" />).
/// </summary>
internal static class FakeMetzClients
{
    // Application version, in client order: most on 1.2.0 (Stable), a few behind, Citadelle and Mistral on
    // Beta (2), Ondine on 3.0.3, beyond the demo channels (no channel).
    private static readonly string[] _Versions =
    [
        "1.2.0", "1.1.4", "2.2.0", "1.0.7", "1.2.0", "1.2.0", "1.2.0", "1.1.4",
        "1.2.0", "3.0.3", "1.2.0", "2.1.5", "1.2.0", "1.0.7", "1.2.0", "1.2.0"
    ];

    /// <summary>VMID base and step, VLAN base: numbering rules of the Semaphore environment ".regles".</summary>
    public const int VmIdBase = 5000;

    public const int VmIdStep = 10;
    public const int VlanBase = 200;

    /// <summary>Disabled client in the demo registry (contract suspended): VMs stopped.</summary>
    public const string Disabled = "mistral";

    /// <summary>Deployment in progress in the demo: the cloning of its application server is not finished.</summary>
    public const string Deploying = "lumiere";

    /// <summary>Failed deployment in the demo: the cloning of its database failed.</summary>
    public const string DeployFailed = "kappa";

    /// <summary>Client without a Semaphore environment (page to be completed in the demo).</summary>
    public const string NoEnvironment = "horizon";

    /// <summary>Client destroyed in the demo: no more pool nor environment, only its destruction task in Semaphore.</summary>
    public static Client Destroyed { get; } = new(-1, "nova", "Nova Pharma", "1.1.4", 0, [new Vm(5190, "nova-app-01", "app"), new Vm(5191, "nova-db-01", "db")]);

    /// <summary>Half-deployed clients (last in <see cref="FakePveState.MetzClients" />): Semaphore environment and application server only.</summary>
    public static IReadOnlySet<string> PartlyDeployed { get; } = new HashSet<string>([DeployFailed, Deploying], StringComparer.Ordinal);

    private static readonly IReadOnlyList<Client> _Every = FakePveState.MetzClients
        .Select((client, index) => new Client(index, client.Code, client.Name, _Versions[index % _Versions.Length], VlanBase + index,
            Roles(index, client.Code).Select((role, rank) => new Vm(VmIdBase + index * VmIdStep + rank, $"{client.Code}-{role}-01", role)).ToList()))
        .ToList();

    /// <summary>Deployed clients (consecutive ranks from 0): probes, Guacamole connections, Semaphore environment and history.</summary>
    public static IReadOnlyList<Client> All { get; } = [.. _Every.Where(c => !PartlyDeployed.Contains(c.Code))];

    /// <summary>Half-deployed clients: their Semaphore environment plans an application server and a database.</summary>
    public static IReadOnlyList<Client> Partial { get; } = [.. _Every.Where(c => PartlyDeployed.Contains(c.Code))];

    public static Client? Find(string? code) => All.FirstOrDefault(c => string.Equals(c.Code, code, StringComparison.Ordinal));

    /// <summary>
    ///     Contact at the client (variable "contacts" of its Semaphore environment, taken into its page by the demo); Iris has none
    ///     (page to be completed). Numbers reserved for fiction (ARCEP).
    /// </summary>
    public static string? Contact(string code) => code switch
    {
        "acme" => "Nathalie Roux · DSI · 01 99 00 12 34 · n.roux@acme.example",
        "boreal" => "Marc Lefèvre · Responsable SI · 02 61 91 23 45 · m.lefevre@boreal.example",
        "citadel" => "Isabelle Moreau · DSI · 01 99 00 41 00 · i.moreau@citadel.example; Thomas Petit · astreinte · 06 39 98 22 33",
        "delta" => "Céline Bertrand · Responsable informatique · 03 53 01 55 66 · c.bertrand@delta.example",
        "eole" => "Julien Mercier · DSI · 04 65 71 20 30 · j.mercier@eole.example",
        "fjord" => "Aurélie Fontaine · Responsable SI · 02 61 91 44 55 · a.fontaine@fjord.example",
        "granit" => "Olivier Chevalier · DSI · 04 65 71 33 22 · o.chevalier@granit.example",
        "ondine" => "Bruno Petit · DSI · 05 36 49 67 12 · b.petit@ondine.example",
        "sirocco" => "Valérie Girard · Responsable informatique · 03 53 01 87 65 · v.girard@sirocco.example",
        "mistral" => "Antoine Rousseau · Direction · 04 65 71 89 12 · a.rousseau@mistral.example",
        "opale" => "Émilie Blanc · DSI · 01 99 00 56 78 · e.blanc@opale.example",
        "pleiade" => "Laurent Gauthier · Responsable SI · 01 99 00 90 12 · l.gauthier@pleiade.example",
        "kappa" => "Camille Perrin · DSI · 04 65 71 45 78 · c.perrin@kappa.example",
        "lumiere" => "Hugo Lemaire · Responsable SI · 03 53 01 12 45 · h.lemaire@lumiere.example",
        _ => null
    };

    /// <summary>Maintenance window (variable "maintenance_window" of the Semaphore environment).</summary>
    public static string? Window(string code) => code switch
    {
        "acme" => "mar,jeu 20:00-23:00",
        "boreal" => "lun-ven 19h-7h",
        "citadel" => "sam 08:00-12:00",
        "delta" or "kappa" or "lumiere" => "dim 06:00-10:00",
        "eole" => "mer 21:00-23:00",
        "fjord" => "sam 22:00-02:00",
        "granit" => "jeu 20:00-22:00",
        "iris" => "dim 07:00-09:00",
        "ondine" => "lun 21:00-23:00",
        "sirocco" => "sam,dim 06:00-08:00",
        _ => "dim 06:00-10:00"
    };

    /// <summary>
    ///     Default zones of the client addressing plan (Settings › Clients): VNet suffix and rank. VLAN <c>2000 + 10 × n° + rang</c>,
    ///     range <c>172.(16 + rang).n°.0/24</c>, gateway at <c>.1</c>.
    /// </summary>
    internal static IReadOnlyList<(string Suffix, int Zone)> Zones { get; } = [("sec", 1), ("front", 2), ("back", 3)];

    /// <summary>VLAN of a zone of client no. <paramref name="cc" /> (default plan).</summary>
    internal static int ZoneTag(int cc, int zone) => 2000 + cc * 10 + zone;

    /// <summary>Network of a client zone (without mask), <paramref name="third" /> in place of the number for a range changed by hand.</summary>
    internal static string ZoneNetwork(int cc, int zone, int? third = null) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"172.{16 + zone}.{third ?? cc}.0");

    /// <summary>Gateway of a client zone.</summary>
    internal static string ZoneGateway(int cc, int zone, int? third = null) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"172.{16 + zone}.{third ?? cc}.1");

    /// <summary>Proxmox tag of a VM's role ("app", "mariadb", "web"), as on the VMs of the starting clients.</summary>
    public static string RoleTag(string role) => role == "db" ? "mariadb" : role;

    /// <summary>Role of a VM in plain words (Proxmox description).</summary>
    public static string RoleLabel(string role) => role switch { "app" => "serveur d'application", "db" => "base MariaDB", "web" => "serveur web", _ => role };

    // Same rule as FakePveState.SeedMetz: application server and MariaDB database, plus a web server for one client out of three (not for an unfinished
    // deployment, which plans server and database).
    private static string[] Roles(int index, string code) =>
        index % 3 == 0 && !PartlyDeployed.Contains(code) ? ["app", "db", "web"] : ["app", "db"];

    /// <summary>VM of a client: VMID, name ("acme-app-01") and role (app, db, web).</summary>
    internal sealed record Vm(int VmId, string Name, string Role)
    {
        /// <summary>The application server runs Windows (RDP), the database and the web server Debian (SSH).</summary>
        public bool Windows => Role == "app";
    }

    /// <summary>A client: rank (identifiers of its probes), code, company name, version, VLAN, VMs.</summary>
    internal sealed record Client(int Index, string Code, string Name, string Version, int Vlan, IReadOnlyList<Vm> Vms)
    {
        public Vm? Of(string role) => Vms.FirstOrDefault(v => v.Role == role);
    }
}

/// <summary>
///     Live registry of the clients of the fake Metz cluster, shared by the fake Semaphore and Uptime Kuma of one instance of the fake services: the
///     starting clients (<see cref="FakeMetzClients.All" />), plus those "Déployer un client" created in the fake Proxmox, minus those
///     "Détruire un environnement" deleted there. Read at each task run: restarts, reboots, updates and
///     destruction know a deployed client, and the next deployment takes the following VMID slice.
/// </summary>
public sealed class FakeMetzRegistry
{
    private readonly Lock _Lock = new();
    private readonly List<FakeMetzClients.Client> _Clients = [.. FakeMetzClients.All];

    // Ranks and VMIDs of the unfinished deployments of the demo: already taken on the fake Proxmox.
    private int _NextIndex = FakeMetzClients.All.Count + FakeMetzClients.Partial.Count;

    internal IReadOnlyList<FakeMetzClients.Client> Clients
    {
        get
        {
            lock (_Lock)
                return [.. _Clients];
        }
    }

    internal FakeMetzClients.Client? Find(string? code)
    {
        lock (_Lock)
            return _Clients.FirstOrDefault(c => string.Equals(c.Code, code, StringComparison.Ordinal));
    }

    /// <summary>
    ///     Deployed client, at the next rank (never reused: its MariaDB queries and probes are its own); a client with the same code is
    ///     replaced.
    /// </summary>
    internal FakeMetzClients.Client Add(string code, string name, string version, int vlan, IReadOnlyList<FakeMetzClients.Vm> vms)
    {
        lock (_Lock)
        {
            _Clients.RemoveAll(c => string.Equals(c.Code, code, StringComparison.Ordinal));
            var client = new FakeMetzClients.Client(_NextIndex++, code, name, version, vlan, vms);
            _Clients.Add(client);
            return client;
        }
    }

    /// <summary>Destroyed client: removed from the registry (null if it was not in it).</summary>
    internal FakeMetzClients.Client? Remove(string code)
    {
        lock (_Lock)
        {
            var client = _Clients.FirstOrDefault(c => string.Equals(c.Code, code, StringComparison.Ordinal));
            if (client is not null)
                _Clients.Remove(client);
            return client;
        }
    }

    /// <summary>
    ///     First VMID slice (<paramref name="vmidBase" /> + rank × <paramref name="step" />, one VMID per role) none of whose VMIDs belongs
    ///     to a client of the registry: rank of the next client according to the rules of ".regles".
    /// </summary>
    internal int FreeSlot(int vmidBase, int step, int roles)
    {
        lock (_Lock)
        {
            var used = _Clients.Concat(FakeMetzClients.Partial).SelectMany(c => c.Vms).Select(v => v.VmId).ToHashSet();
            var slot = 0;
            while (Enumerable.Range(0, Math.Max(1, roles)).Any(i => used.Contains(vmidBase + slot * step + i)))
                slot++;
            return slot;
        }
    }
}
