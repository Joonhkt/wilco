using System.Text.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ClientDeployPlannerTests
{
    private const string Rules = """
        {"vmid_base":5000,"vmid_step":10,"vm_name":"{code}-{role}-01","roles":["app","db"],"pool":"{code}","vlan_base":200,
         "template_app":"tpl-win2022-app","template_db":"tpl-debian12-mariadb","storage":"ceph-vm","datacenter":"Metz"}
        """;

    private static readonly DatacenterRef _Metz = new("metz", "Metz", DatacenterProtection.Production);

    private static readonly ClientOperationParameter[] _Parameters =
    [
        new() { Name = "client_code", Label = "Code" }, new() { Name = "app_version", Label = "Version", Required = true },
        new() { Name = "taille", Label = "Taille", Type = ClientParameterType.Choice, Choices = [new ClientParameterChoice { Label = "M", Value = "M" }] },
        new() { Name = "jeton", Label = "Jeton", Type = ClientParameterType.Secret }
    ];

    private static ClientDeployRules ParsedRules() => ClientDeployPlanner.Parse(Rules).Rules!;

    private static SemaphoreEnvironmentDto Environment(string name, int vlan) => new() { Id = vlan, Name = name, ExtraVarsJson = $"{{\"vlan\":{vlan}}}" };

    private static ClientDeployInventory Inventory(IEnumerable<(int, string)>? guests = null, IEnumerable<string>? pools = null, IEnumerable<ClientDto>? registry = null,
        IEnumerable<SemaphoreEnvironmentDto>? environments = null) =>
        new([.. guests ?? []], [.. pools ?? []], [.. registry ?? []], [.. environments ?? []]);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Plan_WhenSlotIsFree_ShouldWriteTheClientEnvironmentVariablesWithoutSecrets", Plan_WhenSlotIsFree_ShouldWriteTheClientEnvironmentVariablesWithoutSecrets),
            ("Parse_WhenARuleIsMissingOrWrong_ShouldSayWhich", Parse_WhenARuleIsMissingOrWrong_ShouldSayWhich),
            ("Plan_WhenSlotsAreTaken_ShouldTakeTheFirstFreeSlotAndItsVlan", Plan_WhenSlotsAreTaken_ShouldTakeTheFirstFreeSlotAndItsVlan),
            ("Plan_WhenClientAlreadyExists_ShouldListEveryCollision", Plan_WhenClientAlreadyExists_ShouldListEveryCollision),
            ("Plan_WhenAnotherEnvironmentReservesTheVmIds_ShouldSkipTheirSlot", Plan_WhenAnotherEnvironmentReservesTheVmIds_ShouldSkipTheirSlot),
            ("Parse_WhenRulesAreComplete_ShouldReadNumberingNamesAndTemplates", Parse_WhenRulesAreComplete_ShouldReadNumberingNamesAndTemplates),
            ("Plan_WhenVlansRunPastTheLastPossibleOne_ShouldNeverPlanAnInvalidVlan", Plan_WhenVlansRunPastTheLastPossibleOne_ShouldNeverPlanAnInvalidVlan),
            ("Plan_WhenNoSlotIsFree_ShouldSayIt", Plan_WhenNoSlotIsFree_ShouldSayIt),
            ("Plan_WhenTheNextVmIdsPassTheProxmoxMaximum_ShouldSayIt", Plan_WhenTheNextVmIdsPassTheProxmoxMaximum_ShouldSayIt),
            ("ReservedVmIds_WhenTheTargetEnvironmentIsListed_ShouldIgnoreItsOwnVms", ReservedVmIds_WhenTheTargetEnvironmentIsListed_ShouldIgnoreItsOwnVms),
            ("TakenVmIds_WhenAMachineOutsideThePoolHasTheNumber_ShouldListIt", TakenVmIds_WhenAMachineOutsideThePoolHasTheNumber_ShouldListIt),
            ("Expand_WhenPatternHasCodeAndRole_ShouldReplaceBoth", Expand_WhenPatternHasCodeAndRole_ShouldReplaceBoth));

        void Plan_WhenSlotIsFree_ShouldWriteTheClientEnvironmentVariablesWithoutSecrets()
        {
            var plan = ClientDeployPlanner.Plan(ParsedRules(), "gamma", "Gamma Conseil", _Metz, Inventory(), _Parameters,
                new Dictionary<string, string?> { ["app_version"] = "1.3.0", ["taille"] = "M", ["jeton"] = "s3cret" }, validated: true);
            using var json = JsonDocument.Parse(plan.VariablesJson);
            var root = json.RootElement;

            Assert.Multiple(() =>
            {
                Assert.That(plan.Vms.Select(v => v.VmId), Is.EqualTo(new[] { 5000, 5001 }));
                Assert.That(plan.Vlan, Is.EqualTo(200));
                Assert.That(root.GetProperty("client_code").GetString(), Is.EqualTo("gamma"));
                Assert.That(root.GetProperty("client_name").GetString(), Is.EqualTo("Gamma Conseil"));
                Assert.That(root.GetProperty("app_version").GetString(), Is.EqualTo("1.3.0"));
                Assert.That(root.GetProperty("pool").GetString(), Is.EqualTo("gamma"));
                Assert.That(root.GetProperty("vlan").GetInt32(), Is.EqualTo(200));
                Assert.That(root.GetProperty("vms")[1].GetProperty("name").GetString(), Is.EqualTo("gamma-db-01"));
                Assert.That(root.GetProperty("datacenter").GetString(), Is.EqualTo("Metz"));
                Assert.That(root.TryGetProperty("jeton", out _), Is.False, "un secret ne va jamais dans l'environnement");
                Assert.That(plan.VariablesJson, Does.Contain("\n"), "mis en forme pour l'affichage");
            });
        }

        void Parse_WhenARuleIsMissingOrWrong_ShouldSayWhich()
        {
            var fautes = new List<string>();
            foreach (var (json, expected) in Parse_WhenARuleIsMissingOrWrong_ShouldSayWhichCases)
            {
                try { Check(json, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({json}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string json, string expected)
            {
                var (rules, problems) = ClientDeployPlanner.Parse(json);

                Assert.Multiple(() =>
                {
                    Assert.That(rules, Is.Null);
                    Assert.That(string.Join(" ", problems), Does.Contain(expected));
                });
            }
        }

        // ------------------------------------------------------------------------------------------- Computed values
        void Plan_WhenSlotsAreTaken_ShouldTakeTheFirstFreeSlotAndItsVlan()
        {
            var inventory = Inventory(guests: [(5000, "acme-app-01"), (5001, "acme-db-01"), (5010, "boreal-app-01"), (5030, "x")],
                environments: [Environment("acme", 200), Environment("boreal", 201), Environment("citadel", 202)]);

            var plan = ClientDeployPlanner.Plan(ParsedRules(), " gamma ", "Gamma Conseil", _Metz, inventory, _Parameters,
                new Dictionary<string, string?> { ["app_version"] = "1.3.0", ["taille"] = "M", ["jeton"] = "s3cret" }, validated: false);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Collisions, Is.Empty);
                Assert.That(plan.Slot, Is.EqualTo(4), "rang 0, 1 et 3 : VMID pris ; rang 2 : VLAN 202 donné à citadel");
                Assert.That(plan.Vms, Is.EqualTo(new[]
                {
                    new ClientDeployVmDto("app", 5040, "gamma-app-01", "tpl-win2022-app"), new ClientDeployVmDto("db", 5041, "gamma-db-01", "tpl-debian12-mariadb")
                }));
                Assert.That(plan.Vlan, Is.EqualTo(204));
                Assert.That(plan is { Code: "gamma", Pool: "gamma", RulesValidated: false }, Is.True);
            });
        }

        // ------------------------------------------------------------------------------------------- Collisions
        void Plan_WhenClientAlreadyExists_ShouldListEveryCollision()
        {
            var inventory = Inventory(guests: [(5000, "x"), (5001, "y"), (5100, "ACME-APP-01")], pools: ["Acme"],
                registry: [new ClientDto { Code = "acme", Name = "ACME Industrie", DatacenterId = "metz", Pool = "acme" }], environments: [Environment("ACME", 200)]);

            var plan = ClientDeployPlanner.Plan(ParsedRules(), "acme", "ACME bis", _Metz, inventory, _Parameters, new Dictionary<string, string?>(), validated: true);

            Assert.Multiple(() =>
            {
                Assert.That(plan.CanDeploy, Is.False);
                Assert.That(plan.Collisions.Select(c => c.Kind), Is.EquivalentTo(new[]
                {
                    ClientCollisionKind.Code, ClientCollisionKind.Pool, ClientCollisionKind.VmName, ClientCollisionKind.Environment
                }), "sans tenir compte de la casse ; le VLAN 200 de l'environnement du même nom ne compte pas");
                Assert.That(plan.Collisions.Single(c => c.Kind == ClientCollisionKind.VmName).Message, Does.Contain("VM 5100"));
                Assert.That(plan.Collisions.Single(c => c.Kind == ClientCollisionKind.Code).Message, Does.Contain("ACME Industrie"));
            });
        }

        void Plan_WhenAnotherEnvironmentReservesTheVmIds_ShouldSkipTheirSlot()
        {
            var noVlan = ClientDeployPlanner.Parse("""{"vmid_base":5000,"vmid_step":10,"vm_name":"{code}-{role}-01","roles":["app","db"]}""").Rules!;
            var reserved = new SemaphoreEnvironmentDto
            {
                Id = 7, Name = "acme", ExtraVarsJson = """{"vms":[{"vmid":5000,"name":"acme-app-01"},{"vmid":5001,"name":"acme-db-01"}]}"""
            };

            var plan = ClientDeployPlanner.Plan(noVlan, "boreal", "Boreal", _Metz, Inventory(environments: [reserved]), _Parameters,
                new Dictionary<string, string?> { ["app_version"] = "1.3.0" }, validated: true);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Slot, Is.EqualTo(1));
                Assert.That(plan.Vms.Select(v => v.VmId), Is.EqualTo(new[] { 5010, 5011 }));
            });
        }

        // ------------------------------------------------------------------------------------------- Rules
        void Parse_WhenRulesAreComplete_ShouldReadNumberingNamesAndTemplates()
        {
            var (rules, problems) = ClientDeployPlanner.Parse(Rules);

            Assert.Multiple(() =>
            {
                Assert.That(problems, Is.Empty);
                Assert.That(rules is { VmIdBase: 5000, VmIdStep: 10, VmNamePattern: "{code}-{role}-01", PoolPattern: "{code}", VlanBase: 200, Storage: "ceph-vm", Datacenter: "Metz" },
                    Is.True);
                Assert.That(rules!.Roles, Is.EqualTo(new[] { "app", "db" }));
                Assert.That(rules.Templates["db"], Is.EqualTo("tpl-debian12-mariadb"));
            });
        }

        void Plan_WhenVlansRunPastTheLastPossibleOne_ShouldNeverPlanAnInvalidVlan()
        {
            var rules = ParsedRules() with { VlanBase = ClientDeployPlanner.MaxVlan };
            var taken = Inventory(environments: [Environment("autre", ClientDeployPlanner.MaxVlan)]);

            var plan = ClientDeployPlanner.Plan(rules, "gamma", "Gamma", _Metz, taken, _Parameters, new Dictionary<string, string?>(), validated: true);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Collisions.Select(c => c.Kind), Is.EqualTo(new[] { ClientCollisionKind.Vlan }));
                Assert.That(plan.Vlan is null or <= ClientDeployPlanner.MaxVlan, Is.True);
            });
        }

        void Plan_WhenNoSlotIsFree_ShouldSayIt()
        {
            var rules = ParsedRules() with { VmIdBase = 100, VmIdStep = 2 };
            var guests = Enumerable.Range(100, ClientDeployPlanner.MaxSlots * 2).Select(id => (id, $"vm-{id}"));

            var plan = ClientDeployPlanner.Plan(rules, "gamma", "Gamma", _Metz, Inventory(guests: guests), _Parameters, new Dictionary<string, string?>(), validated: true);

            Assert.That(plan.Collisions.Select(c => c.Kind), Is.EqualTo(new[] { ClientCollisionKind.NoSlot }));
        }

        void Plan_WhenTheNextVmIdsPassTheProxmoxMaximum_ShouldSayIt()
        {
            var rules = ParsedRules() with { VmIdBase = 999_999_990, VmIdStep = 10 };
            var guests = new[] { (999_999_990, "vm-a"), (999_999_991, "vm-b") };

            var plan = ClientDeployPlanner.Plan(rules, "gamma", "Gamma", _Metz, Inventory(guests: guests), _Parameters, new Dictionary<string, string?>(), validated: true);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Collisions.Select(c => c.Kind), Is.EqualTo(new[] { ClientCollisionKind.VmId }));
                Assert.That(plan.Collisions.Single().Message, Does.Contain(ClientDeployPlanner.MaxVmId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                Assert.That(plan.Vms.Select(v => v.VmId), Has.All.LessThanOrEqualTo(ClientDeployPlanner.MaxVmId));
            });
        }

        void TakenVmIds_WhenAMachineOutsideThePoolHasTheNumber_ShouldListIt()
        {
            static GuestSummary Guest(int id, string? pool) => new() { DatacenterId = "dc", DatacenterName = "dc", VmId = id, Name = $"vm-{id}", Node = "n", Status = "running", Pool = pool };
            static SemaphoreEnvironmentDto Kept(string vars) => new() { Id = 1, Name = "acme", ExtraVarsJson = vars };
            GuestSummary[] guests = [Guest(2100, "ACME"), Guest(2101, "other"), Guest(2102, null), Guest(2110, null)];
            Assert.Multiple(() =>
            {
                Assert.That(ClientDeployPlanner.TakenVmIds(Kept("""{"vms":[{"vmid":2100},{"vmid":2101},{"vmid":2102},{"vmid":2103}]}"""), "acme", guests), Is.EqualTo(new[] { 2101, 2102 }));
                Assert.That(ClientDeployPlanner.TakenVmIds(Kept("{}"), "acme", guests), Is.Empty);
                Assert.That(() => ClientDeployPlanner.TakenVmIds(Kept("[1"), "acme", guests), Throws.InstanceOf<System.Text.Json.JsonException>());
            });
        }

        void ReservedVmIds_WhenTheTargetEnvironmentIsListed_ShouldIgnoreItsOwnVms()
        {
            var own = new SemaphoreEnvironmentDto { Id = 1, Name = "Acme", ExtraVarsJson = """{"vms":[{"vmid":5000}]}""" };
            var other = new SemaphoreEnvironmentDto { Id = 2, Name = "boreal", ExtraVarsJson = """{"vms":[{"vmid":5010},{"vmid":"5011"},{"name":"x"}]}""" };
            var broken = new SemaphoreEnvironmentDto { Id = 3, Name = "bad", ExtraVarsJson = "pas du json" };

            Assert.That(ClientDeployPlanner.ReservedVmIds([own, other, broken], "acme"), Is.EquivalentTo(new[] { 5010, 5011 }));
        }

        void Expand_WhenPatternHasCodeAndRole_ShouldReplaceBoth() =>
            Assert.That(ClientDeployPlanner.Expand("{code}-{role}-01", "gamma", "db"), Is.EqualTo("gamma-db-01"));
    }

    private static readonly (string json, string expected)[] Parse_WhenARuleIsMissingOrWrong_ShouldSayWhichCases =
    [
        ("""{"vmid_step":10,"vm_name":"{code}-{role}","roles":["app"]}""", "vmid_base"),
        ("""{"vmid_base":5000,"vmid_step":10,"vm_name":"vm-{role}","roles":["app"]}""", "vm_name"),
        ("""{"vmid_base":5000,"vmid_step":10,"vm_name":"{code}-{role}","roles":[]}""", "roles"),
        ("""{"vmid_base":5000,"vmid_step":1,"vm_name":"{code}-{role}","roles":["app","db"]}""", "chevaucheraient"),
        ("""{"vmid_base":"5000","vmid_step":"10","vm_name":"{code}-{role}","roles":["app"],"pool":"clients"}""", "pool"),
        ("pas du JSON", "illisibles"),
        ("""{"vmid_base":999999999,"vmid_step":10,"vm_name":"{code}-{role}","roles":["app","db"]}""", "vmid_base"),
    ];
}
