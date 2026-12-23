using System.Reflection;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Portail.Annuaire;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Portail;

/// <summary>Portal account of a client: group name "client-&lt;name&gt;", address, group switch, refusal of a shared account, pushed access.</summary>
[TestFixture]
public sealed class ComptesClientsTests
{
    private const string GroupeAcme = "6f1c2b9e-8a41-4d5e-9b77-0c3f5a2d1e90";
    private const string GroupeOrval = "1a2b3c4d-5e6f-4a1b-8c2d-3e4f5a6b7c8d";
    private const string GroupeManuel = "aaaaaaaa-0000-4000-8000-000000000001";

    [Test]
    public void GroupName_WhenClientNameHasAccentsSpacesOrSymbols_ShouldGiveALowercaseAsciiSlug()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ClientPortalAccountRules.GroupName("Acme", "acme"), Is.EqualTo("client-acme"));
            Assert.That(ClientPortalAccountRules.GroupName("Brasserie d'Orval & Fils", "orval"), Is.EqualTo("client-brasserie-d-orval-fils"));
            Assert.That(ClientPortalAccountRules.GroupName("  Éléphant  Bleu ", "eb"), Is.EqualTo("client-elephant-bleu"));
            Assert.That(ClientPortalAccountRules.GroupName("ÆØ ¤ !!", "x42"), Is.EqualTo("client-x42"));
            Assert.That(ClientPortalAccountRules.GroupName("***", ""), Is.EqualTo("client-sans-nom"));
            var long_ = ClientPortalAccountRules.GroupName(new string('a', 49) + " " + new string('b', 30), "c");
            Assert.That(long_.Length, Is.LessThanOrEqualTo(ClientPortalAccountRules.GroupPrefix.Length + ClientPortalAccountRules.SlugMax));
            Assert.That(long_, Does.Not.EndWith("-"));
        });
    }

    [Test]
    public void NormalizeEmail_WhenWellOrBadlyFormed_ShouldLowercaseOrRefuse()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ClientPortalAccountRules.NormalizeEmail("  Jean.Dupont@Acme.EXAMPLE.COM "), Is.EqualTo("jean.dupont@acme.example.com"));
            Assert.That(ClientPortalAccountRules.NormalizeEmail("it+portail@mail.acme.example"), Is.EqualTo("it+portail@mail.acme.example"));
            Assert.That(ClientPortalAccountRules.NormalizeEmail(null), Is.Null);
            Assert.That(ClientPortalAccountRules.NormalizeEmail("acme.example.com"), Is.Null);
            Assert.That(ClientPortalAccountRules.NormalizeEmail("a@b@acme.example.com"), Is.Null);
            Assert.That(ClientPortalAccountRules.NormalizeEmail("a@acme"), Is.Null);
            Assert.That(ClientPortalAccountRules.NormalizeEmail("a@.acme.example.com"), Is.Null);
            Assert.That(ClientPortalAccountRules.NormalizeEmail("o'brien@acme.example.com"), Is.Null, "quote: never put in a Graph filter");
            Assert.That(ClientPortalAccountRules.NormalizeEmail("a b@acme.example.com"), Is.Null);
            Assert.That(ClientPortalAccountRules.NormalizeEmail(new string('a', 250) + "@a.example.com"), Is.Null);
        });
    }

    [Test]
    public void Plan_WhenClientsAddedRenamedRemovedOrDestroyed_ShouldCreateRenameAndRemoveTheirGroupsOnly()
    {
        IReadOnlyList<ClientPortalClient> clients =
        [
            new("acme", "Acme", false), new("orval", "Orval SA", false), new("neuf", "Neuf", false), new("mort", "Mort", true),
        ];
        IReadOnlyList<ClientPortalGroup> groupes =
        [
            new("acme", GroupeAcme, "client-acme", null), new("orval", GroupeOrval, "client-orval", "u1"),
            new("mort", "bbbbbbbb-0000-4000-8000-000000000002", "client-mort", "u2"), new("parti", "cccccccc-0000-4000-8000-000000000003", "client-parti", null),
        ];

        var plan = ClientPortalAccountRules.Plan(clients, groupes);

        Assert.That(plan.Select(p => $"{p.Kind} {p.Code} {p.GroupName}"), Is.EqualTo(new[]
        {
            "Create neuf client-neuf", "Rename orval client-orval-sa", "Remove mort client-mort", "Remove parti client-parti",
        }));
        Assert.That(plan.Single(p => p.Kind == ClientPortalSyncKind.Rename).Group!.GroupId, Is.EqualTo(GroupeOrval), "rename keeps the object id");
        Assert.That(ClientPortalAccountRules.Plan(clients.Take(1).ToList(), groupes.Take(1).ToList()), Is.Empty);
    }

    [Test]
    public void OtherClient_WhenAccountAlreadyInAnotherClientGroup_ShouldNameThatClientButIgnoreManualGroups()
    {
        IReadOnlyList<ClientPortalGroup> geres = [new("acme", GroupeAcme, "client-acme", null), new("orval", GroupeOrval, "client-orval", null)];
        Assert.Multiple(() =>
        {
            Assert.That(ClientPortalAccountRules.OtherClient([GroupeOrval.ToUpperInvariant()], geres, "acme"), Is.EqualTo("orval"));
            Assert.That(ClientPortalAccountRules.OtherClient([GroupeAcme], geres, "acme"), Is.Null, "its own group");
            Assert.That(ClientPortalAccountRules.OtherClient([GroupeManuel], geres, "acme"), Is.Null, "manual or partner group");
            Assert.That(ClientPortalAccountRules.OtherClient([], geres, "acme"), Is.Null);
            Assert.That(ClientPortalAccountRules.DeleteAccount([]), Is.True);
            Assert.That(ClientPortalAccountRules.DeleteAccount([GroupeManuel]), Is.False);
        });
    }

    [Test]
    public void Liens_WhenManagedGroupsAdded_ShouldOpenExactlyTheirClientAndWinOverAManualLinkOfTheSameGroup()
    {
        IReadOnlyList<LienGroupe> manuels =
        [
            new(GroupeManuel, PortalRole.Exploitation, PortalScopeType.Partner, "delta"),
            new(GroupeAcme, PortalRole.Exploitation, PortalScopeType.Partner, "delta"),
        ];
        IReadOnlyList<LienGroupe> geres = [new(GroupeAcme, PortalRole.Consultation, PortalScopeType.Client, "acme")];

        var liens = RegleGroupesClients.Liens(manuels, geres);
        var acces = RegleGroupesClients.Acces(liens, new HashSet<string>(["acme", "orval"], StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase) { ["delta"] = ["acme", "orval"] });

        Assert.That(acces.Where(a => a.Groupe == GroupeAcme), Is.EqualTo(new[] { new AccesAnnuaire(GroupeAcme, "acme", RolePortail.Consultation) }));
        Assert.That(acces.Count(a => a.Groupe == GroupeManuel), Is.EqualTo(2), "partner groups stay as they are");
    }

    [Test]
    public void Controller_WhenInspected_ShouldUseRightsRoleSetStrictLimitOnWritesAndRefuseApiTokens()
    {
        var type = typeof(ClientPortalAccountController);
        var writes = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(a => a.GetCustomAttribute<HttpPutAttribute>() is not null || a.GetCustomAttribute<HttpDeleteAttribute>() is not null).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(type.GetCustomAttribute<AuthorizeAttribute>()?.Roles, Is.EqualTo(UserRoles.ManageRights));
            Assert.That(writes, Has.Count.EqualTo(2));
            Assert.That(writes.All(a => a.GetCustomAttribute<NotByTokenAttribute>() is not null), Is.True);
            Assert.That(writes.All(a => a.GetCustomAttribute<EnableRateLimitingAttribute>()?.PolicyName == "strict"), Is.True);
        });
    }
}
