using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ClientNetworkDeployRulesTests
{
    private static readonly DatacenterRef _Prod = new("dc-prod", "Production", DatacenterProtection.Production);

    private static readonly ClientNetworkPlan _Network = ClientNetworkPlan.Default;

    private static ClientDto Client(string code, int? cc) => new() { Code = code, Name = code.ToUpperInvariant(), DatacenterId = "dc-prod", Pool = code, Cc = cc };

    [Test]
    public void Plan_WhenCcVnetPoolOrCodeIsTaken_ShouldNameEachCollisionAndKeepTheThreeVlans()
    {
        var free = ClientNetworkDeployRules.Plan(_Network, _Prod, "alu", "Atelier Lumière", 38, 38, new ClientNetworkTaken(new Dictionary<int, string>(), [], [], []));
        var taken = ClientNetworkDeployRules.Plan(_Network, _Prod, "alu", "Atelier Lumière", 38, 39,
            new ClientNetworkTaken(new Dictionary<int, string> { [38] = "Cabinet Morel" }, ["front38"], ["cl-38"], [Client("alu", null), Client("mor", 38)]));
        var variables = ClientNetworkDeployRules.Variables(free, "clients", _Network);

        Assert.Multiple(() =>
        {
            Assert.That(free is { CanDeploy: true, Pool: "cl-38", Workspace: "cl-38", ConfirmCode: "alu-38" }, Is.True);
            Assert.That(free.Vlans.Select(v => (v.Tag, v.Vnet, v.Cidr, v.Gateway, v.Zone)), Is.EqualTo(new[]
            {
                (2381, "sec38", "172.17.38.0/24", "172.17.38.1", "Security"), (2382, "front38", "172.18.38.0/24", "172.18.38.1", "Front"),
                (2383, "back38", "172.19.38.0/24", "172.19.38.1", "Back")
            }));
            Assert.That(taken.Collisions, Has.Count.EqualTo(4), string.Join(" | ", taken.Collisions));
            Assert.That(string.Join(" ", taken.Collisions), Does.Contain("Cabinet Morel").And.Contain("front38").And.Contain("cl-38").And.Contain("ALU"));
            Assert.That(variables["vlans"]!["back"]!["vlan_id"]!.GetValue<int>(), Is.EqualTo(2383), "valeurs passées au module, sous le suffixe de la zone");
            Assert.That(ClientNetworkDeployRules.Validate("alu", "Atelier", 100), Is.Not.Null, "n° du client de 0 à 99");
        });
    }

    [Test]
    public void Plan_WhenZonesVlanBaseAndPrefixAreSet_ShouldFollowTheSettings()
    {
        var network = ClientNetworkPlan.From("DMZ:dmz;Web:web;Data:data", 3000, "172.20");
        var plan = ClientNetworkDeployRules.Plan(network, _Prod, "alu", "Atelier Lumière", 7, 7, new ClientNetworkTaken(new Dictionary<int, string>(), [], [], []));
        var machines = ClientMachineRules.Machines(network, 7, ClientMachineRules.Models[0], []);

        Assert.Multiple(() =>
        {
            Assert.That(plan.Vlans.Select(v => (v.Tag, v.Vnet, v.Cidr, v.Zone, v.Suffix)), Is.EqualTo(new[]
            {
                (3071, "dmz07", "172.21.7.0/24", "DMZ", "dmz"), (3072, "web07", "172.22.7.0/24", "Web", "web"), (3073, "data07", "172.23.7.0/24", "Data", "data")
            }));
            Assert.That(machines.Select(m => m.Address), Is.EqualTo(new[] { "172.21.7.11", "172.22.7.12", "172.23.7.13" }));
            Assert.That(network.ParseTag(3072), Is.EqualTo((7, ClientVlanRole.Front)));
            Assert.That(network.ParseTag(2072), Is.Null, "hors de la base réglée");
            Assert.That(network.ParseTag(3075), Is.Null, "zone 5 : hors plan");
            var fallback = ClientNetworkPlan.From("illisible", -1, "x");
            Assert.That(fallback.VlanBase, Is.EqualTo(2000));
            Assert.That(fallback.Prefix, Is.EqualTo("172.16"));
            Assert.That(fallback.Zones.Select(z => z.Suffix), Is.EqualTo(new[] { "sec", "front", "back" }), "réglages illisibles : le plan par défaut");
        });
    }

    [TestCase("Security:sec;Front:front;Back:back", true)]
    [TestCase("DMZ:dmz ; Web:web ; Data:data", true)]
    [TestCase("Security:sec;Front:front", false)]
    [TestCase("Security:sec;Front:front;Back:back;Data:data", false)]
    [TestCase("Security:Sec;Front:front;Back:back", false)]
    [TestCase("Security:sec;Front:frontend;Back:back", false)]
    [TestCase("Security:sec;Front:sec;Back:back", false)]
    [TestCase("Security:1sec;Front:front;Back:back", false)]
    [TestCase("Security;Front:front;Back:back", false)]
    public void ZonesError_WhenTheSettingIsTyped_ShouldAcceptExactlyThreeReadableZones(string text, bool valid) =>
        Assert.That(ClientNetworkPlan.ZonesError(text) is null, Is.EqualTo(valid));

    [TestCase("172.16", true)]
    [TestCase("10.0", true)]
    [TestCase("172.253", false)]
    [TestCase("172", false)]
    [TestCase("0.16", false)]
    [TestCase("010.16", false)]
    [TestCase("10.016", false)]
    [TestCase("172.0", true)]
    [TestCase("172.16.0", false)]
    public void PrefixError_WhenTheSettingIsTyped_ShouldAcceptTwoOctets(string text, bool valid) =>
        Assert.That(ClientNetworkPlan.PrefixError(text) is null, Is.EqualTo(valid));

    [Test]
    public void ParsePlan_WhenOpenTofuPrintsItsPlan_ShouldRefuseAnyDestroyOrReplace()
    {
        static OpenTofuPlanSummary? Parse(params string[] lines) => ClientNetworkDeployRules.ParsePlan(lines);

        Scenarios.Run(
            ("création seule : acceptée", () =>
            {
                var plan = Parse("  # proxmox_virtual_environment_pool.client will be created", "\u001b[1mPlan:\u001b[0m 7 to add, 0 to change, 0 to destroy.");
                Assert.That(plan is { Add: 7, Change: 0, Destroy: 0 }, Is.True);
                Assert.That(ClientNetworkDeployRules.Refusal(plan!), Is.Null);
            }),
            ("destruction : refusée, adresse citée", () =>
            {
                var plan = Parse("  # proxmox_virtual_environment_vm.db will be destroyed\n", "Plan: 1 to add, 0 to change, 1 to destroy.");
                Assert.That(ClientNetworkDeployRules.Refusal(plan!), Does.Contain("proxmox_virtual_environment_vm.db"));
            }),
            ("remplacement : refusé", () =>
                Assert.That(ClientNetworkDeployRules.Refusal(Parse("  # proxmox_virtual_environment_sdn_vnet.net[\"sec\"] must be replaced",
                    "Plan: 1 to import, 1 to add, 0 to change, 1 to destroy.")!), Is.Not.Null)),
            ("rien à faire : accepté", () => Assert.That(Parse("No changes. Your infrastructure matches the configuration.") is { Add: 0, Destroy: 0 }, Is.True)),
            ("sortie sans bilan : illisible", () => Assert.That(Parse("Error: Invalid provider configuration"), Is.Null)));
    }

    [Test]
    public void Variables_WhenMachinesAndPackagesAreChosen_ShouldPassSizedMachinesAndOnlyTheManifestCommand()
    {
        var sizes = new[] { ClientMachineRules.ParseSize(ClientMachineSize.S, "1/2/20"), ClientMachineRules.ParseSize(ClientMachineSize.M, "x"), ClientMachineRules.ParseSize(ClientMachineSize.L, "6/12/120") };
        var machines = ClientMachineRules.Machines(_Network, 38, ClientMachineRules.Models[0], sizes);
        var plan = ClientNetworkDeployRules.Plan(_Network, _Prod, "alu", "Atelier Lumière", 38, 38, new ClientNetworkTaken(new Dictionary<int, string>(), [], [], [])) with { Machines = machines };
        var variables = ClientNetworkDeployRules.Variables(plan, "clients", _Network)["machines"]!;
        var manifest = new AppPackageManifest
        {
            Name = "Appli", Version = "2.4.1", Systems = [ClientMachineSystem.WindowsServer2025], Install = "setup.exe --port {port_web} --db-password {db_password} --host {machine}",
            Parameters =
            [
                new AppPackageParameter { Name = "port_web", Type = AppPackageParameterType.Number, Default = "8443" },
                new AppPackageParameter { Name = "db_password", Type = AppPackageParameterType.Secret }
            ]
        };
        var command = AppPackageRules.Render(manifest, new Dictionary<string, string>(), machines[1], out _);

        Assert.Multiple(() =>
        {
            Assert.That(machines.Select(m => (m.Name, m.Cores, m.MemoryGb, m.DiskGb, m.Address)), Is.EqualTo(new[]
            {
                ("cl38-fw-01", 1, 2, 20, "172.17.38.11"), ("cl38-app-01", 6, 12, 120, "172.18.38.12"), ("cl38-db-01", 2, 4, 40, "172.19.38.13")
            }), "S réglé, L réglé, M illisible : valeur d'origine");
            Assert.That(variables["cl38-app-01"]!["memory"]!.GetValue<int>(), Is.EqualTo(12 * 1024));
            Assert.That(variables["cl38-fw-01"]!["networks"]!.AsArray().Select(n => n!["address"]!.GetValue<string>()), Is.EqualTo(new[] { "172.17.38.11/24", "172.18.38.11/24", "172.19.38.11/24" }));
            Assert.That(variables["cl38-fw-01"]!["networks"]!.AsArray().Select(n => n!["vlan"]!.GetValue<string>()), Is.EqualTo(new[] { "sec", "front", "back" }));
            Assert.That(ClientMachineRules.Validate([new ClientMachineRequest { Kind = ClientMachineKind.Lxc, System = ClientMachineSystem.WindowsServer2022 }]), Is.Not.Null, "Windows toujours en VM");
            Assert.That(command!.Command, Is.EqualTo("setup.exe --port 8443 --db-password {{ package_secrets.db_password }} --host cl38-app-01"), "secret jamais dans la ligne");
            Assert.That(command.Shown, Does.Contain("••••"));
            Assert.That(AppPackageRules.Render(manifest, new Dictionary<string, string> { ["port_web"] = "1;reboot" }, machines[1], out var refused), Is.Null);
            Assert.That(refused, Is.Not.Null, "réponse qui n'est pas un nombre sûr : refusée");
            Assert.That(AppPackageRules.Validate(manifest with { Install = "setup.exe {inconnu}" }), Is.Not.Null, "commande sans inconnue");
        });
    }

    /// <summary>Package text that Ansible would render ("{{ lookup('pipe', …) }}"): refused when added, and at launch for a package saved before.</summary>
    [TestCase("setup.sh {{ lookup('pipe', 'id') }}", null, null)]
    [TestCase("setup.sh {% for x in y %}", null, null)]
    [TestCase("setup.sh {{machine}}", null, null)]
    [TestCase("setup.sh", "upgrade.sh {# x #}", null)]
    [TestCase("setup.sh", null, "2.{{ 7*7 }}")]
    public void Validate_WhenAPackageCarriesAnAnsibleTemplate_ShouldRefuseItWhenAddedAndAtLaunch(string install, string? update, string? version)
    {
        var manifest = new AppPackageManifest
        {
            Name = "Appli", Version = version ?? "1.0", Systems = [ClientMachineSystem.WindowsServer2025], Install = install, Update = update
        };
        var machine = ClientMachineRules.Machines(_Network, 38, ClientMachineRules.Models[0],
            [ClientMachineRules.ParseSize(ClientMachineSize.S, "1/2/20"), ClientMachineRules.ParseSize(ClientMachineSize.M, "2/4/40"), ClientMachineRules.ParseSize(ClientMachineSize.L, "6/12/120")])[0];

        var command = AppPackageRules.Render(manifest, new Dictionary<string, string>(), machine, out var error);

        Assert.Multiple(() =>
        {
            Assert.That(AppPackageRules.Validate(manifest), Is.Not.Null, "ajout");
            Assert.That(command, Is.Null, "lancement d'un paquet déjà enregistré");
            Assert.That(error, Is.Not.Null.And.Not.Empty);
        });
    }

    [Test]
    public void UrlError_WhenTheAddressCarriesAnAnsibleTemplate_ShouldRefuseIt() =>
        Assert.That(AppPackageRules.UrlError("https://depot.example.org/appli.zip?x={{7*7}}"), Is.Not.Null);

    [Test]
    public void ClientName_WhenItCarriesAnAnsibleTemplate_ShouldBeReplacedByTheCode()
    {
        var client = new ClientDto { Code = "kilo", Name = "Kilo {{ 7*7 }}", DatacenterId = "metz", Pool = "kilo" };

        Assert.Multiple(() =>
        {
            Assert.That(ClientRules.NameOf("Kilo {{ 7*7 }}", "kilo"), Is.EqualTo("kilo"), "importé d'un commentaire de pool ou de Semaphore");
            Assert.That(ClientEnvironmentSync.NewEnvironmentVariables(client, [], null), Does.Not.Contain("{{"), "nom gardé d'avant le contrôle");
        });
    }

    [Test]
    public void Compose_WhenTheAnswersAreWrong_ShouldRefuseNoMachineBadMailBadThresholdAndBadBackup()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ClientMachineRules.Required([]), Is.Not.Null, "un client sans machine ne monte pas au plan");
            Assert.That(ClientMachineRules.Required(ClientMachineRules.Models[0]), Is.Null);
            Assert.That(ClientMachineRules.MailError("pas-un-mail"), Is.Not.Null, "adresse mail invalide");
            Assert.That(ClientMachineRules.MailError(" astreinte@example.com "), Is.Null);
            Assert.That(ClientMachineRules.MailError("  "), Is.Null, "vide : pas de mail");
            Assert.That(ClientMachineRules.MailError("astreinte$HOME@example.com"), Is.Not.Null, "refusé par la sonde à la fin");
            Assert.That(ClientMachineRules.SiteError("https://client.example.com/accueil du site"), Is.Not.Null, "espace dans l'adresse");
            Assert.That(ClientMachineRules.SiteError("https://client.example.com/?x=$HOME"), Is.Not.Null, "variable dans l'adresse");
            Assert.That(ClientMachineRules.SiteError(" https://client.example.com "), Is.Null);
            Assert.That(ClientMachineRules.ResourcesError(new ClientMonitoringRequest { CpuPercent = 101 }), Is.Not.Null);
            Assert.That(ClientMachineRules.ThresholdsError(90, null, 0), Is.EqualTo(Messages.ClientEnv_Validation_PercentEmpty), "seuil vidé refusé");
            Assert.That(ClientMachineRules.ThresholdsError(90, 0, 85), Is.Null, "0 : désactivé");
            Assert.That(ClientMachineRules.ResourcesError(new ClientMonitoringRequest { CpuPercent = 90, DiskPercent = 85 }), Is.Null);
            Assert.That(ClientMachineRules.BackupError(new ClientBackupRequest { Time = "25:00" }), Is.Not.Null);
            Assert.That(ClientMachineRules.BackupError(new ClientBackupRequest { Time = "02:00", KeepDays = 366 }), Is.Not.Null);
            Assert.That(ClientMachineRules.BackupError(new ClientBackupRequest { Time = "02:00", KeepDays = 14 }), Is.Null);
        });
    }

    [Test]
    public void Probes_WhenResourcesAreWatched_ShouldAddOneExternalProbePerMachineNamingItsThresholds()
    {
        var machines = ClientMachineRules.Machines(_Network, 38, ClientMachineRules.Models[0], []);
        var none = ClientMachineRules.Probes(machines, [], new ClientMonitoringRequest { Ping = false, Ports = false });
        var probes = ClientMachineRules.Probes(machines, [], new ClientMonitoringRequest { Ping = false, Ports = false, CpuPercent = 90, DiskPercent = 85 });

        Assert.Multiple(() =>
        {
            Assert.That(none, Is.Empty);
            Assert.That(probes, Has.Count.EqualTo(machines.Count));
            Assert.That(probes.All(p => p.Type == ProbeType.External), Is.True);
            Assert.That(probes[0].Name, Does.Contain(machines[0].Name).And.Contain("CPU").And.Contain("90").And.Contain("85").And.Not.Contain("RAM"));
            Assert.That(ClientMachineRules.Alerts("alu", new ClientMonitoringRequest { Teams = true, MailTo = " a@example.com " }),
                Is.EqualTo(new ProbeClientAlerts { ClientCode = "alu", Teams = true, EmailTo = "a@example.com" }), "« Prévenir » au plan");
            Assert.That(ClientMachineRules.Alerts("alu", new ClientMonitoringRequest { Teams = false, MailTo = " " }), Is.Null);
        });
    }

    [Test]
    public void BackupJob_WhenPlanned_ShouldCoverThePoolEveryNightWithItsDailyRetention()
    {
        var plan = ClientMachineRules.BackupPlan(new ClientBackupRequest(), "pbs-main", "03:30", 21, "cl-38");
        var job = ClientMachineRules.BackupJob("alu_38", "Atelier Lumière", plan!);

        Assert.Multiple(() =>
        {
            Assert.That(ClientMachineRules.BackupPlan(null, "pbs-main", "02:00", 14, "cl-38"), Is.Null);
            Assert.That(plan, Is.EqualTo(new ClientBackupPlanDto("pbs-main", "03:30", 21, "cl-38")), "heure et jours vides : ceux du réglage");
            Assert.That(job.Id, Is.EqualTo("wilco-alu-38"), "identifiant : lettres, chiffres, tirets");
            Assert.That((job.Selection, job.Pool, job.Storage, job.Schedule, job.KeepDaily), Is.EqualTo((BackupSelection.Pool, "cl-38", "pbs-main", "03:30", 21)));
            Assert.That(global::Entities.Validation.ProxmoxValidator.BackupJob(job, true), Is.Null, "valide pour le service des sauvegardes");
        });
    }

    [Test]
    public void ReadCheck_WhenTheCheckPlaybookLogsItsMarkers_ShouldGiveTheLastChecksumAndTheManifest()
    {
        var sha = new string('a', 64);
        var fiche = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("name: Appli"));
        var lines = new[] { "TASK [Somme]", "ok: [localhost] => {\"msg\": \"WILCO_PAQUET_SHA256=" + new string('b', 64) + "\"}", "{\"msg\": \"WILCO_PAQUET_SHA256=" + sha + "\"}",
            "{\"msg\": \"WILCO_PAQUET_FICHE=" + fiche + "\"}" };

        Assert.Multiple(() =>
        {
            Assert.That(AppPackageRules.ReadCheck(lines), Is.EqualTo(new AppPackageCheck(sha, "name: Appli")));
            Assert.That(AppPackageRules.ReadCheck(lines[..3]), Is.EqualTo(new AppPackageCheck(sha, null)), "pas de fiche");
            Assert.That(AppPackageRules.ReadCheck(["WILCO_PAQUET_SHA256=" + new string('a', 63)]), Is.Null, "somme tronquée : illisible");
            Assert.That(AppPackageRules.ReadCheck([lines[2], "WILCO_PAQUET_FICHE=" + Convert.ToBase64String(new byte[AppPackageRules.MaxManifestBytes + 1])])!.ManifestError,
                Is.Not.Null, "fiche trop grosse");
            Assert.That(AppPackageRules.AddError("ftp://x", sha), Is.EqualTo(Messages.AppPackage_Validation_Url), "raison du bouton grisé");
            Assert.That(AppPackageRules.AddError("https://depot.example.com/a.zip", "abc"), Is.EqualTo(Messages.AppPackage_Validation_Sha));
            Assert.That(AppPackageRules.AddError("https://depot.example.com/a.zip", sha), Is.Null);
        });
    }

    [Test]
    public void Variables_WhenOnlyTheChosenDatacenterDiffers_ShouldNameTheTargetDatacenter()
    {
        var labo = new DatacenterRef("dc-labo", "Labo", DatacenterProtection.Test);
        var taken = new ClientNetworkTaken(new Dictionary<int, string>(), [], [], []);
        var a = ClientNetworkDeployRules.Variables(ClientNetworkDeployRules.Plan(_Network, labo, "alu", "Alu", 38, 38, taken), "clients", _Network, "https://labo:8006");
        var b = ClientNetworkDeployRules.Variables(ClientNetworkDeployRules.Plan(_Network, _Prod, "alu", "Alu", 38, 38, taken), "clients", _Network, "https://prod:8006");
        Assert.Multiple(() =>
        {
            Assert.That(a.ToJsonString(), Is.Not.EqualTo(b.ToJsonString()));
            Assert.That((string?)a["target"]!["datacenter_id"], Is.EqualTo("dc-labo"));
            Assert.That((string?)b["target"]!["proxmox_endpoint"], Is.EqualTo("https://prod:8006"));
        });
    }
}
