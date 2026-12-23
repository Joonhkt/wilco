using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ClientDeployViewTests
{
    private static readonly ClientDeployVmDto _App = new("app", 5040, "gamma-app-01", "tpl-win2022-app");
    private static readonly ClientDeployVmDto _Db = new("db", 5041, "gamma-db-01", "tpl-debian12-mariadb");

    private static ClientDeployPlanDto Plan(params ClientCollisionDto[] collisions) =>
        new() { Code = "gamma", Name = "Gamma Conseil", Pool = "gamma", Vlan = 204, Slot = 4, Vms = [_App, _Db], Collisions = collisions };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Blocks_WhenCollisionsAreFound_ShouldAttachEachToItsBlock", Blocks_WhenCollisionsAreFound_ShouldAttachEachToItsBlock),
            ("UsesTiles_WhenChoiceListIsShort_ShouldBeTrue", UsesTiles_WhenChoiceListIsShort_ShouldBeTrue),
            ("Tile_WhenValueIsLong_ShouldShowTheLabel", Tile_WhenValueIsLong_ShouldShowTheLabel),
            ("Tooltip_WhenBlockIsFreeOrTaken_ShouldSayFreeOrTheCollisions", Tooltip_WhenBlockIsFreeOrTaken_ShouldSayFreeOrTheCollisions),
            ("Plan_WhenVmIdOrNameIsTaken_ShouldNameTheVmInTheCollision", Plan_WhenVmIdOrNameIsTaken_ShouldNameTheVmInTheCollision),
            ("Unplaced_WhenNoSlotOrUnknownVm_ShouldKeepThemForUnderThePlan", Unplaced_WhenNoSlotOrUnknownVm_ShouldKeepThemForUnderThePlan),
            ("Tile_WhenValueIsShortAndLabelHasDetails_ShouldShowValueAndDetails", Tile_WhenValueIsShortAndLabelHasDetails_ShouldShowValueAndDetails),
            ("""CollisionCount_WhenCountIsGiven_ShouldAgreeInNumber (0, "0 collision")""", () => CollisionCount_WhenCountIsGiven_ShouldAgreeInNumber(0, "0 collision")),
            ("""CollisionCount_WhenCountIsGiven_ShouldAgreeInNumber (1, "1 collision")""", () => CollisionCount_WhenCountIsGiven_ShouldAgreeInNumber(1, "1 collision")),
            ("""CollisionCount_WhenCountIsGiven_ShouldAgreeInNumber (3, "3 collisions")""", () => CollisionCount_WhenCountIsGiven_ShouldAgreeInNumber(3, "3 collisions")),
            ("""RoleIcon_WhenRoleAndTemplateAreGiven_ShouldPickTheIcon ("app", "tpl-win2022-app", "bi-windows")""", () => RoleIcon_WhenRoleAndTemplateAreGiven_ShouldPickTheIcon("app", "tpl-win2022-app", "bi-windows")),
            ("""RoleIcon_WhenRoleAndTemplateAreGiven_ShouldPickTheIcon ("db", "tpl-debian12-mariadb", "bi-database-fill")""", () => RoleIcon_WhenRoleAndTemplateAreGiven_ShouldPickTheIcon("db", "tpl-debian12-mariadb", "bi-database-fill")),
            ("""RoleIcon_WhenRoleAndTemplateAreGiven_ShouldPickTheIcon ("app", "tpl-windows", "bi-windows")""", () => RoleIcon_WhenRoleAndTemplateAreGiven_ShouldPickTheIcon("app", "tpl-windows", "bi-windows")),
            ("""RoleIcon_WhenRoleAndTemplateAreGiven_ShouldPickTheIcon ("web", null, "bi-hdd-rack-fill")""", () => RoleIcon_WhenRoleAndTemplateAreGiven_ShouldPickTheIcon("web", null, "bi-hdd-rack-fill")));

        void Blocks_WhenCollisionsAreFound_ShouldAttachEachToItsBlock()
        {
            var plan = Plan(
                new ClientCollisionDto(ClientCollisionKind.Pool, "pool pris"),
                new ClientCollisionDto(ClientCollisionKind.VmId, "VMID 5041 pris", "gamma-db-01"),
                new ClientCollisionDto(ClientCollisionKind.VmName, "nom pris", "GAMMA-DB-01"),
                new ClientCollisionDto(ClientCollisionKind.Environment, "environnement pris"),
                new ClientCollisionDto(ClientCollisionKind.Code, "code pris"),
                new ClientCollisionDto(ClientCollisionKind.Vlan, "VLAN pris"));

            Assert.Multiple(() =>
            {
                Assert.That(ClientDeployView.Pool(plan).Single().Message, Is.EqualTo("pool pris"));
                Assert.That(ClientDeployView.Vlan(plan).Single().Message, Is.EqualTo("VLAN pris"));
                Assert.That(ClientDeployView.Environment(plan).Single().Message, Is.EqualTo("environnement pris"));
                Assert.That(ClientDeployView.Registry(plan).Single().Message, Is.EqualTo("code pris"));
                Assert.That(ClientDeployView.Vm(plan, _App), Is.Empty);
                Assert.That(ClientDeployView.Vm(plan, _Db).Select(c => c.Message), Is.EqualTo(new[] { "VMID 5041 pris", "nom pris" }));
                Assert.That(ClientDeployView.Unplaced(plan), Is.Empty);
            });
        }

        void UsesTiles_WhenChoiceListIsShort_ShouldBeTrue()
        {
            ClientParameterChoice[] three = [new() { Value = "S" }, new() { Value = "M" }, new() { Value = "L" }];

            Assert.Multiple(() =>
            {
                Assert.That(ClientDeployView.UsesTiles(new ClientOperationParameter { Type = ClientParameterType.Choice, Choices = three }), Is.True);
                Assert.That(ClientDeployView.UsesTiles(new ClientOperationParameter { Type = ClientParameterType.Choice, Choices = [.. three, .. three] }), Is.False);
                Assert.That(ClientDeployView.UsesTiles(new ClientOperationParameter { Type = ClientParameterType.Text }), Is.False);
            });
        }

        void Tile_WhenValueIsLong_ShouldShowTheLabel()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientDeployView.Tile(new ClientParameterChoice { Label = "Oui", Value = "oui" }), Is.EqualTo(new ClientChoiceTile("Oui", null, "Oui")));
                Assert.That(ClientDeployView.Tile(new ClientParameterChoice { Label = "Standard", Value = "standard" }),
                    Is.EqualTo(new ClientChoiceTile("Standard", null, "Standard")));
            });
        }

        void Tooltip_WhenBlockIsFreeOrTaken_ShouldSayFreeOrTheCollisions()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientDeployView.Tooltip([], "Pool libre"), Is.EqualTo("Pool libre"));
                Assert.That(ClientDeployView.Tooltip([new ClientCollisionDto(ClientCollisionKind.Pool, "Pris.")], "Pool libre"), Is.EqualTo("Pris."));
            });
        }

        void Plan_WhenVmIdOrNameIsTaken_ShouldNameTheVmInTheCollision()
        {
            var rules = ClientDeployPlanner.Parse("""{"vmid_base":5000,"vmid_step":10,"vm_name":"{code}-{role}-01","roles":["app","db"]}""").Rules!;
            var inventory = new ClientDeployInventory([(5100, "gamma-db-01")], [], [], []);

            var plan = ClientDeployPlanner.Plan(rules, "gamma", "Gamma", null, inventory, [], new Dictionary<string, string?>(), validated: true);

            Assert.That(plan.Collisions.Single(c => c.Kind == ClientCollisionKind.VmName).Subject, Is.EqualTo("gamma-db-01"));
        }

        void Unplaced_WhenNoSlotOrUnknownVm_ShouldKeepThemForUnderThePlan()
        {
            var plan = Plan(new ClientCollisionDto(ClientCollisionKind.NoSlot, "plus de tranche"), new ClientCollisionDto(ClientCollisionKind.VmId, "ancien", null));

            Assert.That(ClientDeployView.Unplaced(plan).Select(c => c.Message), Is.EqualTo(new[] { "plus de tranche", "ancien" }));
        }

        void Tile_WhenValueIsShortAndLabelHasDetails_ShouldShowValueAndDetails()
        {
            var tile = ClientDeployView.Tile(new ClientParameterChoice { Label = "Moyenne (6 vCPU, 16 Go)", Value = "M" });

            Assert.That(tile, Is.EqualTo(new ClientChoiceTile("M", "6 vCPU, 16 Go", "Moyenne (6 vCPU, 16 Go)")));
        }

        void CollisionCount_WhenCountIsGiven_ShouldAgreeInNumber(int count, string expected) =>
            Assert.That(ClientDeployView.CollisionCount(count), Is.EqualTo(expected));

        void RoleIcon_WhenRoleAndTemplateAreGiven_ShouldPickTheIcon(string role, string? template, string expected) =>
            Assert.That(ClientDeployView.RoleIcon(role, template), Is.EqualTo(expected));
    }
}
