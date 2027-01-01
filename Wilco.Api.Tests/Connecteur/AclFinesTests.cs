using System.Globalization;
using System.Net;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Connecteur.Coffre;
using Wilco.Connecteur.Identite;
using Wilco.Connecteur.Proxmox;
using Wilco.Contrats;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Connecteur;

/// <summary>
///     Fine-grained rights per path, bounded: a person with no right on the whole datacenter goes into <c>wilco-portee</c>
///     (no ACL on /) and gets their profile's role on their objects only; the creation token only sets <c>wilco-*</c> roles on
///     <c>@wilco</c> accounts, under /pool, /vms, /storage, /sdn and /nodes.
/// </summary>
[TestFixture]
public sealed class AclFinesTests
{
    private const string Dc = "dc1";
    private const string Marie = "marie@corp.example.com@wilco";
    private const string Operateur = "wilco-operateur-infra";
    private const string Ressources = "wilco-ressources";
    private static readonly DateTimeOffset _Now = new(2026, 11, 13, 9, 0, 0, TimeSpan.Zero);

    private static readonly ProxmoxPerson _Person = new(ProxmoxPersonKind.Entra, "oid-m", "marie@corp.example.com", true, ["g1"], "oid-m");

    private static AssignmentDto Right(string profile, ScopeType scope, string? scopeId) =>
        new() { PrincipalType = PrincipalType.Group, PrincipalId = "g1", Profile = profile, ScopeType = scope, ScopeId = scopeId };

    private static ObjectGroupMemberDto Member(ObjectMemberType type, string id) => new() { Type = type, Id = id };

    private static ProxmoxReach Reach(params ObjectGroupDto[] groups) =>
        new(groups.ToDictionary(g => g.Id, StringComparer.Ordinal),
            IdentityPrep.Groups(FunctionCatalog.BuiltInRoles.Select(r => new IdentityPrepRole(r.Id, r.Name, r.Functions))).ToDictionary(g => g.Group, StringComparer.Ordinal),
            [new ProxmoxWishBuilder.ClientAccount("acme", Dc, "acme-prod", true), new ProxmoxWishBuilder.ClientAccount("beta", "dc2", "beta", true)],
            new Dictionary<string, string> { ["env-1"] = Dc, ["env-2"] = "dc2" });

    private static ProxmoxIdentityWish Wish(ProxmoxReach reach, params AssignmentDto[] rights) => ProxmoxWishBuilder.Build([_Person], rights, Dc, reach).Single();

    private static (string, string)[] AclsOf(ProxmoxIdentityWish wish) => [.. (wish.Acls ?? []).Select(a => (a.Path, a.Role))];

    // ---- wishes (pure core)

    [Test]
    public void Build_WhenPersonIsScopedToAPool_ShouldGiveNoProfileGroupAndOnlyThePoolAcl()
    {
        var wish = Wish(Reach(), Right(Profiles.OperateurInfra, ScopeType.Pool, "dc1/web"));

        Assert.Multiple(() =>
        {
            Assert.That(wish.Profile, Is.Null, "jamais le groupe du profil, dont l'ACL est sur /");
            Assert.That(AclsOf(wish), Is.EqualTo(new[] { ("/pool/web", Operateur) }));
            Assert.That(ProxmoxIdentityRules.WantedGroup(wish), Is.EqualTo("wilco-portee"));
        });
    }

    [Test]
    public void Build_WhenPersonIsInAnObjectGroup_ShouldGiveAclsOnlyOnTheExpandedObjectsOfThisDatacenter()
    {
        var inner = new ObjectGroupDto { Id = "inner", Name = "inner", Members = [Member(ObjectMemberType.Template, "dc1/9000"), Member(ObjectMemberType.Vm, "dc2/200")] };
        var outer = new ObjectGroupDto
        {
            Id = "outer", Name = "outer",
            Members =
            [
                Member(ObjectMemberType.Pool, "dc1/web"), Member(ObjectMemberType.Vm, "dc1/104"), Member(ObjectMemberType.Storage, "dc1/ceph-vm"),
                Member(ObjectMemberType.Network, "dc1/zone1/vnet1"), Member(ObjectMemberType.Network, "dc1/localnetwork/vmbr0/20"),
                Member(ObjectMemberType.Node, "dc1/pve-1"), Member(ObjectMemberType.Iso, "dc1/local:iso/debian.iso"), Member(ObjectMemberType.DockerHost, "dc1/130"),
                Member(ObjectMemberType.PbsServer, "pbs1"), Member(ObjectMemberType.Group, "inner"), Member(ObjectMemberType.Pool, "dc2/web")
            ]
        };

        var wish = Wish(Reach(outer, inner), Right(Profiles.OperateurInfra, ScopeType.Group, "outer"));

        Assert.Multiple(() =>
        {
            Assert.That(wish.Profile, Is.Null);
            Assert.That(AclsOf(wish), Is.EquivalentTo(new[]
            {
                ("/pool/web", Operateur), ("/vms/104", Operateur), ("/vms/130", Operateur), ("/vms/9000", Operateur), ("/storage/ceph-vm", Ressources),
                ("/storage/local", Ressources), ("/sdn/zones/zone1/vnet1", Operateur), ("/sdn/zones/localnetwork/vmbr0/20", Operateur), ("/nodes/pve-1", Operateur)
            }), "rien d'un autre datacenter, rien pour PBS ; stockage où le profil écrit : le rôle réduit ; réseau où il n'écrit pas : son rôle");
        });
    }

    [Test]
    public void Build_WhenClientLaboOrLaboEnvironment_ShouldUseTheClientPoolAndTheLaboPoolWithTheLaboRole()
    {
        var envs = new ObjectGroupDto { Id = "envs", Name = "envs", Members = [Member(ObjectMemberType.LaboEnvironment, "env-1"), Member(ObjectMemberType.LaboEnvironment, "env-2")] };
        var reach = Reach(envs);

        Assert.Multiple(() =>
        {
            Assert.That(AclsOf(Wish(reach, Right(Profiles.OperateurInfra, ScopeType.Client, "acme"))), Is.EqualTo(new[] { ("/pool/acme-prod", Operateur) }));
            Assert.That(AclsOf(Wish(reach, Right(Profiles.OperateurInfra, ScopeType.Client, "beta"))), Is.Empty, "client d'un autre datacenter");
            Assert.That(AclsOf(Wish(reach, Right(Profiles.SupportClient, ScopeType.Labo, null))), Is.EqualTo(new[] { ("/pool/labo", "wilco-support-client-labo") }));
            Assert.That(AclsOf(Wish(reach, Right(Profiles.SupportClient, ScopeType.Group, "envs"))), Is.EqualTo(new[] { ("/pool/labo", "wilco-support-client-labo") }),
                "un environnement de ce datacenter : son pool du labo seulement");
            Assert.That(AclsOf(Wish(reach, Right(Profiles.Developpeur, ScopeType.Labo, null))), Is.EqualTo(new[] { ("/pool/labo", "wilco-developpeur") }),
                "profil du seul labo : son rôle de groupe, qui ne vaut que là");
        });
    }

    [Test]
    public void Build_WhenAdminInfraIsGivenOnAGroupOfPools_ShouldGiveItsRoleOnThosePoolsOnly()
    {
        var pools = new ObjectGroupDto { Id = "pools", Name = "pools", Members = [Member(ObjectMemberType.Pool, "dc1/web"), Member(ObjectMemberType.Pool, "dc1/db")] };

        var wish = Wish(Reach(pools), Right(Profiles.AdminInfra, ScopeType.Group, "pools"));

        Assert.Multiple(() =>
        {
            Assert.That(wish.Profile, Is.Null);
            Assert.That(AclsOf(wish), Is.EqualTo(new[] { ("/pool/db", "wilco-admin-infra"), ("/pool/web", "wilco-admin-infra") }));
        });
    }

    // On a storage or a network, the reduced role (use, not administer) replaces the profile's role, and nowhere else.
    [Test]
    public void Acls_WhenAStorageOrNetworkCarriesTheProfileRole_ShouldSwapItForTheReducedRoleThereOnly()
    {
        var storage = new ObjectGroupDto { Id = "st", Name = "st", Members = [Member(ObjectMemberType.Storage, "dc1/ceph-vm")] };
        var reader = Wish(Reach(storage), Right(Profiles.LectureInfra, ScopeType.Group, "st"));
        var snapshot = new ProxmoxAclSnapshot([new ProxmoxAclEntry("/storage/ceph-vm", "user", Marie, Operateur), new ProxmoxAclEntry("/pool/web", "user", Marie, Operateur)],
            new Dictionary<string, IReadOnlyCollection<string>> { [Operateur] = ["VM.PowerMgmt"], [Ressources] = IdentityPrep.ResourcesPrivileges.ToList() });
        var widened = new ProxmoxAclSnapshot([], new Dictionary<string, IReadOnlyCollection<string>> { [Ressources] = ["Datastore.AllocateSpace", "Datastore.Allocate"] });
        var wish = Fine(("/storage/ceph-vm", Ressources), ("/pool/web", Operateur), ("/vms/104", Ressources));
        bool Guard(string path) => ProvisionnementPaths.Autorise(HttpMethod.Put, "access/acl",
            [F("path", path), F("users", Marie), F("roles", Ressources), F("propagate", ProxmoxIdentityRules.AclPropagate(path))]);

        Assert.Multiple(() =>
        {
            Assert.That(AclsOf(reader), Is.EqualTo(new[] { ("/storage/ceph-vm", "wilco-lecture-infra") }), "un profil qui n'y fait que lire garde son rôle");
            Assert.That(Steps(ProxmoxIdentityRules.Acls([wish], [], snapshot)), Is.EqualTo(new[]
            {
                (ProxmoxIdentityActionKind.GrantAcl, Marie, (string?)"/storage/ceph-vm", (string?)Ressources),
                (ProxmoxIdentityActionKind.RevokeAcl, Marie, (string?)"/storage/ceph-vm", (string?)Operateur)
            }), "rôle complet remplacé au passage suivant ; jamais le rôle réduit sur une VM");
            Assert.That(ProxmoxIdentityRules.Acls([wish], [], widened), Is.Empty, "rôle réduit élargi à la main : rien n'est posé");
            Assert.That(ProxmoxIdentityRules.AuditAccounts(widened).Select(i => (i.Group, i.Detail)), Is.EqualTo(new[] { (Ressources, "Datastore.Allocate") }));
            Assert.That(new[] { "/storage", "/storage/ceph-vm", "/sdn/zones", "/sdn/zones/zone1/vnet1" }.Where(p => !Guard(p)), Is.Empty);
            Assert.That(new[] { "/pool/web", "/vms/104", "/nodes/pve-1" }.Where(Guard), Is.Empty, "garde : le rôle réduit sur /storage et /sdn seulement");
            Assert.That(ProxmoxIdentityRules.IsGroupAllowed(Ressources), Is.False, "jamais un groupe de personnes");
        });
    }

    // Read on the datacenter + operator on a group: the profile group AND the ACLs of the stronger one, otherwise Proxmox refuses.
    [Test]
    public void Build_WhenARightCoversTheDatacenterOrIsBlocked_ShouldAddOnlyStrongerFineAcls()
    {
        var group = new ObjectGroupDto { Id = "G", Name = "G", Members = [Member(ObjectMemberType.Pool, "dc1/web"), Member(ObjectMemberType.Storage, "dc1/ceph-vm")] };
        var reader = Right(Profiles.LectureInfra, ScopeType.Datacenter, Dc);
        var stronger = Wish(Reach(group), reader, Right(Profiles.OperateurInfra, ScopeType.Group, "G"));
        var same = Wish(Reach(group), reader, Right(Profiles.LectureInfra, ScopeType.Group, "G"));
        var pool = Right(Profiles.AdminInfra, ScopeType.Pool, "dc1/web");
        var blocked = Wish(Reach(), Right(Profiles.Bloque, ScopeType.All, null), pool);
        var noRole = Wish(Reach(), Right(Profiles.Direction, ScopeType.Pool, "dc1/web"));
        var snapshot = new ProxmoxAclSnapshot([], new Dictionary<string, IReadOnlyCollection<string>>
            { [Operateur] = ["VM.PowerMgmt"], [Ressources] = IdentityPrep.ResourcesPrivileges.ToList() });

        Assert.Multiple(() =>
        {
            Assert.That(stronger.Profile, Is.EqualTo(Profiles.LectureInfra), "le groupe du profil sert");
            Assert.That(ProxmoxIdentityRules.WantedGroup(stronger), Is.EqualTo(ProxmoxIdentityRules.GroupFor(Profiles.LectureInfra)));
            Assert.That(AclsOf(stronger), Is.EqualTo(new[] { ("/pool/web", Operateur), ("/storage/ceph-vm", Ressources) }), "ACL du profil plus fort");
            Assert.That(Steps(ProxmoxIdentityRules.Acls([stronger], [], snapshot)).Select(s => s.Item3), Is.EqualTo(new[] { "/pool/web", "/storage/ceph-vm" }), "posées");
            Assert.That((same.Profile, same.Acls), Is.EqualTo((Profiles.LectureInfra, (IReadOnlyList<ProxmoxAclWish>?)null)), "même profil : rien de plus");
            Assert.That((blocked.Profile, blocked.Acls), Is.EqualTo((Profiles.Bloque, (IReadOnlyList<ProxmoxAclWish>?)null)), "Bloqué l'emporte");
            Assert.That(ProxmoxIdentityRules.WantedGroup(blocked), Is.Null);
            Assert.That(noRole.Acls, Is.Null, "profil sans droit Proxmox : rien");
            Assert.That(ProxmoxIdentityRules.WantedGroup(noRole), Is.Null, "et pas de compte");
        });
    }

    // ---- ACL plan (pure core)

    private static ProxmoxIdentityWish Fine(params (string Path, string Role)[] acls) =>
        new(ProxmoxPersonKind.Entra, "oid-m", "marie@corp.example.com", null, true, "oid-m", Acls: [.. acls.Select(a => new ProxmoxAclWish(a.Path, a.Role))]);

    private static ProxmoxAclSnapshot Snap(params ProxmoxAclEntry[] entries) =>
        new(entries, new Dictionary<string, IReadOnlyCollection<string>>
        {
            [Operateur] = ["VM.PowerMgmt", "VM.Audit"], ["wilco-portail"] = ["VM.PowerMgmt"], ["wilco-trop"] = ["VM.Audit", "Permissions.Modify"]
        });

    private static (ProxmoxIdentityActionKind, string, string?, string?)[] Steps(IEnumerable<ProxmoxIdentityAction> actions) =>
        [.. actions.Select(a => (a.Kind, a.UserId, a.Path, a.Role))];

    [Test]
    public void Plan_WhenAFineScopedPersonArrives_ShouldCreateHerInWilcoPorteeThenGrantOnlyHerObjects()
    {
        var wish = Fine(("/pool/web", Operateur));
        var plan = ProxmoxIdentityRules.Plan([wish], [], _Now, 90);

        Assert.Multiple(() =>
        {
            Assert.That(plan[0], Is.EqualTo(new ProxmoxIdentityAction(ProxmoxIdentityActionKind.CreateUser, Marie, "wilco-portee", "oid-m")));
            Assert.That(Steps(ProxmoxIdentityRules.Acls([wish], plan, Snap())), Is.EqualTo(new[]
            {
                (ProxmoxIdentityActionKind.GrantAcl, Marie, (string?)"/pool/web", (string?)Operateur)
            }));
        });
    }

    [Test]
    public void Acls_WhenTheScopeShrinksOrChanges_ShouldRevokeWhatIsNoLongerCovered()
    {
        var actual = Snap(new ProxmoxAclEntry("/pool/web", "user", Marie, Operateur), new ProxmoxAclEntry("/vms/104", "user", Marie, Operateur));

        Assert.Multiple(() =>
        {
            Assert.That(Steps(ProxmoxIdentityRules.Acls([Fine(("/pool/web", Operateur))], [], actual)), Is.EqualTo(new[]
            {
                (ProxmoxIdentityActionKind.RevokeAcl, Marie, (string?)"/vms/104", (string?)Operateur)
            }));
            Assert.That(ProxmoxIdentityRules.Acls([Fine(("/pool/web", Operateur), ("/vms/104", Operateur))], [], actual), Is.Empty, "rien à faire");
            var covered = new ProxmoxIdentityWish(ProxmoxPersonKind.Entra, "oid-m", "marie@corp.example.com", Profiles.OperateurInfra, true, "oid-m");
            Assert.That(Steps(ProxmoxIdentityRules.Acls([covered], [], actual)).Select(s => s.Item1), Is.EqualTo(new[]
            {
                ProxmoxIdentityActionKind.RevokeAcl, ProxmoxIdentityActionKind.RevokeAcl
            }), "passée au groupe de son profil : ses ACL fines partent");
        });
    }

    [Test]
    public void Acls_WhenTheRoleIsMissingForbiddenOrNotAProfileRole_ShouldGrantNothing()
    {
        var wishes = new[] { Fine(("/pool/web", "wilco-absent"), ("/pool/web", "wilco-trop"), ("/pool/web", "wilco-portail"), ("/", Operateur), ("/pool/web", "PVEAdmin")) };

        Assert.Multiple(() =>
        {
            Assert.That(ProxmoxIdentityRules.Acls(wishes, [], Snap()), Is.Empty);
            Assert.That(ProxmoxIdentityRules.MissingAclRoles(wishes, Snap()), Is.EqualTo(new[] { "wilco-absent" }));
        });
    }

    [Test]
    public void AuditAccounts_WhenAPersonAccountHoldsAnAclWilcoNeverSets_ShouldBlock()
    {
        var snapshot = Snap(new ProxmoxAclEntry("/pool/web", "user", Marie, Operateur), new ProxmoxAclEntry("/", "user", Marie, Operateur),
            new ProxmoxAclEntry("/pool/web", "user", Marie, "PVEAdmin"), new ProxmoxAclEntry("/pool/db", "user", Marie, "wilco-trop"),
            new ProxmoxAclEntry("/pool/web", "user", "wilco-systeme@wilco", Operateur), new ProxmoxAclEntry("/", "user", "root@pam", "Administrator"));

        Assert.That(ProxmoxIdentityRules.AuditAccounts(snapshot).Select(i => (i.Group, i.Kind, i.Detail)), Is.EqualTo(new[]
        {
            (Marie, ProxmoxGroupIssueKind.PersonRightNotAllowed, $"{Operateur} /"), (Marie, ProxmoxGroupIssueKind.PersonRightNotAllowed, "PVEAdmin /pool/web"),
            (Marie, ProxmoxGroupIssueKind.PersonRightNotAllowed, "wilco-trop /pool/db"), ("wilco-systeme@wilco", ProxmoxGroupIssueKind.PersonRightNotAllowed, $"{Operateur} /pool/web")
        }));
    }

    // ---- provisioning token guard

    private static KeyValuePair<string, string?> F(string key, string value) => new(key, value);

    [TestCase("/pool/web", "propagate", "1")]
    [TestCase("/pool/web/dev", "propagate", "1")]
    [TestCase("/pool/labo", "propagate", "1")]
    [TestCase("/vms/104", "propagate", "0")]
    [TestCase("/storage/ceph-vm", "propagate", "0")]
    [TestCase("/storage", "propagate", "1")]
    [TestCase("/sdn/zones/zone1", "propagate", "1")]
    [TestCase("/sdn/zones/localnetwork/vmbr0/20", "propagate", "1")]
    [TestCase("/nodes/pve-1", "propagate", "0")]
    [TestCase("/vms/104", "delete", "1")]
    public void Autorise_WhenAProfileRoleIsSetOnAPersonOnAFineScopePath_ShouldBeTrue(string path, string last, string value) =>
        Assert.That(ProvisionnementPaths.Autorise(HttpMethod.Put, "access/acl", [F("path", path), F("users", Marie), F("roles", Operateur), F(last, value)]), Is.True);

    [TestCase("/", Marie, Operateur, "1")]
    [TestCase("/access", Marie, Operateur, "1")]
    [TestCase("/access/groups/wilco-portee", Marie, Operateur, "1")]
    [TestCase("/pool", Marie, Operateur, "1")]
    [TestCase("/vms", Marie, Operateur, "1")]
    [TestCase("/nodes", Marie, Operateur, "1")]
    [TestCase("/sdn", Marie, Operateur, "1")]
    [TestCase("/vms/12", Marie, Operateur, "0")]
    [TestCase("/vms/104", Marie, Operateur, "1")]
    [TestCase("/sdn/zones/zone-1", Marie, Operateur, "1")]
    [TestCase("/mapping/pci/gpu", Marie, Operateur, "1")]
    [TestCase("/pool/web", Marie, "PVEAdmin", "1")]
    [TestCase("/pool/web", Marie, "Administrator", "1")]
    [TestCase("/pool/web", Marie, "wilco-portail", "1")]
    [TestCase("/pool/web", Marie, "wilco-systeme", "1")]
    [TestCase("/pool/web", Marie, "wilco-portee", "1")]
    [TestCase("/pool/web", Marie, Operateur + ",PVEAdmin", "1")]
    [TestCase("/pool/web", "root@pam", Operateur, "1")]
    [TestCase("/pool/web", "marie@pve", Operateur, "1")]
    [TestCase("/pool/web", "wilco-systeme@wilco", Operateur, "1")]
    [TestCase("/pool/web", Marie + ",root@pam", Operateur, "1")]
    [TestCase("/pool/web", "wilco-client-alpha@wilco", Operateur, "1")]
    public void Autorise_WhenThePersonAclIsAnythingElse_ShouldBeFalse(string path, string users, string role, string propagate) =>
        Assert.That(ProvisionnementPaths.Autorise(HttpMethod.Put, "access/acl", [F("path", path), F("users", users), F("roles", role), F("propagate", propagate)]),
            Is.False);

    [Test]
    public void Autorise_WhenAPersonAclTargetsAGroupOrATokenOrCarriesAnExtraField_ShouldBeFalse() =>
        Assert.Multiple(() =>
        {
            Assert.That(ProvisionnementPaths.Autorise(HttpMethod.Put, "access/acl", [F("path", "/pool/web"), F("groups", "wilco-portee"), F("roles", Operateur), F("propagate", "1")]),
                Is.False);
            Assert.That(ProvisionnementPaths.Autorise(HttpMethod.Put, "access/acl", [F("path", "/pool/web"), F("tokens", Marie + "!wilco"), F("roles", Operateur), F("propagate", "1")]),
                Is.False);
            Assert.That(ProvisionnementPaths.Autorise(HttpMethod.Put, "access/acl",
                [F("path", "/pool/web"), F("users", Marie), F("roles", Operateur), F("propagate", "1"), F("delete", "1")]), Is.False);
            Assert.That(ProvisionnementPaths.Autorise(HttpMethod.Delete, "access/acl", [F("path", "/pool/web"), F("users", Marie), F("roles", Operateur), F("delete", "1")]),
                Is.False);
        });

    // ---- remote connector: ACLs go through the contract, read again with the same guard

    [Test]
    public void Lire_WhenWishHasProfileAndFineAcls_ShouldAcceptOrder()
    {
        // Read on the whole datacenter and a stronger right on a pool: the profile AND the fine-grained ACL (wish intended by ProxmoxWishBuilder).
        var souhait = ProvisionnementDistant.Souhaits([Fine(("/pool/web", Operateur)) with { Profile = Profiles.LectureInfra }]).Single();

        var lus = ProvisionnementDistant.Lire([souhait]);

        Assert.Multiple(() =>
        {
            Assert.That(lus, Is.Not.Null, "l'ordre entier n'est pas refusé");
            Assert.That(lus?.Single().Profile, Is.EqualTo(Profiles.LectureInfra));
            Assert.That(lus?.Single().Acls, Is.EqualTo(new[] { new ProxmoxAclWish("/pool/web", Operateur) }));
        });
    }

    [Test]
    public void Lire_WhenAclsComeFromTheCore_ShouldKeepThemOnlyForAFineScopedPersonWithAllowedPathsAndRoles()
    {
        var souhait = ProvisionnementDistant.Souhaits([Fine(("/pool/web", Operateur))]).Single();

        Assert.Multiple(() =>
        {
            Assert.That(ProvisionnementDistant.Lire([souhait])!.Single().Acls, Is.EqualTo(new[] { new ProxmoxAclWish("/pool/web", Operateur) }));
            Assert.That(ProvisionnementDistant.Lire([souhait with { Acl = [new SouhaitAcl("/", Operateur)] }]), Is.Null);
            Assert.That(ProvisionnementDistant.Lire([souhait with { Acl = [new SouhaitAcl("/pool/web", "PVEAdmin")] }]), Is.Null);
            Assert.That(ProvisionnementDistant.Lire([souhait with { Nature = "Assumed" }]), Is.Null);
            Assert.That(JsonSerializer.Serialize(ProvisionnementDistant.Souhaits([new ProxmoxIdentityWish(ProxmoxPersonKind.Entra, "o", "a@b.c", "AdminInfra", true)])),
                Does.Not.Contain("acl").IgnoreCase, "absent sans ACL : un ancien connecteur lit encore les autres ordres");
        });
    }

    // ---- setup

    [Test]
    public void Build_WhenPreparingTheCluster_ShouldGivePermissionsModifyOnTheFivePathsOnlyAndCreateEveryRoleWilcoSets()
    {
        var groups = IdentityPrep.Groups(FunctionCatalog.BuiltInRoles.Select(r => new IdentityPrepRole(r.Id, r.Name, r.Functions)));
        var commands = IdentityPrep.Build(groups).Select(l => l.Command).ToList();
        var created = commands.Where(c => c.StartsWith("pvesh create /access/roles --roleid ", StringComparison.Ordinal)).Select(c => c.Split(' ')[4]).ToHashSet();
        var scopeAcls = commands.Where(c => c.Contains("--roles WilcoProvScope", StringComparison.Ordinal)).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(commands, Does.Contain("pvesh create /access/roles --roleid WilcoProvScope --privs Permissions.Modify"));
            Assert.That(commands, Does.Contain("pvesh create /access/roles --roleid wilco-ressources --privs Datastore.AllocateSpace,Datastore.Audit,SDN.Use,SDN.Audit"));
            Assert.That(scopeAcls.Select(c => c.Split(' ')[4]), Is.EqualTo(new[] { "/pool", "/vms", "/storage", "/sdn", "/nodes" }));
            Assert.That(commands.Where(c => c.Contains("wilco-provision@pve", StringComparison.Ordinal) && c.Contains("--path / ", StringComparison.Ordinal)), Is.Empty,
                "jamais sur /");
            Assert.That(groups.SelectMany(g => new[] { g.AclRole, g.LaboAclRole }).OfType<string>().Distinct(), Is.SubsetOf(created), "un rôle posé par wilco existe");
            Assert.That(string.Join('\n', commands), Does.Not.Contain("VM.Monitor"), "PVE 9 n'a plus VM.Monitor");
        });
    }

    // ---- fake Proxmox: real provisioning and ACLs applied

    private WebApplication _Pve = null!;
    private FakePveOptions _Options = null!;
    private FakePveState _State = null!;
    private HttpClient _Http = null!;
    private MemoryCoffre _Coffre = null!;
    private ProxmoxAccess _Access = null!;

    [SetUp]
    public async Task SetUpAsync()
    {
        _Options = new FakePveOptions();
        _Pve = FakePveApp.Build(_Options, configure: builder => builder.WebHost.UseTestServer());
        await _Pve.StartAsync();
        _State = _Pve.Services.GetService(typeof(FakePveState)) as FakePveState ?? throw new InvalidOperationException();
        _Http = _Pve.GetTestClient();
        _Http.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", $"PVEAPIToken={_Options.TokenId}={_Options.TokenSecret}");
        _Coffre = new MemoryCoffre();
        _Access = new ProxmoxAccess(new TransportProvisionnement(new TestServerTransport(_Http)), TimeSpan.FromSeconds(10));
    }

    [TearDown]
    public async Task TearDownAsync()
    {
        _Http.Dispose();
        await _Pve.DisposeAsync();
    }

    private Task<ProvisioningReport> RunAsync(params ProxmoxIdentityWish[] wishes) =>
        new ProxmoxIdentityProvisioner(_Coffre, new NoAudit(), new FixedTime(_Now), NullLogger.Instance).RunAsync(Dc, _Access, wishes, 90, CancellationToken.None);

    [Test]
    public async Task RunAsync_WhenAPersonIsScopedToAPoolThenToAVmThenLosesHerScope_ShouldFollowExactlyAndNeverTouchRoot()
    {
        var first = await RunAsync(Fine(("/pool/web", Operateur)));
        var again = await RunAsync(Fine(("/pool/web", Operateur)));
        var onPool = _State.IdentityAcl();
        await RunAsync(Fine(("/vms/104", Operateur)));
        var onVm = _State.IdentityAcl();
        await RunAsync(new ProxmoxIdentityWish(ProxmoxPersonKind.Entra, "oid-m", "marie@corp.example.com", null, true, "oid-m"));

        Assert.Multiple(() =>
        {
            Assert.That(first.Blocked, Is.Empty);
            Assert.That(_State.IdentityUsers().ContainsKey(Marie), Is.False, "plus aucune portée : compte retiré");
            Assert.That(onPool, Is.EqualTo(new[] { ("/pool/web", Marie, Operateur) }));
            Assert.That(again.Changed, Is.False, "second passage : rien à faire");
            Assert.That(onVm, Is.EqualTo(new[] { ("/vms/104", Marie, Operateur) }), "portée changée : l'ancienne ACL est retirée");
            Assert.That(_State.IdentityAcl(), Is.Empty);
            Assert.That(first.Accounts!.Where(a => a.UserId == Marie).Select(a => (a.Group, a.State)), Is.EqualTo(new[] { ((string?)"wilco-portee", "ready") }));
            Assert.That(_Coffre.Lire(CleSecret.DuLien(Dc, "oid-m")), Is.Null, "lien retiré avec le compte");
        });
    }

    [Test]
    public async Task RunAsync_WhenAGroupIsDoubtful_ShouldRevokeAnAclButGrantNone()
    {
        await RunAsync(Fine(("/pool/web", Operateur)));
        _State.SeedIdentityGroup("wilco-melange", "PVEAuditor", "intrus@pve");

        var report = await RunAsync(Fine(("/vms/104", Operateur)));

        Assert.Multiple(() =>
        {
            Assert.That(_State.IdentityAcl(), Is.Empty, "l'ancienne portée est retirée, la nouvelle attend");
            Assert.That((report.Updated, report.Blocked.Count), Is.EqualTo((1, 1)));
        });
    }

    // Defense in depth: the person's token only acts where wilco has set its role; Proxmox refuses the rest.
    [Test]
    public async Task Token_WhenAFineScopedPersonActs_ShouldBeAllowedOnHerPoolAndRefusedElsewhere()
    {
        var (own, other) = await TwoVmsAsync();
        await RunAsync(Fine(("/pool/alpha", Operateur)));
        var linked = _Coffre.Lire(CleSecret.DuLien(Dc, "oid-m"));
        var secret = _Coffre.Lire(CleSecret.DeLaPersonne(Dc, Marie, "wilco"));

        var allowed = await RebootAsync($"{Marie}!wilco={secret}", own);
        var refused = await RebootAsync($"{Marie}!wilco={secret}", other);

        Assert.Multiple(() =>
        {
            Assert.That(linked, Is.EqualTo(Marie), "l'écriture de la personne part avec son jeton");
            Assert.That(_State.IdentityUsers()[Marie].Groups, Is.EqualTo(new[] { "wilco-portee" }));
            Assert.That(allowed, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(refused, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task FakePve_WhenTheProvisioningTokenSetsAnAclOutsideTheFivePathsOrAnUnknownRole_ShouldRefuseLikeProxmox()
    {
        await RunAsync(Fine(("/pool/web", Operateur)));
        var transport = new TestServerTransport(_Http);
        var t = TimeSpan.FromSeconds(5);

        var root = await Assert.ThrowsAsync<HttpRequestException>(() =>
            transport.SendAsync(HttpMethod.Put, "access/acl", [F("path", "/"), F("users", Marie), F("roles", Operateur), F("propagate", "1")], null, t, default));
        var unknown = await Assert.ThrowsAsync<HttpRequestException>(() =>
            transport.SendAsync(HttpMethod.Put, "access/acl", [F("path", "/vms/104"), F("users", Marie), F("roles", "wilco-absent"), F("propagate", "0")], null, t, default));

        Assert.Multiple(() =>
        {
            Assert.That(root!.Message, Does.StartWith("403").And.Contain("Permissions.Modify"));
            Assert.That(unknown!.Message, Does.StartWith("400").And.Contain("does not exist"));
        });
    }

    private async Task<HttpStatusCode> RebootAsync(string token, (string Node, int VmId) vm)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api2/json/nodes/{vm.Node}/qemu/{vm.VmId.ToString(CultureInfo.InvariantCulture)}/status/reboot");
        request.Headers.TryAddWithoutValidation("Authorization", "PVEAPIToken=" + token);
        request.Content = new FormUrlEncodedContent([]);
        using var response = await _Http.SendAsync(request);
        return response.StatusCode;
    }

    /// <summary>Two running QEMU VMs of the fake cluster: the first put in pool "alpha", the second in "beta".</summary>
    private async Task<((string Node, int VmId) Own, (string Node, int VmId) Other)> TwoVmsAsync()
    {
        var transport = new TestServerTransport(_Http);
        var t = TimeSpan.FromSeconds(10);
        var vms = (await transport.SendAsync(HttpMethod.Get, "cluster/resources?type=vm", null, null, t, default)).GetProperty("data").EnumerateArray()
            .Where(v => v.GetProperty("type").GetString() == "qemu" && v.GetProperty("status").GetString() == "running" && (!v.TryGetProperty("template", out var tpl) || tpl.ToString() is "0" or "False"))
            .Select(v => (Node: v.GetProperty("node").GetString()!, VmId: v.GetProperty("vmid").GetInt32())).Take(2).ToList();
        foreach (var (pool, vm) in new[] { ("alpha", vms[0]), ("beta", vms[1]) })
        {
            await transport.SendAsync(HttpMethod.Post, "pools", [F("poolid", pool)], null, t, default);
            await transport.SendAsync(HttpMethod.Put, "pools/" + pool, [F("vms", vm.VmId.ToString(CultureInfo.InvariantCulture)), F("allow-move", "1")], null, t, default);
        }

        return (vms[0], vms[1]);
    }

    private sealed class MemoryCoffre : ICoffreSecrets
    {
        private readonly Dictionary<string, string> _Secrets = new(StringComparer.Ordinal);

        public string? Lire(CleSecret cle) => _Secrets.GetValueOrDefault(cle.Texte);

        public void Ecrire(CleSecret cle, string valeur) => _Secrets[cle.Texte] = valeur;

        public bool Effacer(CleSecret cle) => _Secrets.Remove(cle.Texte);
    }

    private sealed class NoAudit : IIdentityAudit
    {
        public Task RecordAsync(IdentityAuditEntry entry, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class TestServerTransport(HttpClient http) : IProxmoxTransport
    {
        public async Task<JsonElement> SendAsync(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string?>>? form, Func<HttpContent>? body,
            TimeSpan timeout, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(method, "/api2/json/" + path.TrimStart('/'));
            if (form is not null && method != HttpMethod.Get)
                request.Content = new FormUrlEncodedContent(form.Where(kv => kv.Value is not null).Select(kv => new KeyValuePair<string, string>(kv.Key, kv.Value!)));
            using var response = await http.SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"{(int)response.StatusCode} {response.ReasonPhrase} {text}");
            return JsonDocument.Parse(text).RootElement.Clone();
        }

        public Task<ProxmoxDownload> DownloadAsync(string path, IReadOnlyDictionary<string, string?>? query, TimeSpan timeout, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<EntryPointProbe>> ProbeEntryPointsAsync(TimeSpan timeout, CancellationToken ct) => throw new NotSupportedException();
    }
}
