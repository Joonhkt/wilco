using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Token guide as a readable script: numbered steps "# 1.", read-only without any write privilege, read and write with
///     exactly the commands from before.
/// </summary>
[TestFixture]
public sealed partial class TokenScriptStepsTests
{
    private const string Pve = "wilco@pve!wilco";
    private const string Pbs = "wilco@pbs!wilco";

    private static string[] Commands(string script) => [.. script.Split('\n').Where(l => !l.StartsWith('#'))];

    [GeneratedRegex(@"^# (\d+)\. \S")]
    private static partial Regex StepPattern();

    [Test]
    public void Scripts_WhenAnyLevel_ShouldNumberEveryStepFromOneWithCommandsUnderEach()
    {
        string[] scripts =
        [
            TokenCommands.PveScript(Pve), TokenCommands.PveScript(Pve, PveTokenAccess.ReadOnly), TokenCommands.PveScript("robot", "wilco", PveTokenAccess.ManageAndLabo, "lab"),
            TokenCommands.PveLaboScript(Pve), TokenCommands.PbsScript(Pbs), TokenCommands.PbsScript(Pbs, write: false)
        ];

        foreach (var script in scripts)
        {
            var lines = script.Split('\n');
            var steps = lines.Select((l, i) => (Match: StepPattern().Match(l), Index: i)).Where(s => s.Match.Success).ToList();
            Assert.Multiple(() =>
            {
                Assert.That(steps.Select(s => int.Parse(s.Match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)), Is.EqualTo(Enumerable.Range(1, steps.Count)), script);
                Assert.That(steps.All(s => s.Index + 1 < lines.Length && !StepPattern().IsMatch(lines[s.Index + 1])), Is.True, "chaque étape a ses commandes");
            });
        }

        Assert.That(TokenCommands.PveScript(Pve).Split('\n').Count(l => StepPattern().IsMatch(l)), Is.EqualTo(5), "utilisateur, rôle, droits, jeton, contrôle");
    }

    [Test]
    public void PveScript_WhenReadOnly_ShouldGrantOnlyTheBuiltInAuditorRoleAndCreateNoRole()
    {
        var commands = Commands(TokenCommands.PveScript(Pve, PveTokenAccess.ReadOnly));

        Assert.Multiple(() =>
        {
            Assert.That(commands.Where(l => l.StartsWith("pveum aclmod", StringComparison.Ordinal)), Is.EqualTo(new[] { "pveum aclmod / -user 'wilco@pve' -role PVEAuditor" }));
            Assert.That(commands, Has.None.StartsWith("pveum role"), "aucun rôle créé ni réécrit");
            Assert.That(string.Join('\n', commands), Does.Not.Contain("Modify").And.Not.Contain("Allocate").And.Not.Contain("PowerMgmt").And.Not.Contain("-role Wilco"));
            Assert.That(commands, Does.Contain("pveum user token add 'wilco@pve' 'wilco' --privsep 0"));
            Assert.That(commands, Does.Contain("pveum user token permissions 'wilco@pve' 'wilco' --path /"));
            Assert.That(TokenCommands.PveTokenAclCommand(Pve, TokenCommands.PveAuditorRole), Is.EqualTo("pveum aclmod / -token 'wilco@pve!wilco' -role PVEAuditor"));
        });
    }

    [Test]
    public void PbsScript_WhenReadOnly_ShouldGrantOnlyTheReadRoles()
    {
        var acl = Commands(TokenCommands.PbsScript(Pbs, write: false)).Where(l => l.Contains(" acl update ", StringComparison.Ordinal)).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(acl.Select(l => l.Split(' ')[3] + " " + l.Split(' ')[4]).Distinct(), Is.EquivalentTo(new[] { "/ Audit", "/remote RemoteAudit" }));
            Assert.That(acl, Has.Count.EqualTo(4), "chaque rôle au jeton et à son utilisateur");
        });
    }

    [Test]
    public void Scripts_WhenReadAndWrite_ShouldKeepEveryCommandOfBefore()
    {
        string[] pbs =
        [
            $"proxmox-backup-manager user create 'wilco@pbs' --comment '{AppIdentity.Name}'",
            "proxmox-backup-manager user generate-token 'wilco@pbs' 'wilco'",
            "proxmox-backup-manager acl update / Audit --auth-id 'wilco@pbs'",
            "proxmox-backup-manager acl update / Audit --auth-id 'wilco@pbs!wilco'",
            "proxmox-backup-manager acl update /remote RemoteAudit --auth-id 'wilco@pbs'",
            "proxmox-backup-manager acl update /remote RemoteAudit --auth-id 'wilco@pbs!wilco'",
            "proxmox-backup-manager acl update /datastore DatastoreAdmin --auth-id 'wilco@pbs'",
            "proxmox-backup-manager acl update /datastore DatastoreAdmin --auth-id 'wilco@pbs!wilco'",
            "proxmox-backup-manager acl update /system/tasks Admin --auth-id 'wilco@pbs'",
            "proxmox-backup-manager acl update /system/tasks Admin --auth-id 'wilco@pbs!wilco'",
            "proxmox-backup-manager user permissions 'wilco@pbs!wilco' --path /"
        ];
        var privs = TokenCommands.PveRolePrivileges.Replace(TokenCommands.Pve9GuestAgentPrivilege, "$GA", StringComparison.Ordinal);
        string[] pve =
        [
            "(", "set -e",
            $"pveum user add 'wilco@pve' --comment '{TokenCommands.PveUserComment}' || true",
            "GA=VM.GuestAgent.Audit",
            "pveversion | grep -q 'pve-manager/8' && GA=VM.Monitor",
            $"pveum role modify Wilco --privs \"{privs}\" 2>/dev/null || pveum role add Wilco --privs \"{privs}\"",
            "pveum aclmod / -user 'wilco@pve' -role Wilco",
            "pveum user token add 'wilco@pve' 'wilco' --privsep 0",
            "pveum user token permissions 'wilco@pve' 'wilco' --path /",
            ")"
        ];

        Assert.Multiple(() =>
        {
            Assert.That(Commands(TokenCommands.PbsScript(Pbs)), Is.EqualTo(pbs));
            Assert.That(Commands(TokenCommands.PveScript(Pve)).Where(l => !l.StartsWith("if pveum user token list", StringComparison.Ordinal)), Is.EqualTo(pve));
        });
    }
}
