using Entities.Models;
using Entities.Services;
using Wilco.Api.Connectors;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ClientEnvironmentRulesTests
{
    private static readonly DatacenterRef _Prod = new("dc-prod", "Production", DatacenterProtection.Production);

    private static SdnVnetDto Vnet(string name, int tag, string? alias = null) => new() { Name = name, Zone = "clients", Tag = tag, Alias = alias };

    private static SdnSubnetDto Subnet(string vnet, string cidr) => new() { Id = $"clients-{cidr}", Vnet = vnet, Cidr = cidr };

    private static GuestSummary Guest(int vmId, string name, string? pool, GuestType type = GuestType.Qemu) =>
        new() { DatacenterId = "dc-prod", DatacenterName = "Production", VmId = vmId, Name = name, Pool = pool, Type = type, Status = "running" };

    [Test]
    public void Detect_WhenVlansPoolsStateAndBackupsAreRead_ShouldGroupByCcCompareWithStateAndSayWhatIsMissing()
    {
        var read = new ClientDatacenterRead(_Prod,
            [
                // No. 38 complete: 3 VLANs, pool named like the alias, backed up; range of the 3rd zone changed by hand.
                Vnet("alusec", 2381, "alu"), Vnet("alufront", 2382, "alu"), Vnet("aluback", 2383, "alu"),
                // No. 07: no 3rd zone VLAN; pool found through its "cl07-…" machines; no backup.
                Vnet("vrdsec", 2071), Vnet("vrdfront", 2072),
                // No. 23: a single VLAN, no pool. Outside the plan: 2385 (zone 5), 1640, 3001.
                Vnet("brnsec", 2231), Vnet("x", 2385), Vnet("y", 1640), Vnet("z", 3001)
            ],
            [Subnet("alusec", "172.17.38.0/24"), Subnet("alufront", "172.18.38.0/24"), Subnet("aluback", "172.19.138.0/24")],
            [("alu", "Atelier Lumière"), ("verdier", "Maison Verdier"), ("labo", null)],
            [
                Guest(3801, "cl38-fw-01", "alu"), Guest(3802, "cl38-db-02", "alu", GuestType.Lxc), Guest(701, "cl07-app-01", "verdier"),
                Guest(702, "cl07-db-01", "verdier"), Guest(2301, "cl23-app-01", "labo")
            ],
            [new BackupJobInfo("nuit", true, "pbs", false, [], [], "alu", null)], ["labo"]);
        var state = new OpenTofuState
        {
            Workspace = "cl-38", LastRun = OpenTofuRunState.Succeeded,
            Vnets = [new OpenTofuVnet("alusec", 2381, "alu"), new OpenTofuVnet("alufront", 2382, null), new OpenTofuVnet("aluback", 2383, null)],
            Subnets = [new OpenTofuSubnet("alusec", "172.17.38.0/24"), new OpenTofuSubnet("aluback", "172.19.38.0/24")],
            Machines = [new OpenTofuMachine(3801, "cl38-fw-01", "alu"), new OpenTofuMachine(3803, "cl38-app-01", "alu")]
        };
        ClientDto[] registry = [new() { Code = "verdier", Name = "Maison Verdier", DatacenterId = "dc-prod", Pool = "verdier" }];

        var clients = ClientEnvironmentRules.Detect(ClientNetworkPlan.Default, read, [state], registry, new HashSet<string>(), onlyDatacenter: true).ToDictionary(c => c.Cc);
        var alu = clients[38];
        var vrd = clients[7];
        var brn = clients[23];

        Assert.Multiple(() =>
        {
            Assert.That(clients.Keys, Is.EqualTo(new[] { 7, 23, 38 }), "base + 10 × n° + zone 1 à 3 seulement, de 2001 à 2993");
            Assert.That(alu is { Name: "Atelier Lumière", Pool: "alu", SuggestedCode: "alu", RegistryCode: null, Workspace: "cl-38", CanTakeOver: true }, Is.True);
            Assert.That(alu.Vlans.Select(v => v.State), Is.EqualTo(new[] { ClientVlanState.UpToDate, ClientVlanState.UpToDate, ClientVlanState.Drift }));
            Assert.That(alu.Vlans.Select(v => v.Zone), Is.EqualTo(new[] { "Security", "Front", "Back" }), "noms des zones réglés");
            Assert.That(alu.Machines.Select(m => (m.Name, m.Origin)),
                Is.EqualTo(new[] { ("cl38-db-02", ClientMachineOrigin.Outside), ("cl38-fw-01", ClientMachineOrigin.OpenTofu) }), "hors OpenTofu seulement signalée");
            Assert.That(alu.Drifts, Is.EquivalentTo(new[]
            {
                new ClientDriftDto(ClientDriftKind.VlanRange, "2383", "172.19.38.0/24", "172.19.138.0/24"), new ClientDriftDto(ClientDriftKind.MachineOutside, "cl38-db-02"),
                new ClientDriftDto(ClientDriftKind.MachineMissing, "cl38-app-01")
            }));
            Assert.That(alu.Missing, Is.EqualTo(new[] { ClientMissingPart.Probes }), "sauvegardé par le job du pool, pas de sonde");
            Assert.That(vrd is { Pool: "verdier", RegistryCode: "verdier", Workspace: null, CanTakeOver: false }, Is.True, "pool trouvé par les machines cl07-");
            Assert.That(vrd.Vlans.Select(v => v.State), Is.EqualTo(new[] { ClientVlanState.ProxmoxOnly, ClientVlanState.ProxmoxOnly, ClientVlanState.Missing }));
            Assert.That(vrd.Missing, Is.EqualTo(new[] { ClientMissingPart.BackVlan, ClientMissingPart.Backups, ClientMissingPart.Probes }));
            Assert.That(brn is { Pool: null, Name: "Client 23", CanTakeOver: false }, Is.True, "le pool du labo n'est jamais celui d'un client");
            Assert.That(brn.TakeOverBlocker, Does.Contain("pool"));
            Assert.That(ClientEnvironmentRules.NextFreeCc(clients.Keys), Is.EqualTo(39));
        });
    }

    [Test]
    public void ReadState_WhenRawOrShowJsonState_ShouldKeepOnlyVlansPoolsAndMachines()
    {
        const string raw = """
            {"version":4,"resources":[
              {"mode":"managed","type":"proxmox_virtual_environment_sdn_vnet","name":"net","instances":[{"attributes":{"id":"alusec","tag":2381,"alias":"alu"}}]},
              {"mode":"managed","type":"proxmox_virtual_environment_sdn_subnet","name":"sub","instances":[{"attributes":{"vnet":"alusec","cidr":"172.17.38.0/24"}}]},
              {"mode":"managed","type":"proxmox_virtual_environment_container","name":"db","instances":[{"attributes":{"vm_id":3802,"pool_id":"alu",
                "initialization":[{"hostname":"cl38-db-02","user_account":[{"password":"secret-a-ne-jamais-lire"}]}]}}]},
              {"mode":"data","type":"proxmox_virtual_environment_vm","name":"lu","instances":[{"attributes":{"vm_id":9000}}]}]}
            """;
        const string show = """
            {"values":{"root_module":{"resources":[],"child_modules":[{"resources":[
              {"mode":"managed","type":"proxmox_virtual_environment_vm","values":{"vm_id":"3801","name":"cl38-fw-01","pool_id":"alu"}},
              {"mode":"managed","type":"proxmox_virtual_environment_pool","values":{"pool_id":"alu"}}]}]}}}
            """;
        var first = TerrakubeJson.ReadState("cl-38", raw);
        var second = TerrakubeJson.ReadState("cl-38", show);
        var integration = new IntegrationSettings { Type = IntegrationType.Terrakube, Url = "https://api-terrakube.example.com" };

        Assert.Multiple(() =>
        {
            Assert.That(first.Vnets, Is.EqualTo(new[] { new OpenTofuVnet("alusec", 2381, "alu") }));
            Assert.That(first.Subnets, Is.EqualTo(new[] { new OpenTofuSubnet("alusec", "172.17.38.0/24") }));
            Assert.That(first.Machines, Is.EqualTo(new[] { new OpenTofuMachine(3802, "cl38-db-02", "alu") }), "une donnée lue (« data ») n'est pas une machine");
            Assert.That(second.Machines, Is.EqualTo(new[] { new OpenTofuMachine(3801, "cl38-fw-01", "alu") }), "modules enfants de tofu show -json");
            Assert.That(second.Pools, Is.EqualTo(new[] { "alu" }));
            Assert.That(TerrakubeJson.RunState("noChanges"), Is.EqualTo(OpenTofuRunState.Succeeded));
            Assert.That(TerrakubeClient.StateUrl(integration, "/tfstate/v1/organization/o/workspace/w/state/1.json")?.Host, Is.EqualTo("api-terrakube.example.com"));
            Assert.That(TerrakubeClient.StateUrl(integration, "https://ailleurs.example.com/state.json"), Is.Null, "le jeton ne part jamais vers un autre hôte");
        });
    }
}
