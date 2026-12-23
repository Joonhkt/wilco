using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Check rights" of a PVE token: doable functions, hidden paths, fix commands.</summary>
[TestFixture]
public sealed class PveTokenRightsTests
{
    /// <summary>A token identifier outside the safe format never gives a pveum command to paste.</summary>
    [Test]
    public void RoleCommands_WhenTheTokenIdIsUnsafe_ShouldGiveOnlyAComment()
    {
        var commands = PveTokenRights.RoleCommands("x';reboot;'@pve!wilco", null);

        Assert.Multiple(() =>
        {
            Assert.That(commands, Has.Count.EqualTo(1));
            Assert.That(commands[0], Does.StartWith("# ").And.Not.Contain("reboot"));
            Assert.That(PveTokenRights.RoleCommands("wilco@pve!app", null), Has.Count.EqualTo(3));
        });
    }

    private const string Token = "wilco@pve!wilco";
    private static readonly DateTimeOffset _At = new(2026, 10, 25, 22, 51, 0, TimeSpan.Zero);
    private static readonly string[] _Nodes = ["pve-node-01", "pve-node-02", "pve-node-03", "pve-node-04"];
    private static readonly string[] _Storages = ["local", "ceph"];

    private static IReadOnlySet<string> Set(params string[] privileges) => privileges.ToHashSet(StringComparer.Ordinal);
    private static IReadOnlySet<string> All => Set([.. PveTokenRights.RolePrivileges]);
    private static IReadOnlySet<string> AllBut(params string[] removed) => Set([.. PveTokenRights.RolePrivileges.Except(removed)]);

    private static PveTokenRights.Input Input(Dictionary<string, IReadOnlySet<string>> token, Dictionary<string, IReadOnlySet<string>>? user = null,
        IReadOnlyList<PveAclEntry>? acl = null, string[]? nodes = null) =>
        new(Token, token, user, acl, nodes ?? _Nodes, _Storages);

    /// <summary>A role on each /nodes/&lt;node&gt; only leaves Sys.Modify, Sys.PowerMgmt.</summary>
    private static Dictionary<string, IReadOnlySet<string>> HouseCase() => new(StringComparer.Ordinal)
    {
        ["/"] = All,
        ["/nodes/pve-node-01"] = Set("Sys.Modify", "Sys.PowerMgmt"),
        ["/nodes/pve-node-02"] = Set("Sys.Modify", "Sys.PowerMgmt"),
        ["/nodes/pve-node-03"] = Set("Sys.Modify", "Sys.PowerMgmt"),
        ["/nodes/pve-node-04"] = Set("Sys.Modify", "Sys.PowerMgmt")
    };

    [Test]
    public void RolePrivileges_WhenRead_ShouldHoldTheThirtyFivePrivilegesOfTheGuide()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PveTokenRights.RolePrivileges, Has.Count.EqualTo(35));
            Assert.That(PveTokenRights.RolePrivileges, Is.Unique);
            Assert.That(PveTokenRights.RolePrivileges, Is.SupersetOf(new[] { "VM.Clone", "SDN.Allocate", "Pool.Allocate" }));
            Assert.That(PveTokenRights.Catalog, Has.Count.EqualTo(21));
            Assert.That(PveTokenRights.Catalog.SelectMany(f => f.Needs).Select(n => n.Privilege).Distinct(), Is.SubsetOf(PveTokenRights.RolePrivileges),
                "chaque privilège d'une fonction est dans le rôle");
        });
    }

    [Test]
    public void CommandRole_WhenTheAclNamesTheTokenRole_ShouldNameItAndNeverGuessAnother()
    {
        PveAclEntry[] acl = [new("/", "user", "wilco@pve", "Wilco-2"), new("/", "user", "autre@pve", "Wilco")];

        Assert.That(PveTokenRights.CommandRole(acl, "wilco@pve!app"), Is.EqualTo("Wilco-2"), "rôle du jeton lu dans l'ACL");
        Assert.That(PveTokenRights.CommandRole(null, "wilco@pve!app"), Is.EqualTo(PveTokenRights.UnknownRole), "ACL illisible : pas de « Wilco » deviné");
        Assert.That(PveTokenRights.CommandRole(acl, "absent@pve!app"), Is.EqualTo(PveTokenRights.UnknownRole), "jeton muet dans l'ACL");
    }

    // "New VM" refused for lack of rights, token holding only a built-in role: never
    // "pveum role modify <role>" (built-in role cannot be modified), the command creates the wilco role and grants it, like "Check rights".
    [Test]
    public void MissingRightsCommand_WhenTheTokenHoldsOnlyABuiltInRole_ShouldCreateTheWilcoRoleInstead()
    {
        PveAclEntry[] builtIn = [new("/", "user", "wilco@pve", "PVEAuditor")];
        PveAclEntry[] own = [new("/", "user", "wilco@pve", "Wilco-2")];

        var created = PveTokenRights.MissingRightsCommand(builtIn, "wilco@pve!app", "VM.Allocate");
        var modified = PveTokenRights.MissingRightsCommand(own, "wilco@pve!app", "VM.Allocate");

        Assert.Multiple(() =>
        {
            Assert.That(created, Does.Not.Contain("role modify"));
            Assert.That(created, Does.StartWith("pveum role add " + TokenCommands.PveRole + " "));
            Assert.That(created, Does.Contain("--tokens 'wilco@pve!app' --roles " + TokenCommands.PveRole));
            Assert.That(modified, Is.EqualTo("pveum role modify Wilco-2 --privs \"VM.Allocate\" --append 1"), "rôle à nous : seulement les privilèges manquants");
            Assert.That(PveTokenRights.MissingRightsCommand(null, "wilco@pve!app", "VM.Allocate"), Does.Contain(PveTokenRights.UnknownRole), "ACL illisible");
        });
    }

    // A built-in Proxmox role (PVEAuditor of the "Read-only" token, Administrator…) cannot be modified, and widening it
    // would give its privileges to everyone who holds it: never targeted, the wilco role is offered alongside.
    [TestCase("PVEAuditor")]
    [TestCase("Administrator")]
    [TestCase("PVEVMAdmin")]
    public void Evaluate_WhenTheTokenRoleIsBuiltIn_ShouldNeverProposeToModifyIt(string builtIn)
    {
        var input = Input(new Dictionary<string, IReadOnlySet<string>> { ["/"] = Set("Datastore.Audit", "Pool.Audit", "Sys.Audit", "VM.Audit") },
            acl: [new PveAclEntry("/", "user", TokenCommands.UserOf(Token), builtIn)]);

        var rights = PveTokenRights.Evaluate(input, _At);

        var all = (rights.AddPrivilegesCommand ?? "") + "\n" + string.Join('\n', rights.RoleCommands);
        Assert.Multiple(() =>
        {
            Assert.That(all, Does.Not.Contain("role modify " + builtIn));
            Assert.That(rights.RoleCommands[0], Does.StartWith("pveum role add " + TokenCommands.PveRole + " "));
            Assert.That(rights.AddPrivilegesCommand, Does.Contain("pveum role add " + TokenCommands.PveRole + " "), "la correction reste proposée");
            Assert.That(PveTokenRights.CommandRole([new PveAclEntry("/", "user", "wilco@pve", builtIn)], "wilco@pve!app"), Is.Not.EqualTo(builtIn));
            Assert.That(PveTokenRights.CommandRole([new PveAclEntry("/", "user", "wilco@pve", builtIn), new PveAclEntry("/", "user", "wilco@pve", "Wilco-2")], "wilco@pve!app"),
                Is.EqualTo("Wilco-2"), "le rôle à nous d'abord");
        });
    }

    [Test]
    public void Evaluate_WhenTheTokenLacksSysSyslogOnTheNodes_ShouldSayNodeLogsAreMissingAndAppendItToTheRole()
    {
        var rights = PveTokenRights.Evaluate(Input(new Dictionary<string, IReadOnlySet<string>> { ["/"] = AllBut("Sys.Syslog") }), _At);

        Assert.Multiple(() =>
        {
            Assert.That(rights.Functions.Single(f => f.Function == TokenFunction.NodeLogs).State, Is.EqualTo(TokenRightState.Missing));
            Assert.That(rights.Functions.Single(f => f.Function == TokenFunction.NodeStats).State, Is.EqualTo(TokenRightState.Granted), "Sys.Audit reste posé");
            Assert.That(rights.GrantedCount, Is.EqualTo(20));
            Assert.That(rights.AddPrivilegesCommand, Is.EqualTo("pveum role modify <rôle> --append 1 --privs \"Sys.Syslog\""));
        });
    }

    [Test]
    public void RoleCommands_WhenTheRoleIsGenerated_ShouldCarrySysSyslog()
    {
        var rights = PveTokenRights.Evaluate(Input(new Dictionary<string, IReadOnlySet<string>>()), _At);

        Assert.Multiple(() =>
        {
            Assert.That(PveTokenRights.RolePrivileges, Does.Contain("Sys.Syslog"));
            Assert.That(rights.RoleCommands[0], Does.StartWith("pveum role add Wilco --privs \"").And.Contain("Sys.Syslog"));
        });
    }

    [Test]
    public void Evaluate_WhenTheTokenHasEverythingOnTheRoot_ShouldSayWilcoCanDoEverything()
    {
        var rights = PveTokenRights.Evaluate(Input(new Dictionary<string, IReadOnlySet<string>> { ["/"] = All }), _At);

        Assert.Multiple(() =>
        {
            Assert.That(rights.GrantedCount, Is.EqualTo(PveTokenRights.Catalog.Count));
            Assert.That(rights.Percent, Is.EqualTo(100));
            Assert.That(rights.MaskedPaths, Is.Empty);
            Assert.That(rights.Privileges.All(p => p.Granted), Is.True);
            Assert.That(rights.AddPrivilegesCommand, Is.Null);
            Assert.That(rights.CheckCommand, Is.EqualTo("pveum user token permissions 'wilco@pve' 'wilco' --path /"));
            Assert.That(rights.CheckedAt, Is.EqualTo(_At));
        });
    }

    [Test]
    public void Evaluate_WhenRolesOnNodesReplaceTheRoot_ShouldListEachMaskedNodeWithItsCommands()
    {
        var rights = PveTokenRights.Evaluate(Input(HouseCase()), _At);
        var stats = rights.Functions.Single(f => f.Function == TokenFunction.NodeStats);

        Assert.Multiple(() =>
        {
            Assert.That(rights.MaskedPaths.Select(m => m.Path), Is.EqualTo(_Nodes.Select(n => "/nodes/" + n)));
            Assert.That(rights.MaskedPaths[0].Remaining, Is.EqualTo(new[] { "Sys.Modify", "Sys.PowerMgmt" }));
            Assert.That(rights.MaskedPaths[0].Lost, Is.EqualTo(new[] { "Sys.Audit", "Sys.Console", "Sys.Syslog", "Sys.Incoming" }));
            Assert.That(rights.MaskedPaths[0].Commands, Is.EqualTo(new[]
            {
                "pveum acl delete /nodes/pve-node-01 --tokens 'wilco@pve!wilco' --roles <rôle>",
                "pveum acl delete /nodes/pve-node-01 --users wilco@pve --roles <rôle>"
            }), "ACL illisibles : sur le jeton ou l'utilisateur");
            Assert.That(stats.State, Is.EqualTo(TokenRightState.Missing));
            Assert.That(stats.Missing.Single().Privilege, Is.EqualTo("Sys.Audit"));
            Assert.That(stats.Missing.Single().Path, Is.EqualTo("/nodes"));
            Assert.That(stats.Missing.Single().Where, Is.EqualTo(_Nodes));
            Assert.That(rights.Functions.Single(f => f.Function == TokenFunction.NodeReboot).State, Is.EqualTo(TokenRightState.Granted));
            Assert.That(rights.Functions.Single(f => f.Function == TokenFunction.VmPower).State, Is.EqualTo(TokenRightState.Granted));
            Assert.That(rights.Privileges.Where(p => !p.Granted).Select(p => p.Privilege), Is.EqualTo(new[] { "Sys.Audit", "Sys.Console", "Sys.Syslog" }));
            Assert.That(rights.AddPrivilegesCommand, Is.Null, "rien ne manque sur /");
            Assert.That(rights.CheckCommand, Is.EqualTo("pveum user token permissions 'wilco@pve' 'wilco' --path /nodes/pve-node-01"));
            Assert.That(rights.GrantedCount, Is.LessThan(19));
        });
    }

    [Test]
    public void Evaluate_WhenOnlySomeNodesAreMasked_ShouldMarkTheNodeFunctionsAsPartial()
    {
        var token = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            ["/"] = All, ["/nodes/pve-node-02"] = Set("Sys.Modify", "Sys.PowerMgmt")
        };

        var rights = PveTokenRights.Evaluate(Input(token), _At);
        var stats = rights.Functions.Single(f => f.Function == TokenFunction.NodeStats);

        Assert.Multiple(() =>
        {
            Assert.That(stats.State, Is.EqualTo(TokenRightState.Partial));
            Assert.That(stats.Missing.Single().Where, Is.EqualTo(new[] { "pve-node-02" }));
            Assert.That(stats.Missing.Single().Of, Is.EqualTo(4));
            Assert.That(rights.MaskedPaths.Select(m => m.Path), Is.EqualTo(new[] { "/nodes/pve-node-02" }));
            Assert.That(rights.Percent, Is.InRange(0, 99));
        });
    }

    [Test]
    public void Evaluate_WhenARoleSitsOnNodes_ShouldReportNodesOnceAndNotEachNode()
    {
        var token = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            ["/"] = All, ["/nodes"] = Set("Sys.Modify"),
            // Read path by path: each node inherits from /nodes.
            ["/nodes/pve-node-01"] = Set("Sys.Modify"), ["/nodes/pve-node-02"] = Set("Sys.Modify")
        };

        var rights = PveTokenRights.Evaluate(Input(token, nodes: ["pve-node-01", "pve-node-02"]), _At);

        Assert.That(rights.MaskedPaths.Select(m => m.Path), Is.EqualTo(new[] { "/nodes" }));
    }

    [Test]
    public void Evaluate_WhenAPrivilegeIsMissingOnTheRoot_ShouldAppendItToTheRole()
    {
        var rights = PveTokenRights.Evaluate(Input(new Dictionary<string, IReadOnlySet<string>> { ["/"] = AllBut("Sys.Audit", "VM.Migrate") }), _At);

        Assert.Multiple(() =>
        {
            Assert.That(rights.AddPrivilegesCommand, Is.EqualTo("pveum role modify <rôle> --append 1 --privs \"VM.Migrate,Sys.Audit\""));
            Assert.That(rights.Functions.Single(f => f.Function == TokenFunction.VmMigrate).State, Is.EqualTo(TokenRightState.Missing));
            Assert.That(rights.MaskedPaths, Is.Empty, "perdu sur /, pas masqué plus bas");
            Assert.That(rights.Privileges.Count(p => p.Granted), Is.EqualTo(33));
            Assert.That(rights.RoleCommands[0], Does.StartWith("pveum role add Wilco --privs \""));
        });
    }

    [Test]
    public void Evaluate_WhenTheAclIsReadable_ShouldUseTheRealRolesAndOwners()
    {
        IReadOnlyList<PveAclEntry> acl =
        [
            new("/", "user", "wilco@pve", "RoleExistant"),
            new("/nodes/pve-node-01", "user", "wilco@pve", "WilcoApt"),
            new("/nodes/pve-node-01", "user", "wilco@pve", "WilcoReboot")
        ];
        var token = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            ["/"] = AllBut("SDN.Allocate"), ["/nodes/pve-node-01"] = Set("Sys.Modify", "Sys.PowerMgmt")
        };

        var rights = PveTokenRights.Evaluate(Input(token, acl: acl, nodes: ["pve-node-01"]), _At);

        Assert.Multiple(() =>
        {
            Assert.That(rights.Role, Is.EqualTo("RoleExistant"));
            Assert.That(rights.AddPrivilegesCommand, Is.EqualTo("pveum role modify RoleExistant --append 1 --privs \"SDN.Allocate\""));
            Assert.That(rights.MaskedPaths.Single().Commands,
                Is.EqualTo(new[] { "pveum acl delete /nodes/pve-node-01 --users wilco@pve --roles WilcoApt,WilcoReboot" }));
            Assert.That(rights.PrivilegesSeparated, Is.False);
            Assert.That(rights.RoleCommands, Is.EqualTo(new[]
            {
                $"pveum role modify RoleExistant --privs \"{TokenCommands.PveRolePrivileges}\"",
                "pveum acl modify / --users wilco@pve --roles RoleExistant",
                "pveum acl modify / --tokens 'wilco@pve!wilco' --roles RoleExistant"
            }));
        });
    }

    /// <summary>Token with separated privileges: the user has everything, the token lost Sys.Audit on a node through its own ACL.</summary>
    [Test]
    public void Evaluate_WhenTheTokenHasSeparatedPrivileges_ShouldRemoveTheAclOfTheTokenOnly()
    {
        var token = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            ["/"] = All, ["/nodes/pve-node-01"] = AllBut("Sys.Audit")
        };
        var user = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal) { ["/"] = All };

        var rights = PveTokenRights.Evaluate(Input(token, user, nodes: ["pve-node-01"]), _At);

        Assert.Multiple(() =>
        {
            Assert.That(rights.PrivilegesSeparated, Is.True);
            Assert.That(rights.MaskedPaths.Single().Commands,
                Is.EqualTo(new[] { "pveum acl delete /nodes/pve-node-01 --tokens 'wilco@pve!wilco' --roles <rôle>" }));
        });
    }

    [Test]
    public void Evaluate_WhenTheUserIsMaskedAndTheTokenFollowsIt_ShouldRemoveTheAclOfTheUserOnly()
    {
        var token = HouseCase();
        var user = HouseCase();

        var rights = PveTokenRights.Evaluate(Input(token, user), _At);

        Assert.Multiple(() =>
        {
            Assert.That(rights.PrivilegesSeparated, Is.False);
            Assert.That(rights.MaskedPaths[0].Commands, Is.EqualTo(new[] { "pveum acl delete /nodes/pve-node-01 --users wilco@pve --roles <rôle>" }));
        });
    }

    [Test]
    public void Evaluate_WhenAVmHasItsOwnAcl_ShouldMarkTheVmFunctionAsPartial()
    {
        var token = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            ["/"] = All, ["/vms/104"] = AllBut("VM.Migrate")
        };

        var rights = PveTokenRights.Evaluate(Input(token), _At);
        var migrate = rights.Functions.Single(f => f.Function == TokenFunction.VmMigrate);

        Assert.Multiple(() =>
        {
            Assert.That(migrate.State, Is.EqualTo(TokenRightState.Partial));
            Assert.That(migrate.Missing.Single().Where, Is.EqualTo(new[] { "104" }));
            Assert.That(rights.MaskedPaths.Single().Lost, Is.EqualTo(new[] { "VM.Migrate" }));
        });
    }

    [Test]
    public void Evaluate_WhenTheTokenHasNothing_ShouldSayZeroPercent()
    {
        var rights = PveTokenRights.Evaluate(Input(new Dictionary<string, IReadOnlySet<string>>()), _At);

        Assert.Multiple(() =>
        {
            Assert.That(rights.GrantedCount, Is.Zero);
            Assert.That(rights.Percent, Is.Zero);
            Assert.That(rights.Functions.All(f => f.State == TokenRightState.Missing), Is.True);
            Assert.That(rights.MaskedPaths, Is.Empty);
        });
    }

    [TestCase("/nodes/pve-node-01", "/nodes/pve-node-01")]
    [TestCase("/nodes/pve-node-02", "/nodes")]
    [TestCase("/storage/local", "/")]
    public void At_WhenThePathWasNotRead_ShouldInheritFromTheClosestReadParent(string path, string expected)
    {
        var map = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            ["/"] = Set("A"), ["/nodes"] = Set("B"), ["/nodes/pve-node-01"] = Set("C")
        };

        Assert.That(PveTokenRights.At(map, path), Is.SameAs(map[expected]));
    }

    [Test]
    public void ReadPlan_WhenTheAclHasDeeperPaths_ShouldReadTheBasicsFirstThenTheDeepOnesUpToTheLimit()
    {
        var plan = PveTokenRights.ReadPlan(["n1"], ["local"], ["/", "/vms/100", "/vms/101", "/vms/102", "/nodes/n1", "/access/groups", "/pool/prod"], 2);

        Assert.That(plan, Is.EqualTo(new[] { "/", "/vms", "/sdn", "/mapping", "/nodes/n1", "/storage/local", "/pool/prod", "/vms/100" }));
    }

    [Test]
    public void Progress_WhenOnlyTheRootIsRead_ShouldTickWhatNeedsOnlyTheRootAndKeepTheOthersPending()
    {
        var read = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal) { ["/"] = All, ["/vms"] = All };
        var plan = PveTokenRights.ReadPlan(_Nodes, _Storages, null, 0);

        var functions = PveTokenRights.Progress(Input(read), plan);

        Assert.Multiple(() =>
        {
            Assert.That(functions, Has.Count.EqualTo(PveTokenRights.Catalog.Count));
            Assert.That(functions.Single(f => f.Function == TokenFunction.VmPower).State, Is.EqualTo(TokenRightState.Granted));
            Assert.That(functions.Single(f => f.Function == TokenFunction.Ha).State, Is.EqualTo(TokenRightState.Granted));
            Assert.That(functions.Single(f => f.Function == TokenFunction.NodeStats).State, Is.EqualTo(TokenRightState.Pending), "ses nœuds ne sont pas lus");
            Assert.That(functions.Single(f => f.Function == TokenFunction.Sdn).State, Is.EqualTo(TokenRightState.Pending), "/sdn n'est pas lu");
        });
    }

    [Test]
    public void TimedOut_WhenTheGlobalDelayEndsMidway_ShouldLeaveNoFunctionPendingAndMarkTheUnreadOnesUnverified()
    {
        var read = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal) { ["/"] = All, ["/vms"] = All };
        var plan = PveTokenRights.ReadPlan(_Nodes, _Storages, null, 0);

        var rights = PveTokenRights.TimedOut(Input(read), plan, _At);

        Assert.Multiple(() =>
        {
            Assert.That(rights.Functions.Select(f => f.State), Has.None.EqualTo(TokenRightState.Pending));
            Assert.That(rights.Functions.Single(f => f.Function == TokenFunction.VmPower).State, Is.EqualTo(TokenRightState.Granted));
            Assert.That(rights.Functions.Single(f => f.Function == TokenFunction.NodeStats).State, Is.EqualTo(TokenRightState.Unverified), "ses nœuds ne sont pas lus");
            Assert.That(PveTokenRights.TotalTimeout(TimeSpan.FromSeconds(6)), Is.EqualTo(TimeSpan.FromSeconds(60)));
        });
    }

    [Test]
    public void IsOverdue_WhenNoVerdictAfterTheGlobalDelayPlusGrace_ShouldCloseTheRunInsteadOfWaitingForever()
    {
        var started = _At;
        var perRead = TimeSpan.FromSeconds(6);

        Assert.Multiple(() =>
        {
            Assert.That(PveTokenRights.IsOverdue(started, started.AddSeconds(60), perRead), Is.False, "le délai global court encore");
            Assert.That(PveTokenRights.IsOverdue(started, started.AddSeconds(65), perRead), Is.False, "marge laissée à l'exécution");
            Assert.That(PveTokenRights.IsOverdue(started, started.AddSeconds(66), perRead), Is.True);
            Assert.That(PveTokenRights.IsOverdue(started, started.AddSeconds(100), perRead), Is.True, "100 s sans bilan : jamais « 0 sur 19 » sans fin");
        });
    }

    [Test]
    public void Evaluate_WhenANodeReadTimedOut_ShouldShowTheFunctionUnverifiedAndNotMaskTheNode()
    {
        var read = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            ["/"] = All, ["/nodes/pve-node-01"] = All, ["/nodes/pve-node-02"] = All, ["/nodes/pve-node-03"] = All
        };
        var input = Input(read) with { Unread = new HashSet<string>(["/nodes/pve-node-04"], StringComparer.Ordinal) };

        var rights = PveTokenRights.Evaluate(input, _At);

        Assert.Multiple(() =>
        {
            Assert.That(rights.Functions.Single(f => f.Function == TokenFunction.NodeStats).State, Is.EqualTo(TokenRightState.Unverified));
            Assert.That(rights.Functions.Single(f => f.Function == TokenFunction.VmPower).State, Is.EqualTo(TokenRightState.Granted));
            Assert.That(rights.MaskedPaths, Is.Empty);
        });
    }

    [TestCase("8.4.1", 8)]
    [TestCase("9.0", 9)]
    [TestCase("", null)]
    [TestCase(null, null)]
    public void MajorOf_WhenVersionIsRead_ShouldGiveTheMajorNumber(string? version, int? expected) =>
        Assert.That(PveTokenRights.MajorOf(version), Is.EqualTo(expected));

    [Test]
    public void Evaluate_WhenPve8TokenHasVmMonitorInsteadOfGuestAgentAudit_ShouldRaiseNoFalseAlert()
    {
        var granted = Set([.. PveTokenRights.RolePrivileges.Where(p => p != "VM.GuestAgent.Audit").Append("VM.Monitor")]);
        var input = Input(new Dictionary<string, IReadOnlySet<string>> { ["/"] = granted });

        var on9 = PveTokenRights.Evaluate(input, _At);
        var on8 = PveTokenRights.Evaluate(input with { PveMajor = 8 }, _At);

        Assert.Multiple(() =>
        {
            Assert.That(on9.Privileges.Single(p => p.Privilege == "VM.GuestAgent.Audit").Granted, Is.False, "PVE 9 : VM.Monitor ne suffit pas");
            Assert.That(on8.Privileges.All(p => p.Granted), Is.True);
            Assert.That(on8.Privileges.Select(p => p.Privilege), Does.Contain("VM.Monitor").And.Not.Contain("VM.GuestAgent.Audit"));
            Assert.That(on8.AddPrivilegesCommand, Is.Null);
            Assert.That(on8.Functions.Single(f => f.Function == TokenFunction.VmInventory).State, Is.EqualTo(TokenRightState.Granted));
        });
    }

    [Test]
    public void Evaluate_WhenPve8AndAgentPrivilegeIsMissing_ShouldAskForVmMonitor()
    {
        var input = Input(new Dictionary<string, IReadOnlySet<string>> { ["/"] = AllBut("VM.GuestAgent.Audit") }) with { PveMajor = 8 };

        var rights = PveTokenRights.Evaluate(input, _At);

        Assert.Multiple(() =>
        {
            Assert.That(rights.AddPrivilegesCommand, Does.Contain("VM.Monitor").And.Not.Contain("VM.GuestAgent"));
            Assert.That(rights.RoleCommands[0], Does.Contain("VM.Monitor").And.Not.Contain("VM.GuestAgent"));
        });
    }
}
