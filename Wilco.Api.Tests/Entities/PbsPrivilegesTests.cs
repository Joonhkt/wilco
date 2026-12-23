using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>PBS privileges required per function, and commands generated with the typed identifiers (never example names).</summary>
[TestFixture]
public sealed class PbsPrivilegesTests
{
    private const string Token = "wilco@pbs!wilco";

    private static readonly IReadOnlySet<string> _Audit = new HashSet<string> { "Sys.Audit", "Datastore.Audit", "Remote.Audit" };
    private static readonly IReadOnlySet<string> _None = new HashSet<string>();

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Scripts_ShouldUseTheTypedUserAndTokenName", Scripts_ShouldUseTheTypedUserAndTokenName),
            ("PveScript_WhenAnyAccess_ShouldStopOnErrorRefuseAnExistingTokenAndBeReplayable (PveTokenAccess.ReadOnly)", () => PveScript_WhenAnyAccess_ShouldStopOnErrorRefuseAnExistingTokenAndBeReplayable(PveTokenAccess.ReadOnly)),
            ("PveScript_WhenAnyAccess_ShouldStopOnErrorRefuseAnExistingTokenAndBeReplayable (PveTokenAccess.Manage)", () => PveScript_WhenAnyAccess_ShouldStopOnErrorRefuseAnExistingTokenAndBeReplayable(PveTokenAccess.Manage)),
            ("PveScript_WhenAnyAccess_ShouldStopOnErrorRefuseAnExistingTokenAndBeReplayable (PveTokenAccess.ManageAndLabo)", () => PveScript_WhenAnyAccess_ShouldStopOnErrorRefuseAnExistingTokenAndBeReplayable(PveTokenAccess.ManageAndLabo)),
            ("PbsFix_WhenOnlyTaskStopMissing_ShouldProposeAdminOnSystemTasksOnlyWithAWarning", PbsFix_WhenOnlyTaskStopMissing_ShouldProposeAdminOnSystemTasksOnlyWithAWarning),
            ("Evaluate_WhenTokenHasNoAcl_ShouldMarkEveryReadAsMissing", Evaluate_WhenTokenHasNoAcl_ShouldMarkEveryReadAsMissing),
            ("PveScript_ShouldPutOneRoleOnTheRootOnlyWithEveryPrivilegeTheApplicationUses", PveScript_ShouldPutOneRoleOnTheRootOnlyWithEveryPrivilegeTheApplicationUses),
            ("PveScript_WhenManage_ShouldPickTheAgentPrivilegeByVersionAndNeverLeaveAVersionOnlyPrivilege", PveScript_WhenManage_ShouldPickTheAgentPrivilegeByVersionAndNeverLeaveAVersionOnlyPrivilege),
            ("Evaluate_WhenComputedInFrenchAndReadInEnglish_ShouldGiveEachFunctionInEnglish", Evaluate_WhenComputedInFrenchAndReadInEnglish_ShouldGiveEachFunctionInEnglish),
            ("PbsFix_WhenOnlyRemoteAuditMissing_ShouldGrantRemoteAuditOnRemoteToTheTokenAndItsUser", PbsFix_WhenOnlyRemoteAuditMissing_ShouldGrantRemoteAuditOnRemoteToTheTokenAndItsUser),
            ("PveScript_WhenReadOnly_ShouldGiveTheAuditorRoleOnTheRootAndNoApplicationRole", PveScript_WhenReadOnly_ShouldGiveTheAuditorRoleOnTheRootAndNoApplicationRole),
            ("PbsFix_WhenReadsMissing_ShouldGrantAuditToTheTokenAndItsUserThenCheck", PbsFix_WhenReadsMissing_ShouldGrantAuditToTheTokenAndItsUserThenCheck),
            ("MissingAction_WhenDiagnosticSaysTheTokenLacksIt_ShouldReturnTheFailedCheck", MissingAction_WhenDiagnosticSaysTheTokenLacksIt_ShouldReturnTheFailedCheck),
            ("Evaluate_WhenAuditRoleOnRoot_ShouldGrantReadsButNotActions", Evaluate_WhenAuditRoleOnRoot_ShouldGrantReadsButNotActions),
            ("MissingTaskStop_WhenTaskOfAnotherIdentityAndNoSysModify_ShouldReturnTheFailedCheck", MissingTaskStop_WhenTaskOfAnotherIdentityAndNoSysModify_ShouldReturnTheFailedCheck),
            ("MissingTaskStop_WhenSysModifyGrantedOrRightsUnread_ShouldLetTheStopThrough", MissingTaskStop_WhenSysModifyGrantedOrRightsUnread_ShouldLetTheStopThrough),
            ("MissingAction_WhenPermissionsNotRead_ShouldLetPbsDecide", MissingAction_WhenPermissionsNotRead_ShouldLetPbsDecide),
            ("""PveRolePrivilegesFor_WhenVersionIsGiven_ShouldPickTheAgentPrivilege (8, "VM.Monitor", "VM.GuestAgent.Audit")""", () => PveRolePrivilegesFor_WhenVersionIsGiven_ShouldPickTheAgentPrivilege(8, "VM.Monitor", "VM.GuestAgent.Audit")),
            ("""PveRolePrivilegesFor_WhenVersionIsGiven_ShouldPickTheAgentPrivilege (9, "VM.GuestAgent.Audit", "VM.Monitor,")""", () => PveRolePrivilegesFor_WhenVersionIsGiven_ShouldPickTheAgentPrivilege(9, "VM.GuestAgent.Audit", "VM.Monitor,")),
            ("""PveRolePrivilegesFor_WhenVersionIsGiven_ShouldPickTheAgentPrivilege (null, "VM.GuestAgent.Audit", "VM.Monitor,")""", () => PveRolePrivilegesFor_WhenVersionIsGiven_ShouldPickTheAgentPrivilege(null, "VM.GuestAgent.Audit", "VM.Monitor,")),
            ("PveScript_WhenManage_ShouldMatchTheGuideScriptWithoutTheLaboRole", PveScript_WhenManage_ShouldMatchTheGuideScriptWithoutTheLaboRole),
            ("PveScript_WhenManageAndLabo_ShouldAddTheLaboRoleOnItsPool", PveScript_WhenManageAndLabo_ShouldAddTheLaboRoleOnItsPool),
            ("""PveScript_WhenUserOrTokenNameIsInvalid_ShouldRefuseIt ("", "wilco")""", () => PveScript_WhenUserOrTokenNameIsInvalid_ShouldRefuseIt("", "wilco")),
            ("""PveScript_WhenUserOrTokenNameIsInvalid_ShouldRefuseIt ("robot", "")""", () => PveScript_WhenUserOrTokenNameIsInvalid_ShouldRefuseIt("robot", "")),
            ("""PveScript_WhenUserOrTokenNameIsInvalid_ShouldRefuseIt ("ro bot", "wilco")""", () => PveScript_WhenUserOrTokenNameIsInvalid_ShouldRefuseIt("ro bot", "wilco")),
            ("""PveScript_WhenUserOrTokenNameIsInvalid_ShouldRefuseIt ("robot;rm", "wilco")""", () => PveScript_WhenUserOrTokenNameIsInvalid_ShouldRefuseIt("robot;rm", "wilco")),
            ("""PveScript_WhenUserOrTokenNameIsInvalid_ShouldRefuseIt ("robot", "1wilco")""", () => PveScript_WhenUserOrTokenNameIsInvalid_ShouldRefuseIt("robot", "1wilco")),
            ("""PveScript_WhenUserOrTokenNameIsInvalid_ShouldRefuseIt ("robot", "wil co")""", () => PveScript_WhenUserOrTokenNameIsInvalid_ShouldRefuseIt("robot", "wil co")),
            ("""PveScript_WhenUserOrTokenNameIsInvalid_ShouldRefuseIt ("robot", "wilco!x")""", () => PveScript_WhenUserOrTokenNameIsInvalid_ShouldRefuseIt("robot", "wilco!x")),
            ("""UserOfAndTokenNameOf_ShouldSplitOnTheBang ("wilco@pbs!wilco", "wilco@pbs", "wilco")""", () => UserOfAndTokenNameOf_ShouldSplitOnTheBang("wilco@pbs!wilco", "wilco@pbs", "wilco")),
            ("""UserOfAndTokenNameOf_ShouldSplitOnTheBang ("bkp@pbs", "bkp@pbs", "")""", () => UserOfAndTokenNameOf_ShouldSplitOnTheBang("bkp@pbs", "bkp@pbs", "")),
            ("Summary_WhenStatusAndTasksMissing_ShouldNameTheTokenWhatAndWhichPrivilege", Summary_WhenStatusAndTasksMissing_ShouldNameTheTokenWhatAndWhichPrivilege),
            ("PveScript_WhenApplicationNameHasAnApostrophe_ShouldQuoteTheCommentForEveryAccess", PveScript_WhenApplicationNameHasAnApostrophe_ShouldQuoteTheCommentForEveryAccess),
            ("Evaluate_WhenNoDatastoreKnown_ShouldCheckTheDatastoreRoot", Evaluate_WhenNoDatastoreKnown_ShouldCheckTheDatastoreRoot),
            ("PbsFix_WhenOnlyActionsMissing_ShouldOnlyProposeDatastoreAdmin", PbsFix_WhenOnlyActionsMissing_ShouldOnlyProposeDatastoreAdmin),
            ("MissingAction_WhenOnlyTheDatastoreRootWasChecked_ShouldUseIt", MissingAction_WhenOnlyTheDatastoreRootWasChecked_ShouldUseIt),
            ("PbsFix_WhenNothingMissing_ShouldBeEmpty", PbsFix_WhenNothingMissing_ShouldBeEmpty),
            ("PveLaboScript_ShouldRewriteTheRoleWhenItExists", PveLaboScript_ShouldRewriteTheRoleWhenItExists),
            ("""PveTokenIdOf_WhenUserWithOrWithoutRealm_ShouldDefaultToPve ("robot", "robot@pve!wilco")""", () => PveTokenIdOf_WhenUserWithOrWithoutRealm_ShouldDefaultToPve("robot", "robot@pve!wilco")),
            ("""PveTokenIdOf_WhenUserWithOrWithoutRealm_ShouldDefaultToPve (" robot@pam ", "robot@pam!wilco")""", () => PveTokenIdOf_WhenUserWithOrWithoutRealm_ShouldDefaultToPve(" robot@pam ", "robot@pam!wilco")));

        void Scripts_ShouldUseTheTypedUserAndTokenName()
        {
            var pbs = TokenCommands.PbsScript(Token);
            var pve = TokenCommands.PveScript("wilco@pve!robot");

            Assert.Multiple(() =>
            {
                Assert.That(pbs, Does.Contain("proxmox-backup-manager user generate-token 'wilco@pbs' 'wilco'"));
                Assert.That(pbs, Does.EndWith($"proxmox-backup-manager user permissions '{Token}' --path /"));
                Assert.That(pbs, Does.Contain($"proxmox-backup-manager acl update /remote RemoteAudit --auth-id '{Token}'"));
                Assert.That(pbs, Does.Contain($"proxmox-backup-manager acl update /system/tasks Admin --auth-id '{Token}'"));
                Assert.That(pbs, Does.Contain("proxmox-backup-manager acl update /system/tasks Admin --auth-id 'wilco@pbs'"));
                Assert.That(pve, Does.Contain("pveum user token add 'wilco@pve' 'robot' --privsep 0"));
                Assert.That(pve, Does.Contain("pveum aclmod / -user 'wilco@pve' -role Wilco"));
                Assert.That(pve, Does.Contain("pveum user token permissions 'wilco@pve' 'robot' --path /"));
                Assert.That(TokenCommands.PveLaboScript("wilco@pve!robot", "lab"), Does.Contain("pveum aclmod '/pool/lab' -user 'wilco@pve' -role WilcoLabo"));
            });
        }

        void PveScript_WhenAnyAccess_ShouldStopOnErrorRefuseAnExistingTokenAndBeReplayable(PveTokenAccess access)
        {
            var lines = TokenCommands.PveScript("robot", "wilco", access, "lab").Split('\n');
            var tokenAdd = Array.FindIndex(lines, l => l.StartsWith("pveum user token add", StringComparison.Ordinal));
            var guard = Array.FindIndex(lines, l => l.StartsWith("if pveum user token list 'robot@pve'", StringComparison.Ordinal));

            Assert.Multiple(() =>
            {
                Assert.That(lines[0], Is.EqualTo("("), "sous-shell : la session SSH reste ouverte");
                Assert.That(lines[1], Is.EqualTo("set -e"));
                Assert.That(lines[^1], Is.EqualTo(")"));
                Assert.That(guard, Is.EqualTo(2), "avant toute création");
                Assert.That(lines[guard], Does.Contain("pveum user token remove robot@pve wilco").And.Contain("exit 1"));
                Assert.That(lines.Single(l => l.StartsWith("pveum user add", StringComparison.Ordinal)), Does.EndWith("|| true"));
                Assert.That(lines.Where(l => l.Contains("pveum aclmod", StringComparison.Ordinal)), Is.Not.Empty);
                Assert.That(Array.FindLastIndex(lines, l => l.Contains("pveum aclmod", StringComparison.Ordinal)), Is.LessThan(tokenAdd), "droits posés avant le jeton");
            });
        }

        void PbsFix_WhenOnlyTaskStopMissing_ShouldProposeAdminOnSystemTasksOnlyWithAWarning()
        {
            // Everything except Sys.Modify: only the PBS Admin role grants it, limited to /system/tasks.
            var granted = new HashSet<string>(_Audit) { "Datastore.Modify", "Datastore.Verify" };

            var commands = TokenCommands.PbsFix(Token, PbsPrivileges.Evaluate(["backups"], _ => granted));

            Assert.Multiple(() =>
            {
                Assert.That(commands.Where(c => !c.StartsWith('#')), Is.EqualTo(new[]
                {
                    "proxmox-backup-manager acl update /system/tasks Admin --auth-id 'wilco@pbs'",
                    $"proxmox-backup-manager acl update /system/tasks Admin --auth-id '{Token}'",
                    $"proxmox-backup-manager user permissions '{Token}' --path /"
                }));
                Assert.That(commands.Where(c => c.StartsWith('#')), Has.Some.Contains("Facultatif").And.Some.Contains("rôle Admin de PBS"));
                Assert.That(commands, Has.None.Contains("acl update / Admin"), "jamais Admin sur /");
            });
        }

        void Evaluate_WhenTokenHasNoAcl_ShouldMarkEveryReadAsMissing()
        {
            var checks = PbsPrivileges.Evaluate(["backups"], _ => _None);

            Assert.Multiple(() =>
            {
                Assert.That(checks.Where(c => !c.Optional).Select(c => (c.Path, c.Privilege)), Is.EquivalentTo(new[]
                {
                    ("/datastore/backups", "Datastore.Audit"), ("/system/status", "Sys.Audit"), ("/system/tasks", "Sys.Audit")
                }));
                Assert.That(checks.Where(c => c.Optional).Select(c => c.Privilege),
                    Is.EquivalentTo(new[] { "Sys.Audit", "Remote.Audit", "Sys.Modify", "Datastore.Modify", "Datastore.Verify" }));
                Assert.That(checks.Single(c => c.Optional && c.Privilege == "Sys.Audit").Path, Is.EqualTo("/system/certificates"), "la page Certificats lit ce chemin");
                Assert.That(checks.Single(c => c.Privilege == "Sys.Modify").Path, Is.EqualTo("/system/tasks"));
                Assert.That(checks.All(c => !c.Granted), Is.True);
            });
        }

        void PveScript_ShouldPutOneRoleOnTheRootOnlyWithEveryPrivilegeTheApplicationUses()
        {
            var pve = TokenCommands.PveScript("wilco@pve!robot");
            var privileges = TokenCommands.PveRolePrivileges.Split(',');

            Assert.Multiple(() =>
            {
                Assert.That(privileges, Is.SupersetOf(new[] { "Pool.Audit", "Sys.Modify", "Sys.PowerMgmt", "VM.Config.Cloudinit", "SDN.Audit", "Sys.Audit", "Sys.Console" }));
                Assert.That(privileges, Does.Contain(TokenCommands.IsoDeletePrivilege), "supprimer une ISO");
                Assert.That(privileges, Is.Unique);
                Assert.That(pve.Split('\n').Count(l => l.StartsWith("pveum aclmod", StringComparison.Ordinal)), Is.EqualTo(1), "un seul rôle, sur /");
                Assert.That(pve, Does.Not.Contain("/nodes"), "une ACL plus profonde remplacerait celle de /");
                Assert.That(TokenCommands.PveLaboRolePrivileges.Split(','), Does.Contain("Pool.Audit"), "l'ACL du pool remplace celle de /");
            });
        }

        void PveScript_WhenManage_ShouldPickTheAgentPrivilegeByVersionAndNeverLeaveAVersionOnlyPrivilege()
        {
            var script = TokenCommands.PveScript("robot", "wilco", PveTokenAccess.Manage);
            var lines = script.Split('\n');
            var roleLine = lines.Single(l => l.StartsWith("pveum role modify Wilco ", StringComparison.Ordinal));

            Assert.Multiple(() =>
            {
                Assert.That(lines, Does.Contain("GA=VM.GuestAgent.Audit"));
                Assert.That(lines, Does.Contain("pveversion | grep -q 'pve-manager/8' && GA=VM.Monitor"));
                Assert.That(Array.IndexOf(lines, "GA=VM.GuestAgent.Audit"), Is.LessThan(Array.IndexOf(lines, roleLine)), "GA choisi avant le rôle");
                Assert.That(roleLine, Does.Contain(",$GA,").And.Not.Contain("VM.GuestAgent"));
                Assert.That(roleLine, Does.Contain("|| pveum role add Wilco --privs"), "rôle réécrit s'il existe, créé sinon");
                Assert.That(roleLine, Does.Not.Contain("VM.Replicate").And.Not.Contain("VM.GuestAgent.File"));
            });
        }

        // <summary>Diagnostic computed in French by the API, tooltip read in English ("stop a task started…").</summary>
        void Evaluate_WhenComputedInFrenchAndReadInEnglish_ShouldGiveEachFunctionInEnglish()
        {
            var checks = LanguageScope.Render(Languages.French, () => PbsPrivileges.Evaluate(["backups"], _ => _None));
            var english = LanguageScope.Render(Languages.English, () => (Functions: checks.Select(c => c.Function).ToList(),
                StopTasks: Messages.Pbs_Function_StopTasks, Gc: string.Format(CultureInfo.CurrentCulture, Messages.Pbs_Function_Gc,
                    string.Format(CultureInfo.CurrentCulture, Messages.Pbs_Function_OneDatastore, "backups"))));
            var french = LanguageScope.Render(Languages.French, () => checks.Single(c => c.Privilege == "Sys.Modify").Function);

            Assert.Multiple(() =>
            {
                Assert.That(english.Functions, Does.Contain(english.StopTasks).And.Contain(english.Gc), "lu dans la langue de qui regarde");
                Assert.That(french, Is.EqualTo(LanguageScope.Render(Languages.French, () => Messages.Pbs_Function_StopTasks)));
                Assert.That(english.StopTasks, Does.Not.Contain("arrêter"));
            });
        }

        void PbsFix_WhenOnlyRemoteAuditMissing_ShouldGrantRemoteAuditOnRemoteToTheTokenAndItsUser()
        {
            // Audit role on / and DatastoreAdmin: everything except Remote.Audit, which the PBS Audit role does not grant.
            var granted = new HashSet<string> { "Sys.Audit", "Sys.Modify", "Datastore.Audit", "Datastore.Modify", "Datastore.Verify" };

            var commands = TokenCommands.PbsFix(Token, PbsPrivileges.Evaluate(["backups"], _ => granted));

            Assert.Multiple(() =>
            {
                Assert.That(commands, Does.Contain("proxmox-backup-manager acl update /remote RemoteAudit --auth-id 'wilco@pbs'"));
                Assert.That(commands, Does.Contain($"proxmox-backup-manager acl update /remote RemoteAudit --auth-id '{Token}'"));
                Assert.That(commands.Where(c => !c.StartsWith('#')), Has.None.Contains(" / Audit").And.None.Contains("Admin"));
                Assert.That(commands[^1], Is.EqualTo($"proxmox-backup-manager user permissions '{Token}' --path /"));
            });
        }

        void PveScript_WhenReadOnly_ShouldGiveTheAuditorRoleOnTheRootAndNoApplicationRole()
        {
            var script = TokenCommands.PveScript("robot", "wilco", PveTokenAccess.ReadOnly);

            Assert.Multiple(() =>
            {
                Assert.That(script, Does.Contain("pveum user add 'robot@pve' --comment"));
                Assert.That(script, Does.Contain("pveum aclmod / -user 'robot@pve' -role PVEAuditor"));
                Assert.That(script, Does.Contain("pveum user token add 'robot@pve' 'wilco' --privsep 0"));
                Assert.That(script, Does.Contain("pveum user token permissions 'robot@pve' 'wilco' --path /"));
                Assert.That(script, Does.Not.Contain("pveum role add"));
            });
        }

        void PbsFix_WhenReadsMissing_ShouldGrantAuditToTheTokenAndItsUserThenCheck()
        {
            var checks = PbsPrivileges.Evaluate(["backups"], _ => _None);

            var commands = TokenCommands.PbsFix(Token, checks);

            Assert.Multiple(() =>
            {
                Assert.That(commands, Does.Contain("proxmox-backup-manager acl update / Audit --auth-id 'wilco@pbs'"));
                Assert.That(commands, Does.Contain($"proxmox-backup-manager acl update / Audit --auth-id '{Token}'"));
                Assert.That(commands, Does.Contain($"proxmox-backup-manager acl update /datastore DatastoreAdmin --auth-id '{Token}'"));
                Assert.That(commands[^1], Is.EqualTo($"proxmox-backup-manager user permissions '{Token}' --path /"));
            });
        }

        void MissingAction_WhenDiagnosticSaysTheTokenLacksIt_ShouldReturnTheFailedCheck()
        {
            var access = Access(PbsPrivileges.Evaluate(["backups", "archive"], path => path == "/datastore/archive"
                ? new HashSet<string>(_Audit) { "Datastore.Modify" }
                : _Audit));

            Assert.Multiple(() =>
            {
                Assert.That(PbsPrivileges.MissingAction(access, "backups", PbsPrivileges.DatastoreModify)?.Path, Is.EqualTo("/datastore/backups"));
                Assert.That(PbsPrivileges.MissingAction(access, "archive", PbsPrivileges.DatastoreModify), Is.Null);
                Assert.That(PbsPrivileges.MissingAction(access, "archive", PbsPrivileges.DatastoreVerify)?.Privilege, Is.EqualTo("Datastore.Verify"));
            });
        }

        void Evaluate_WhenAuditRoleOnRoot_ShouldGrantReadsButNotActions()
        {
            var checks = PbsPrivileges.Evaluate(["backups", "archive", "backups"], _ => _Audit);

            Assert.Multiple(() =>
            {
                Assert.That(checks.Where(c => !c.Optional).All(c => c.Granted), Is.True);
                Assert.That(checks.Where(c => c.Privilege is "Datastore.Modify" or "Datastore.Verify").All(c => !c.Granted), Is.True);
                Assert.That(checks.Count(c => c.Privilege == "Datastore.Audit"), Is.EqualTo(2), "un contrôle par datastore, sans doublon");
                Assert.That(PbsPrivileges.Summary(Token, checks), Is.Null);
            });
        }

        void MissingTaskStop_WhenTaskOfAnotherIdentityAndNoSysModify_ShouldReturnTheFailedCheck()
        {
            var access = Access(PbsPrivileges.Evaluate(["backups"], _ => _Audit));

            Assert.Multiple(() =>
            {
                Assert.That(PbsPrivileges.MissingTaskStop(access, "bkp@pbs")?.Path, Is.EqualTo("/system/tasks"));
                Assert.That(PbsPrivileges.MissingTaskStop(access, "bkp@pbs")?.Privilege, Is.EqualTo("Sys.Modify"));
                Assert.That(PbsPrivileges.MissingTaskStop(access, Token), Is.Null, "PBS laisse le jeton arrêter ses propres tâches");
                Assert.That(PbsPrivileges.MissingTaskStop(access, "wilco@pbs"), Is.Not.Null, "l'utilisateur du jeton est une autre identité");
            });
        }

        void MissingTaskStop_WhenSysModifyGrantedOrRightsUnread_ShouldLetTheStopThrough()
        {
            var granted = Access(PbsPrivileges.Evaluate(["backups"], path => path == "/system/tasks" ? new HashSet<string>(_Audit) { "Sys.Modify" } : _Audit));
            var unread = Access(PbsPrivileges.Evaluate(["backups"], _ => _None)) with { PermissionsRead = false };

            Assert.Multiple(() =>
            {
                Assert.That(PbsPrivileges.MissingTaskStop(granted, "bkp@pbs"), Is.Null);
                Assert.That(PbsPrivileges.MissingTaskStop(unread, "bkp@pbs"), Is.Null, "droits non lus : PBS tranchera");
                Assert.That(PbsPrivileges.MissingTaskStop(null, "bkp@pbs"), Is.Null);
            });
        }

        void MissingAction_WhenPermissionsNotRead_ShouldLetPbsDecide()
        {
            var access = Access(PbsPrivileges.Evaluate(["backups"], _ => _None)) with { PermissionsRead = false };

            Assert.Multiple(() =>
            {
                Assert.That(PbsPrivileges.MissingAction(access, "backups", PbsPrivileges.DatastoreModify), Is.Null);
                Assert.That(PbsPrivileges.MissingAction(null, "backups", PbsPrivileges.DatastoreModify), Is.Null);
            });
        }

        void PveRolePrivilegesFor_WhenVersionIsGiven_ShouldPickTheAgentPrivilege(int? major, string expected, string absent)
        {
            var privileges = TokenCommands.PveRolePrivilegesFor(major);

            Assert.Multiple(() =>
            {
                Assert.That(privileges, Does.Contain(expected));
                Assert.That(privileges, Does.Not.Contain(absent));
            });
        }

        void PveScript_WhenManage_ShouldMatchTheGuideScriptWithoutTheLaboRole()
        {
            var script = TokenCommands.PveScript("robot@pam", "wilco", PveTokenAccess.Manage);

            Assert.Multiple(() =>
            {
                Assert.That(script, Is.EqualTo(TokenCommands.PveScript("robot@pam!wilco")));
                Assert.That(script, Does.Not.Contain("/pool/"));
            });
        }

        void PveScript_WhenManageAndLabo_ShouldAddTheLaboRoleOnItsPool()
        {
            var script = TokenCommands.PveScript("robot", "wilco", PveTokenAccess.ManageAndLabo, "lab");

            Assert.Multiple(() =>
            {
                Assert.That(script, Does.Contain("pveum aclmod / -user 'robot@pve' -role Wilco"));
                Assert.That(script, Does.Contain("pveum aclmod '/pool/lab' -user 'robot@pve' -role WilcoLabo"));
            });
        }

        void PveScript_WhenUserOrTokenNameIsInvalid_ShouldRefuseIt(string user, string name)
        {
            Assert.Multiple(() =>
            {
                Assert.That(TokenCommands.PveTokenError(user, name), Is.Not.Null);
                Assert.Throws<ArgumentException>(() => TokenCommands.PveScript(user, name, PveTokenAccess.Manage));
            });
        }

        void UserOfAndTokenNameOf_ShouldSplitOnTheBang(string tokenId, string user, string name) =>
            Assert.Multiple(() =>
            {
                Assert.That(TokenCommands.UserOf(tokenId), Is.EqualTo(user));
                Assert.That(TokenCommands.TokenNameOf(tokenId), Is.EqualTo(name));
            });

        void Summary_WhenStatusAndTasksMissing_ShouldNameTheTokenWhatAndWhichPrivilege()
        {
            var checks = PbsPrivileges.Evaluate(["backups"], path => path.StartsWith("/datastore", StringComparison.Ordinal) ? _Audit : _None);

            var summary = PbsPrivileges.Summary(Token, checks);

            Assert.That(summary, Does.StartWith($"Le jeton « {Token} » ne voit pas l'état du serveur")
                .And.Contain("il lui manque Sys.Audit sur /system/status, Sys.Audit sur /system/tasks"));
        }

        void PveScript_WhenApplicationNameHasAnApostrophe_ShouldQuoteTheCommentForEveryAccess()
        {
            using var _ = AppIdentity.Use("L'outil");

            foreach (var access in Enum.GetValues<PveTokenAccess>())
                Assert.That(TokenCommands.PveScript("robot", "wilco", access), Does.Contain("--comment 'L'\\''outil jeton-auto'"), access.ToString());
        }

        void Evaluate_WhenNoDatastoreKnown_ShouldCheckTheDatastoreRoot()
        {
            var checks = PbsPrivileges.Evaluate([], _ => _None);

            Assert.That(checks.Where(c => c.Privilege == "Datastore.Audit").Select(c => c.Path), Is.EqualTo(new[] { "/datastore" }));
        }

        void PbsFix_WhenOnlyActionsMissing_ShouldOnlyProposeDatastoreAdmin()
        {
            var commands = TokenCommands.PbsFix(Token, PbsPrivileges.Evaluate(["backups"], _ => _Audit));

            Assert.That(commands.Where(c => !c.StartsWith('#')), Has.None.Contains(" / Audit").And.Some.Contains("DatastoreAdmin"));
        }

        void MissingAction_WhenOnlyTheDatastoreRootWasChecked_ShouldUseIt()
        {
            var access = Access(PbsPrivileges.Evaluate([], _ => _Audit));

            Assert.That(PbsPrivileges.MissingAction(access, "backups", PbsPrivileges.DatastoreVerify)?.Path, Is.EqualTo("/datastore"));
        }

        void PbsFix_WhenNothingMissing_ShouldBeEmpty()
        {
            var all = new HashSet<string>(_Audit) { "Datastore.Modify", "Datastore.Verify", "Sys.Modify" };

            Assert.That(TokenCommands.PbsFix(Token, PbsPrivileges.Evaluate(["backups"], _ => all)), Is.Empty);
        }

        void PveLaboScript_ShouldRewriteTheRoleWhenItExists() =>
            Assert.That(TokenCommands.PveLaboScript("robot@pve!wilco", "lab"), Does.Contain("pveum role modify WilcoLabo --privs").And.Contain("|| pveum role add WilcoLabo --privs"));

        void PveTokenIdOf_WhenUserWithOrWithoutRealm_ShouldDefaultToPve(string user, string expected) =>
            Assert.That(TokenCommands.PveTokenIdOf(user, "wilco"), Is.EqualTo(expected));
    }

    private static PbsAccessDto Access(IReadOnlyList<PbsPrivilegeCheckDto> checks) => new() { TokenId = Token, PermissionsRead = true, Checks = checks };
}

/// <summary>Token scripts: strict identifier, always between apostrophes, token presence compared exactly.</summary>
[TestFixture]
public sealed class TokenCommandsInjectionTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("""Scripts_WhenTheTokenIdCarriesShellCharacters_ShouldProduceNoCommand ("x;reboot@pve!wilco")""", () => Scripts_WhenTheTokenIdCarriesShellCharacters_ShouldProduceNoCommand("x;reboot@pve!wilco")),
            ("""Scripts_WhenTheTokenIdCarriesShellCharacters_ShouldProduceNoCommand ("$(reboot)@pve!wilco")""", () => Scripts_WhenTheTokenIdCarriesShellCharacters_ShouldProduceNoCommand("$(reboot)@pve!wilco")),
            ("""Scripts_WhenTheTokenIdCarriesShellCharacters_ShouldProduceNoCommand ("robot@pve!wil$(id)")""", () => Scripts_WhenTheTokenIdCarriesShellCharacters_ShouldProduceNoCommand("robot@pve!wil$(id)")),
            ("""Scripts_WhenTheTokenIdCarriesShellCharacters_ShouldProduceNoCommand ("a`id`@pve!wilco")""", () => Scripts_WhenTheTokenIdCarriesShellCharacters_ShouldProduceNoCommand("a`id`@pve!wilco")),
            ("""Scripts_WhenTheTokenIdCarriesShellCharacters_ShouldProduceNoCommand ("robot@pve;id!wilco")""", () => Scripts_WhenTheTokenIdCarriesShellCharacters_ShouldProduceNoCommand("robot@pve;id!wilco")),
            ("PveScript_WhenSafe_ShouldQuoteTheUserAndTheTokenName", PveScript_WhenSafe_ShouldQuoteTheUserAndTheTokenName),
            ("PveScript_ShouldCompareTheFirstColumnExactly", PveScript_ShouldCompareTheFirstColumnExactly));

        void Scripts_WhenTheTokenIdCarriesShellCharacters_ShouldProduceNoCommand(string tokenId)
        {
            string[] scripts = [TokenCommands.PveScript(tokenId), TokenCommands.PveLaboScript(tokenId),
                TokenCommands.PbsScript(tokenId), TokenCommands.PbsCheck(tokenId)];

            Assert.Multiple(() =>
            {
                Assert.That(TokenCommands.IsSafeTokenId(tokenId), Is.False);
                Assert.That(scripts, Has.None.Contain("reboot").And.None.Contain("id)"));
            });
        }

        void PveScript_WhenSafe_ShouldQuoteTheUserAndTheTokenName()
        {
            var script = TokenCommands.PveScript("robot.1@pve!wilco-2");

            Assert.Multiple(() =>
            {
                Assert.That(TokenCommands.IsSafeTokenId("robot.1@pve!wilco-2"), Is.True);
                Assert.That(script, Does.Contain("pveum user token add 'robot.1@pve' 'wilco-2' --privsep 0"));
                Assert.That(script, Does.Contain("pveum aclmod / -user 'robot.1@pve' -role"));
            });
        }

        void PveScript_ShouldCompareTheFirstColumnExactly()
        {
            var guard = TokenCommands.PveScript("robot@pve!wilco").Split('\n').Single(l => l.StartsWith("if pveum user token list", StringComparison.Ordinal));

            Assert.Multiple(() =>
            {
                Assert.That(guard, Does.Contain("--noborder --noheader").And.Contain("awk '{print $1}'").And.Contain("grep -qxF -- 'wilco'"),
                    "« wilco-old » ne compte pas pour « wilco »");
                Assert.That(guard, Does.Not.Contain("grep -qw"));
            });
        }
    }
}
