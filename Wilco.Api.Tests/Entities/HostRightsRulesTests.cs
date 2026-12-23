using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Check rights" of a host: node, Docker host, PBS; rights required per function → verdict, without a secret.</summary>
[TestFixture]
public sealed class HostRightsRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 5, 9, 0, 0, TimeSpan.Zero);
    private static readonly string[] _All = ["Sys.Audit", "Sys.Syslog", "Sys.Modify", "Sys.Console", "Sys.PowerMgmt"];

    private static NodeKeyProbe Joined(int? version) => new()
    {
        HasKey = true, Pinned = true, Accepted = true, ScriptVersion = version, InstallCommand = "cat > /usr/local/sbin/wilco-maint <<'WILCO'"
    };

    private static TokenRightState StateOf(HostRightsDto dto, HostRightFunction f) => dto.Checks.Single(c => c.Function == f).State;

    [Test]
    public void Rules_WhenHostsAreChecked_ShouldGiveEachFunctionItsVerdictAndFix() => Scenarios.Run(
        ("nœud complet : tout vert, contrôle sur /nodes/pve1", () =>
        {
            var dto = HostRightsRules.Node("wilco@pve!app", "pve1", _All.ToHashSet(), _All.ToHashSet(), Joined(NodeSshRules.ScriptVersion), _Now);
            Assert.That(dto.Percent, Is.EqualTo(100));
            Assert.That(dto.FixCommands, Is.Empty);
            Assert.That(dto.CheckCommand, Does.Contain("--path /nodes/pve1"));
        }),
        ("nœud masqué (comme FakePve : Sys.Modify et Sys.PowerMgmt seuls) : lectures et shell impossibles, une commande sur le rôle lu dans l'ACL", () =>
        {
            PveAclEntry[] acl = [new("/", "user", "wilco@pve", "Wilco-2"), new("/", "user", "autre@pve", "Wilco")];
            var dto = HostRightsRules.Node("wilco@pve!app", "pve2", new HashSet<string> { "Sys.Modify", "Sys.PowerMgmt" }, _All.ToHashSet(),
                Joined(NodeSshRules.ScriptVersion), _Now, acl);
            var unread = HostRightsRules.Node("wilco@pve!app", "pve2", new HashSet<string> { "Sys.Modify", "Sys.PowerMgmt" }, _All.ToHashSet(),
                Joined(NodeSshRules.ScriptVersion), _Now);
            Assert.That(unread.FixCommands, Is.Not.Empty.And.All.StartsWith("pveum role modify <rôle> --append 1 "),
                "ACL illisible : jamais « Wilco » deviné");
            Assert.That(StateOf(dto, HostRightFunction.NodeStatus), Is.EqualTo(TokenRightState.Missing));
            Assert.That(StateOf(dto, HostRightFunction.NodeShell), Is.EqualTo(TokenRightState.Missing));
            Assert.That(StateOf(dto, HostRightFunction.NodeReboot), Is.EqualTo(TokenRightState.Granted));
            var status = dto.Checks.Single(c => c.Function == HostRightFunction.NodeStatus);
            Assert.That(status.Path, Is.EqualTo("/nodes/pve2"));
            Assert.That(status.Fix, Is.EqualTo(new[] { "pveum role modify Wilco-2 --append 1 --privs \"Sys.Audit\"" }), "rôle du jeton, jamais celui d'un autre");
        }),
        ("rôle intégré du jeton (PVEAuditor) → jamais modifié, rôle Wilco créé à côté", () =>
        {
            PveAclEntry[] acl = [new("/", "user", "wilco@pve", "PVEAuditor")];
            var dto = HostRightsRules.Node("wilco@pve!app", "pve2", new HashSet<string> { "Sys.Modify" }, _All.ToHashSet(), Joined(NodeSshRules.ScriptVersion), _Now, acl);
            Assert.That(dto.FixCommands, Is.Not.Empty);
            Assert.That(dto.FixCommands, Has.None.Contains("PVEAuditor"));
            Assert.That(dto.FixCommands, Has.Some.StartsWith("pveum role add Wilco "));
        }),
        ("nœud : chemin illisible → non vérifié, jamais rouge", () =>
        {
            var dto = HostRightsRules.Node("wilco@pve!app", "pve1", null, null, Joined(NodeSshRules.ScriptVersion), _Now);
            Assert.That(dto.Checks.Where(c => c.Family == HostRightFamily.Token).Select(c => c.State), Is.All.EqualTo(TokenRightState.Unverified));
        }),
        ("clé : hôte pas encore joint → pas d'essai, commande d'installation", () =>
        {
            var dto = HostRightsRules.Node("t", "pve1", _All.ToHashSet(), _All.ToHashSet(), new NodeKeyProbe { HasKey = true, InstallCommand = "install" }, _Now);
            var pinned = dto.Checks.Single(c => c.Function == HostRightFunction.KeyHostPinned);
            Assert.That(pinned.State, Is.EqualTo(TokenRightState.Missing));
            Assert.That(pinned.Fix, Is.EqualTo(new[] { "install" }));
            Assert.That(dto.Checks.Any(c => c.Function == HostRightFunction.KeyAccepted), Is.False);
        }),
        ("clé : script trop ancien pour se mettre à jour → à recoller ; un peu ancien → orange", () =>
        {
            var old = HostRightsRules.Node("t", "pve1", _All.ToHashSet(), _All.ToHashSet(), Joined(1), _Now);
            Assert.That(StateOf(old, HostRightFunction.KeyScript), Is.EqualTo(TokenRightState.Missing));
            var behind = HostRightsRules.Node("t", "pve1", _All.ToHashSet(), _All.ToHashSet(), Joined(NodeSshRules.ScriptVersion - 1), _Now);
            Assert.That(StateOf(behind, HostRightFunction.KeyScript), Is.EqualTo(TokenRightState.Partial));
            Assert.That(StateOf(behind, HostRightFunction.KeyRestricted), Is.EqualTo(TokenRightState.Granted));
        }),
        ("clé : la réponse n'est pas celle du script → pas limitée au script", () =>
        {
            var dto = HostRightsRules.Node("t", "pve1", _All.ToHashSet(), _All.ToHashSet(), Joined(null), _Now);
            Assert.That(StateOf(dto, HostRightFunction.KeyRestricted), Is.EqualTo(TokenRightState.Missing));
        }),
        ("Docker : sortie de la sonde simulée → tout vert, registre absent non listé", () =>
        {
            var probe = HostRightsRules.ParseDocker("user=dock\ngroups=dock docker\nsocket=ok\ncompose=ok\nbuildx=ok\ndir=rw\nregistry=no");
            var dto = HostRightsRules.Docker("dock", "10.0.0.5", 22, "/opt/stacks", "ssh-ed25519 AAAA wilco", probe, _Now);
            Assert.That(dto.Percent, Is.EqualTo(100));
            Assert.That(dto.Subject, Is.EqualTo("dock@10.0.0.5:22"));
            Assert.That(dto.Checks.Any(c => c.Function == HostRightFunction.DockerRegistry), Is.False);
        }),
        ("Docker : compte hors du groupe docker, dossier absent → usermod et mkdir, jamais de secret", () =>
        {
            var probe = HostRightsRules.ParseDocker("user=dock\nsocket=no\ncompose=ok\nbuildx=no\ndir=none\nregistry=yes");
            var dto = HostRightsRules.Docker("dock", "h", 22, "/opt/stacks", "ssh-ed25519 AAAA wilco", probe, _Now);
            Assert.That(StateOf(dto, HostRightFunction.DockerList), Is.EqualTo(TokenRightState.Missing));
            Assert.That(StateOf(dto, HostRightFunction.DockerRegistry), Is.EqualTo(TokenRightState.Granted));
            Assert.That(dto.FixCommands, Does.Contain("sudo usermod -aG docker dock"));
            Assert.That(dto.FixCommands, Does.Contain("sudo mkdir -p '/opt/stacks' && sudo chown dock '/opt/stacks'"));
            Assert.That(dto.FixCommands, Does.Contain("sudo apt-get install -y docker-buildx-plugin"));
        }),
        ("Docker : pas de connexion → la clé à poser, le reste non vérifié", () =>
        {
            var dto = HostRightsRules.Docker("dock", "h", 22, "/opt/stacks", "ssh-ed25519 AAAA wilco", HostRightsRules.ParseDocker("Permission denied"), _Now);
            Assert.That(StateOf(dto, HostRightFunction.DockerReach), Is.EqualTo(TokenRightState.Missing));
            Assert.That(StateOf(dto, HostRightFunction.DockerCompose), Is.EqualTo(TokenRightState.Unverified));
            Assert.That(dto.FixCommands.Single(), Does.Contain("usermod -aG docker dock"));
        }),
        ("Docker : la sonde est en lecture seule et ne lit que la présence des identifiants", () =>
        {
            var script = HostRightsRules.DockerProbe("/opt/stacks").Script;
            Assert.That(script, Does.Not.Contain("cat ").And.Not.Contain("rm ").And.Not.Contain("sudo"));
            Assert.That(script, Does.Contain("grep -qsE"));
        }),
        ("PBS : diagnostic → facultatif orange, obligatoire rouge avec les commandes", () =>
        {
            var access = new PbsAccessDto
            {
                TokenId = "wilco@pbs!app", PermissionsRead = true, FixCommands = ["proxmox-backup-manager acl update /datastore DatastoreAudit"],
                Checks =
                [
                    new PbsPrivilegeCheckDto { Function = "Contenu", Path = "/datastore", Privilege = "Datastore.Audit", Granted = false },
                    new PbsPrivilegeCheckDto { Function = "Purger", Path = "/datastore", Privilege = "Datastore.Prune", Granted = false, Optional = true },
                    new PbsPrivilegeCheckDto { Function = "État", Path = "/system/status", Privilege = "Sys.Audit", Granted = true }
                ]
            };
            var dto = HostRightsRules.Pbs(access, _Now);
            Assert.That(dto.Checks.Select(c => c.State), Is.EqualTo(new[] { TokenRightState.Missing, TokenRightState.Partial, TokenRightState.Granted }));
            Assert.That(dto.FixCommands, Is.EqualTo(access.FixCommands));
            Assert.That(dto.Checks[0].Label, Is.EqualTo("Contenu"));
        }));
}
