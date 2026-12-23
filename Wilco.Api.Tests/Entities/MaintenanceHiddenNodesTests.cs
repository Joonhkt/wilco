using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Maintenance area: verdict of the test in "Update only", hidden node never named.</summary>
[TestFixture]
[SetCulture("fr-FR")]
public sealed class MaintenanceHiddenNodesTests
{
    // Plan "It passes", test "with warnings": vm-windows "the evacuation will not be complete" although nothing leaves.
    // "Bring back" (check, exit, bring back), same defect: nothing leaves.
    [TestCase(true, MaintenanceOperations.Update)]
    [TestCase(false, MaintenanceOperations.Control | MaintenanceOperations.HaExit | MaintenanceOperations.Return)]
    public void Node_WhenNoVmLeaves_ShouldNotListVmsAndAgreeWithThePlan(bool inPlace, MaintenanceOperations operations)
    {
        var preview = new MaintenancePreviewDto
        {
            Datacenter = new DatacenterRef("dc", "Labo", DatacenterProtection.Test), Node = "pve-demo2", UpdateInPlace = inPlace,
            Operations = operations,
            Checks = [new MaintenanceCheckDto { Code = "updates", Label = "Mises à jour en attente", Status = MaintenanceCheckStatus.Info, Message = "Paquets en attente : 1." }],
            Guests = [new MaintenanceGuestDto { VmId = 104, Name = "vm-windows", Status = "running", Blocker = MaintenanceBlocker.Placement }]
        };

        var result = ClusterSimulationRules.Node("pve-demo2", armed: true, null, preview, shutdownAll: false, nodeGoesDown: false);

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(MaintenanceCheckStatus.Ok));
            Assert.That(result.Lines.Select(l => l.Label), Does.Not.Contain("vm-windows (104)"));
        });
    }

    // Member node, "pve-demo3: KVM unavailable" in the reason of its VM; the other reasons remain.
    [Test]
    public void WithoutNodes_WhenAReasonNamesAHiddenNode_ShouldDropOnlyThatPart()
    {
        const string reason = "pve-demo3 : KVM indisponible : aucune VM ne peut y démarrer ; 8 Go ne tiennent pas sur pve-demo1 (libre : 2,8 Go)";

        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceProjection.WithoutNodes(reason, ["pve-demo3"]), Is.EqualTo("8 Go ne tiennent pas sur pve-demo1 (libre : 2,8 Go)"));
            Assert.That(MaintenanceProjection.WithoutNodes(reason, []), Is.EqualTo(reason), "datacenter entier : inchangé");
        });

        // The evacuation record (checks, test, MCP) is masked at the source; a reason reduced to nothing becomes null.
        var evacuation = new ToolPreviewDto
        {
            Tool = "evacuate", Datacenter = new DatacenterRef("dc", "Labo", DatacenterProtection.Test),
            Items = [new ToolItemDto { VmId = 1, Name = "a", Reason = reason }, new ToolItemDto { VmId = 2, Name = "b", Reason = "pve-demo3 : KVM indisponible" }]
        };
        var masked = MaintenanceProjection.Evacuation(evacuation, new NodeMaintenanceLimit { Excluded = ["pve-demo3"] })!;
        Assert.That(masked.Items.Select(i => i.Reason), Is.EqualTo(new[] { "8 Go ne tiennent pas sur pve-demo1 (libre : 2,8 Go)", null }));
    }

    // "Evacuate" timeline of a member node, "0 VM, 1 stays" while the plan migrates its 2 hidden VMs.
    [Test]
    public void EvacuateStep_WhenHiddenVmsMove_ShouldCountThemLikeThePlan()
    {
        var preview = new MaintenancePreviewDto
        {
            Datacenter = new DatacenterRef("dc", "Labo", DatacenterProtection.Test), Node = "pve-demo2",
            Guests =
            [
                new MaintenanceGuestDto { VmId = 104, Name = "vm-windows", Status = "running" },
                new MaintenanceGuestDto { VmId = 105, Name = "autre-a", Status = "running", Migratable = true },
                new MaintenanceGuestDto { VmId = 106, Name = "autre-b", Status = "running", Migratable = true }
            ]
        };
        var limit = new NodeMaintenanceLimit { Mask = GuestMask.Of([(105, "autre-a"), (106, "autre-b")]) };

        var sub = MaintenanceWizardStepRules.StepSub(MaintenanceOperations.Evacuate, MaintenanceProjection.Preview(preview, limit), MaintenanceOperations.Evacuate,
            MaintenanceRebootMode.IfRequired);

        Assert.That(sub, Is.EqualTo("2 VM, 1 reste"));
    }

    // Member node: neither the Proxmox token account nor another node's address in the preview; the whole datacenter: unchanged.
    [Test]
    public void Preview_WhenTheReaderIsLimited_ShouldNotShowTheTokenAccountNorAnotherNodeAddress()
    {
        const string account = "svc-api@pam!app";
        var preview = new MaintenancePreviewDto
        {
            Datacenter = new DatacenterRef("dc", "Labo", DatacenterProtection.Test), Node = "pve-demo2",
            UpdateModes = [new MaintenanceUpdateModeDto { Mode = MaintenanceUpdateMode.Console, Description = $"Console réservée à root@pam : le jeton {account} ne peut pas." }],
            EntryDoor = new EntryDoorWarningDto("pve-demo2 est le nœud d'entrée : passe par un autre nœud.", "https://192.0.2.9:8006")
        };
        var limit = new NodeMaintenanceLimit { Excluded = ["pve-demo3"] };

        var limited = MaintenanceProjection.Preview(preview, limit, account);
        var whole = MaintenanceProjection.Preview(preview, null, account);

        Assert.Multiple(() =>
        {
            Assert.That(limited.UpdateModes[0].Description, Does.Not.Contain(account).And.Not.Contain("svc-api").And.Contain("root@pam"));
            Assert.That(limited.EntryDoor!.SuggestedUrl, Is.Null);
            Assert.That(whole, Is.EqualTo(preview), "datacenter entier : inchangé");
        });
    }

    // The labels of the preview read by MCP are all in Messages ("entry door", "node online" must not come out in English).
    [Test]
    public void PreviewDto_ShouldHaveAFrenchLabelForEveryReadProperty()
    {
        var seen = new HashSet<Type>();
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        void Walk(Type type)
        {
            var plain = Nullable.GetUnderlyingType(type) ?? type;
            if (plain.IsGenericType && plain.GetGenericArguments() is [var item])
                plain = item;
            if (plain.IsPrimitive || plain.IsEnum || plain == typeof(string) || plain == typeof(decimal) || plain.Namespace?.StartsWith("System", StringComparison.Ordinal) == true || !seen.Add(plain))
                return;
            foreach (var property in plain.GetProperties())
            {
                if (InfraMcpRules.PropertyLabel(property.Name) is null)
                    missing.Add(property.Name);
                Walk(property.PropertyType);
            }
        }

        Walk(typeof(MaintenancePreviewDto));

        Assert.That(missing, Is.Empty, "propriétés sans « Mcp_Prop_<Nom> » : " + string.Join(", ", missing));
    }
}
