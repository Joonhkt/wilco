using Entities.Constants;
using Entities.Services;
using Wilco.Connecteur.Identite;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class IdentityPrepTests
{
    // Root commands of the preparation, with the trial role wilco-support-client and WilcoProvScope; PO's choice, "Yes, bounded":
    // WilcoProvScope = Permissions.Modify only, on /pool, /vms, /storage, /sdn and /nodes.
    private static readonly string[] _Proven =
    [
        "pvesh create /access/domains --realm wilco --type openid --issuer-url https://wilco-ferme.invalid --client-id wilco-ferme --autocreate 0",
        "pvesh create /access/groups --groupid wilco-portee --comment \"Portées fines, sans ACL\"",
        "pvesh create /access/roles --roleid wilco-support-client --privs VM.Audit,VM.Snapshot,Pool.Audit",
        "pvesh create /access/roles --roleid WilcoProvRealm --privs Realm.AllocateUser",
        "pvesh create /access/roles --roleid WilcoProvGroup --privs User.Modify",
        "pvesh create /access/roles --roleid WilcoProvScope --privs Permissions.Modify",
        "pvesh create /access/users --userid wilco-provision@pve",
        "pvesh set /access/acl --path /access/realm/wilco --users wilco-provision@pve --roles WilcoProvRealm --propagate 0",
        "pvesh set /access/acl --path /access/groups/wilco-portee --users wilco-provision@pve --roles WilcoProvGroup --propagate 0",
        "pvesh set /access/acl --path /pool --users wilco-provision@pve --roles WilcoProvScope --propagate 1",
        "pvesh set /access/acl --path /vms --users wilco-provision@pve --roles WilcoProvScope --propagate 1",
        "pvesh set /access/acl --path /storage --users wilco-provision@pve --roles WilcoProvScope --propagate 1",
        "pvesh set /access/acl --path /sdn --users wilco-provision@pve --roles WilcoProvScope --propagate 1",
        "pvesh set /access/acl --path /nodes --users wilco-provision@pve --roles WilcoProvScope --propagate 1",
        "pvesh create /access/users/wilco-provision@pve/token/provision --privsep 0"
    ];

    private static IReadOnlyList<IdentityPrepRole> BuiltIns() =>
        [.. FunctionCatalog.BuiltInRoles.Select(r => new IdentityPrepRole(r.Id, r.Name, r.Functions))];

    [Test]
    public void Build_WhenLaboLikeConfig_ShouldGiveTheCommandsProvenAtTheLaboInTheirOrder()
    {
        var lines = IdentityPrep.Build([new IdentityPrepGroup("wilco-support-client", "Support client", ["VM.Audit", "VM.Snapshot", "Pool.Audit"], "/", true)]);
        var commands = lines.Select(l => l.Command).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(commands.Where(_Proven.Contains), Is.EqualTo(_Proven), "toutes les commandes prouvées, dans cet ordre");
            Assert.That(commands, Does.Contain("pvesh set /access/acl --path / --groups wilco-support-client --roles wilco-support-client --propagate 1"));
            Assert.That(commands, Does.Contain("pvesh set /access/acl --path /access/groups/wilco-support-client --users wilco-provision@pve --roles WilcoProvGroup --propagate 0"));
            Assert.That(commands[^1], Is.EqualTo("pveum acl list | grep wilco"), "le contrôle à la fin");
            Assert.That(commands[^2], Is.EqualTo(_Proven[^1]), "le jeton juste avant le contrôle");
        });
    }

    [Test]
    public void Build_WhenRolesOfWilco_ShouldFillEveryValueCommentEachCommandAndGiveEveryGroupItsAcl()
    {
        var groups = IdentityPrep.Groups([.. BuiltIns(), new IdentityPrepRole("Exploitation", "Exploitation\nrm -rf /", [Capabilities.VmPower]),
            new IdentityPrepRole("Labo", "Labo perso", [Capabilities.VmPower])]);
        var lines = IdentityPrep.Build(groups);
        var script = IdentityPrep.Script(lines);
        var expected = Profiles.All.Where(p => p != Profiles.Bloque).Select(p => ProxmoxIdentityRules.GroupFor(p)!)
            .Concat(ProxmoxIdentityRules.AssumedAccounts.Select(a => ProxmoxIdentityRules.GroupFor(a.Profile)!)).Append("wilco-exploitation").ToList();

        Assert.Multiple(() =>
        {
            Assert.That(script, Does.Not.Contain("<").And.Not.Contain(">"), "aucune valeur à remplir");
            Assert.That(script.Split('\n'), Has.Length.EqualTo(lines.Count * 2), "un nom de rôle ne casse jamais le bloc");
            Assert.That(lines.Select(l => l.Comment), Has.All.StartWith("# "));
            Assert.That(groups.Select(g => g.Group), Is.EquivalentTo(expected), "un groupe par profil qui écrit et par compte assumé, une seule fois");
            foreach (var group in expected)
                Assert.That(lines.Select(l => l.Command), Does.Contain($"pvesh set /access/acl --path /access/groups/{group} --users wilco-provision@pve --roles WilcoProvGroup --propagate 0"));
            Assert.That(groups.Single(g => g.Group == "wilco-labo").Path, Is.EqualTo("/pool/" + ClientRules.LaboPool));
            Assert.That(groups.Single(g => g.Group == "wilco-developpeur").Path, Is.EqualTo("/pool/" + ClientRules.LaboPool), "un profil du seul labo");
            Assert.That(groups.Single(g => g.Group == "wilco-direction").Privileges, Is.Empty, "pas de droit Proxmox, pas d'ACL");
            var support = groups.Single(g => g.Group == "wilco-support-client");
            Assert.That(support.Privileges, Does.Not.Contain("VM.Allocate"), "les droits du labo ne vont pas sur /");
            Assert.That(lines.Select(l => l.Command), Does.Contain("pvesh set /access/acl --path /pool/labo --groups wilco-support-client --roles wilco-support-client-labo --propagate 1"));
            Assert.That(script, Does.Not.Contain("--groups wilco-direction"));
        });
    }

    [Test]
    public void Groups_WhenAnyRole_ShouldNeverGrantForbiddenPrivilegesAndShareTheCheckedConstants()
    {
        var groups = IdentityPrep.Groups(BuiltIns());

        Assert.Multiple(() =>
        {
            Assert.That(ProxmoxIdentityRules.ForbiddenPrivileges, Is.SameAs(IdentityPrep.ForbiddenPrivileges), "la préparation et le contrôle des groupes lisent la même liste");
            Assert.That(ProxmoxIdentityRules.ProvisioningTokenId, Is.EqualTo(IdentityPrep.ProvisioningTokenId));
            Assert.That(groups.SelectMany(g => g.Privileges.Concat(g.LaboPrivileges)), Has.None.AnyOf([.. IdentityPrep.ForbiddenPrivileges]));
            Assert.That(IdentityPrep.ScopePrivileges, Is.EqualTo(new[] { "Permissions.Modify" }), "PO : le compte de création, seul");
            Assert.That(IdentityPrep.ScopePaths, Is.EqualTo(new[] { "/pool", "/vms", "/storage", "/sdn", "/nodes" }), "jamais / ni /access");
            Assert.That(groups.Single(g => g.Group == "wilco-admin-infra").FineScope, Is.False, "Admin infra ne se donne jamais sur une portée fine");
            Assert.That(() => IdentityPrep.Build([new IdentityPrepGroup("wilco-x", "x", ["Sys.Modify"], "/", false)]), Throws.ArgumentException);
            Assert.That(() => IdentityPrep.Build([new IdentityPrepGroup("wilco-x; rm", "x", [], "/", false)]), Throws.ArgumentException);
        });
    }
}
