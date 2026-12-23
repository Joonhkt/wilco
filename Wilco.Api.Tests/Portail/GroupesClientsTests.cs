using System.Reflection;
using Entities.Constants;
using Entities.Models;
using Entities.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Portail.Annuaire;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Portail;

/// <summary>Groups of the client directory linked to a client or a partner: pure rules, pushed access, takeover, controller.</summary>
[TestFixture]
public sealed class GroupesClientsTests
{
    private const string Groupe = "6f1c2b9e-8a41-4d5e-9b77-0c3f5a2d1e90";
    private const string Autre = "1a2b3c4d-5e6f-4a1b-8c2d-3e4f5a6b7c8d";
    private static readonly HashSet<string> _Clients = new(["acme", "orval", "beta"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> _Partenaires = new(["delta"], StringComparer.OrdinalIgnoreCase);

    private static ClientDirectoryLinkRequest Demande(string groupe = Groupe, PortalScopeType type = PortalScopeType.Client, string code = "acme") =>
        new() { GroupId = groupe, Role = PortalRole.Exploitation, ScopeType = type, ScopeCode = code };

    [Test]
    public void Refusal_WhenRoleDoesNotMatchDirectory_ShouldRefuseStaffRoleOnClientsAndPortalRoleOnStaff()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ClientDirectoryGroupRules.Refusal(GroupDirectory.Clients, Profiles.SupportClient), Is.EqualTo(GroupLinkRefusal.StaffRoleOnClientsDirectory));
            Assert.That(ClientDirectoryGroupRules.Refusal(GroupDirectory.Clients, Profiles.Bloque), Is.EqualTo(GroupLinkRefusal.StaffRoleOnClientsDirectory));
            Assert.That(ClientDirectoryGroupRules.Refusal(GroupDirectory.Staff, ClientDirectoryGroupRules.PortalConsultation), Is.EqualTo(GroupLinkRefusal.PortalRoleOnStaffDirectory));
            Assert.That(ClientDirectoryGroupRules.Refusal(GroupDirectory.Clients, ClientDirectoryGroupRules.PortalExploitation), Is.EqualTo(GroupLinkRefusal.None));
            Assert.That(ClientDirectoryGroupRules.Refusal(GroupDirectory.Staff, Profiles.SupportClient), Is.EqualTo(GroupLinkRefusal.None));
        });
    }

    [Test]
    public void Refus_WhenLinkIsMalformedOrDuplicate_ShouldNameTheReason()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RegleGroupesClients.Refus(Demande(), _Clients, _Partenaires, creation: true, dejaRelie: false), Is.Null);
            Assert.That(RegleGroupesClients.Refus(Demande(type: PortalScopeType.Partner, code: "delta"), _Clients, _Partenaires, true, false), Is.Null);
            Assert.That(RegleGroupesClients.Refus(Demande("acme-portail"), _Clients, _Partenaires, true, false), Is.EqualTo("Error_ClientGroup_Id"));
            Assert.That(RegleGroupesClients.Refus(Demande(code: "inconnu"), _Clients, _Partenaires, true, false), Is.EqualTo("Error_ClientGroup_Scope"));
            Assert.That(RegleGroupesClients.Refus(Demande(type: PortalScopeType.Partner, code: "acme"), _Clients, _Partenaires, true, false), Is.EqualTo("Error_ClientGroup_Scope"));
            Assert.That(RegleGroupesClients.Refus(Demande() with { Role = (PortalRole)7 }, _Clients, _Partenaires, true, false), Is.EqualTo("Error_ClientGroup_Role"));
            Assert.That(RegleGroupesClients.Refus(Demande() with { GroupName = new string('x', 257) }, _Clients, _Partenaires, true, false), Is.EqualTo("Error_ClientGroup_Name"));
            Assert.That(RegleGroupesClients.Refus(Demande(), _Clients, _Partenaires, creation: true, dejaRelie: true), Is.EqualTo("Error_ClientGroup_AlreadyLinked"));
            Assert.That(RegleGroupesClients.Refus(Demande(), _Clients, _Partenaires, creation: false, dejaRelie: false), Is.EqualTo("Error_ClientGroup_NotFound"));
        });
    }

    [Test]
    public void Acces_WhenPartnerLinked_ShouldGiveEachOfItsCurrentClientsAndSkipUnknownClients()
    {
        var acces = RegleGroupesClients.Acces(
            [new LienGroupe(Groupe, PortalRole.Consultation, PortalScopeType.Partner, "delta"), new LienGroupe(Autre, PortalRole.Exploitation, PortalScopeType.Client, "acme"),
             new LienGroupe(Autre, PortalRole.Exploitation, PortalScopeType.Client, "parti")],
            _Clients, new Dictionary<string, IReadOnlyList<string>> { ["delta"] = ["orval", "beta", "supprime"] });

        Assert.That(acces, Is.EqualTo(new[]
        {
            new AccesAnnuaire(Autre, "acme", RolePortail.Exploitation),
            new AccesAnnuaire(Groupe, "beta", RolePortail.Consultation, "delta"), new AccesAnnuaire(Groupe, "orval", RolePortail.Consultation, "delta"),
        }));
    }

    [Test]
    public void Reprise_WhenOldSettingHasPartnerLinesAndTwoClientsForOneGroup_ShouldKeepOneLinkPerGroup()
    {
        var anciens = RegleAnnuaire.LireAcces($"{Groupe}=orval:consultation:delta;{Groupe}=beta:consultation:delta;{Autre}=acme:exploitation;{Autre}=beta:consultation");

        var (liens, ecartes) = RegleGroupesClients.Reprise(anciens);

        Assert.Multiple(() =>
        {
            Assert.That(liens, Is.EquivalentTo(new[]
            {
                new LienGroupe(Groupe, PortalRole.Consultation, PortalScopeType.Partner, "delta"), new LienGroupe(Autre, PortalRole.Exploitation, PortalScopeType.Client, "acme"),
            }));
            Assert.That(ecartes, Is.EqualTo(new[] { new AccesAnnuaire(Autre, "beta", RolePortail.Consultation) }));
        });
    }

    [Test]
    public void Partagees_WhenMemberIsInAnotherGroupOfAnotherClient_ShouldListHimOnce()
    {
        var membres = new Dictionary<string, string> { ["u1"] = "Paul Henrard", ["u2"] = "Marie Laurent" };
        IReadOnlySet<string> acme = new HashSet<string>(["u1"]);
        IReadOnlySet<string> orval = new HashSet<string>(["u2"]);

        var partagees = RegleGroupesClients.Partagees(membres, PortalScopeType.Client, "orval",
            [("acme-portail-exploitation", PortalScopeType.Client, "acme", acme), ("acme-lecture", PortalScopeType.Client, "acme", acme), ("orval-autre", PortalScopeType.Client, "orval", orval)]);

        Assert.That(partagees, Is.EqualTo(new[] { new PersonnePartagee("Paul Henrard", "acme-portail-exploitation") }));
    }

    [Test]
    public void Controller_WhenInspected_ShouldUseManageRightsAndStrictMutations()
    {
        var type = typeof(ClientDirectoryGroupsController);
        var mutations = type.GetMethods().Where(m => m.GetCustomAttributes().Any(a => a is HttpPostAttribute or HttpPutAttribute or HttpDeleteAttribute))
            .Where(m => m.GetCustomAttribute<ReadOnlyActionAttribute>() is null).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(type.GetCustomAttribute<AuthorizeAttribute>()?.Roles, Is.EqualTo(UserRoles.ManageRights));
            Assert.That(mutations, Has.Count.EqualTo(3));
            Assert.That(mutations.All(m => m.GetCustomAttribute<EnableRateLimitingAttribute>()?.PolicyName == "strict"), Is.True);
        });
    }
}
