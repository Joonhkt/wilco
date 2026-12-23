using System.Reflection;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using ModelContextProtocol.Server;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Mcp;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>Tool hidden because the API closes its action to tokens: why_hidden says so, with the API's refusal.</summary>
[TestFixture]
public sealed class McpToolVisibilityTests
{
    [Test]
    public void Why_WhenTheActionIsClosedToTokens_ShouldSaySo()
    {
        var mirror = new McpMirrorAttribute(typeof(RightsController), nameof(RightsController.CreateUserAsync));

        var why = McpToolVisibility.WhyHidden("create_user", mirror, [UserRoles.DevOps]);

        Assert.That(why, Does.StartWith("create_user").And.Contain(Messages.Error_ApiToken_NoAccounts));
    }

    /// <summary>Read key of a person who can stop a VM; why_hidden said "the person's role is missing".</summary>
    [Test]
    public void Why_WhenAReadOnlyKeyHidesAWrite_ShouldBlameTheKeyNotThePerson()
    {
        var mirror = new McpMirrorAttribute(typeof(GuestsController), nameof(GuestsController.PowerAsync));

        var why = McpToolVisibility.WhyHidden("stop_guest", mirror, [], ["*:r"]);

        Assert.That(why, Does.Contain(Messages.Mcp_Why_Write).And.Not.Contain("personne"));
    }

    /// <summary>Tightened key that removes a role the person has; otherwise the screen's function, never "Wilco.VmPower".</summary>
    [Test]
    public void Why_WhenANarrowedKeyOrTheOwnerLacksTheRole_ShouldBlameTheKeyOrNameTheScreenFunction()
    {
        var mirror = new McpMirrorAttribute(typeof(GuestsController), nameof(GuestsController.PowerAsync));

        var narrowed = McpToolVisibility.WhyHidden("stop_guest", mirror, [], null, [UserRoles.DevOps]);
        var missing = McpToolVisibility.WhyHidden("stop_guest", mirror, [], null, []);
        // Function held on an object group only: "required on a whole datacenter", not "does not have the function".
        // Computed right: a group is unfolded per object (ScopeType.Vm), never ScopeType.Group.
        var partial = McpToolVisibility.WhyHidden("stop_guest", mirror, [], null, [], [new AccessGrant(Capabilities.VmPower, ScopeType.Vm, "dc1/101", "vm1")]);
        // The tightened key does not carry the function the person has (create_vm, delete_guest): the key is the cause.
        var byKey = McpToolVisibility.WhyHidden("stop_guest", mirror, [], null, [], [], [new AccessGrant(Capabilities.VmPower, ScopeType.Datacenter, "dc1", null)]);
        // Key on a VM group, function given on a datacenter only (create_vm): never "the person does not have the function".
        var createVm = new McpMirrorAttribute(typeof(NewVmController), nameof(NewVmController.CreateAsync));
        IReadOnlyList<AccessGrant> computed = [new(Capabilities.VmPower, ScopeType.Vm, "dc1/101", "vm1"), new(Capabilities.LaboUse, ScopeType.Labo, null, null)];
        var groupOnly = McpToolVisibility.WhyHidden("create_vm", createVm, [], null, [], computed, computed, keyNarrowed: true);
        var notNarrowed = McpToolVisibility.WhyHidden("create_vm", createVm, [], null, [], computed, computed);

        Assert.Multiple(() =>
        {
            Assert.That(groupOnly, Does.Contain("datacenter entier"));
            Assert.That(notNarrowed, Does.Contain("n'a pas la fonction"), "clé sans groupe : la personne en cause");
            Assert.That(narrowed, Does.Contain("resserrée"));
            Assert.That(missing, Does.Contain("fonction").And.Not.Contain("Wilco."));
            Assert.That(partial, Does.Contain("datacenter entier"));
            Assert.That(byKey, Does.Contain("clé, resserrée").And.Not.Contain("n'a pas la fonction"));
        });
    }

    /// <summary>
    ///     Key tightened to a VM group; 63 tools listed but always refused ("… on the whole Labo datacenter").
    ///     For each tool checked by its function: listed ⇔ the call check (FunctionGuard, tool target) lets it through.
    /// </summary>
    [Test]
    public void Visible_WhenAKeyIsNarrowedToAGroupOfVms_ShouldListExactlyTheToolsItCanCall()
    {
        AccessGrant[] grants =
            [new(Capabilities.Infrastructure, ScopeType.Pool, "dc1/acme", null), new(Capabilities.VmPower, ScopeType.Pool, "dc1/acme", null)];
        var access = Substitute.For<IAccessContext>();
        access.Current.Returns(new EffectiveAccessDto { PrincipalId = "u1", Grants = grants });
        var datacenter = TestData.Datacenter();
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetDatacenterAsync("dc1", Arg.Any<CancellationToken>()).Returns(datacenter);
        inventory.FindGuestAsync("dc1", 200, Arg.Any<CancellationToken>()).Returns(new GuestContext(datacenter,
            new GuestSummary { VmId = 200, Name = "web", Node = "pve1", Pool = "acme", DatacenterId = "dc1", DatacenterName = datacenter.Name }));
        var guard = new FunctionGuard(access, inventory, Substitute.For<IAuditService>(), Substitute.For<ICurrentUserAccessor>(),
            Substitute.For<IPbsScope>(), Substitute.For<Wilco.Api.Data.IPbsServerRepository>());
        var tools = McpToolClasses.Infra.SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Select(m => (Name: m.GetCustomAttribute<McpServerToolAttribute>()?.Name, Mirror: m.GetCustomAttribute<McpMirrorAttribute>()))
            .Where(x => x is { Name: not null, Mirror.Function.Check: not (FunctionCheck.Role or FunctionCheck.Pbs or FunctionCheck.InPbs or FunctionCheck.AnyPbs) })
            .ToList();
        string[] roles = [.. tools.SelectMany(x => x.Mirror!.Gates).SelectMany(g => (g.Roles ?? "").Split(',', StringSplitOptions.TrimEntries)).Distinct()];

        var differences = new List<string>();
        var hidden = new List<string>();
        foreach (var (name, mirror) in tools)
        {
            var function = mirror!.Function!;
            var check = InfraMcpGate.CheckOf(function, function.Check == FunctionCheck.Guest ? new McpTarget("dc1", 200) : new McpTarget("dc1"));
            bool passes;
            try
            {
                guard.CheckAsync(check, n => n == "vmId" ? "200" : "dc1", "MCP test", CancellationToken.None, audited: false).GetAwaiter().GetResult();
                passes = true;
            }
            catch (ApiException)
            {
                passes = false;
            }

            var visible = McpToolVisibility.Visible(name!, roles, null, grants);
            if (!visible)
                hidden.Add(name!);
            // why_hidden says the same thing as tools/list (never "visible" for a tool absent from the list).
            if ((McpToolVisibility.Why(name!, roles, null, access: grants) == string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Mcp_Why_Visible, name)) != visible)
                differences.Add($"{name} : listé {visible}, why_hidden contraire");
            if (visible != passes && !mirror.NotByToken)
                differences.Add($"{name} : listé {visible}, appel {passes}");
        }

        Assert.Multiple(() =>
        {
            Assert.That(differences, Is.Empty);
            Assert.That(hidden, Does.Contain("get_backup_storage").And.Contain("get_ceph_log"));
        });
    }
}
