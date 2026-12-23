using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"See members" of a linked group: filters like the Inventory and count "N members in Entra · M already signed in".</summary>
[TestFixture]
public sealed class LinkedGroupMembersRulesTests
{
    private static readonly LinkedGroupMemberDto[] _Members =
    [
        new() { DisplayName = "Ana Diaz", Email = "ana@x.example", SignedIn = true, Roles = ["Support"] },
        new() { DisplayName = "Bob", Email = "bob@x.example", SignedIn = false, Roles = ["Support", "Lecture"] },
        new() { DisplayName = "Cy", Email = "cy@corp.example", SignedIn = false, Roles = [] }
    ];

    private static readonly HashSet<string> _None = [];

    [Test]
    public void Filter_WhenSearchVenueOrRoleChosen_ShouldKeepOnlyMatchingPeople() => Scenarios.Run(
        ("sans filtre : tout le monde", () => Assert.That(LinkedGroupMembersRules.Filter(_Members, "", _None, _None), Has.Count.EqualTo(3))),
        ("recherche sur le mail", () => Assert.That(LinkedGroupMembersRules.Filter(_Members, "CORP", _None, _None).Select(m => m.DisplayName), Is.EqualTo(["Cy"]))),
        ("jamais venus", () => Assert.That(LinkedGroupMembersRules.Filter(_Members, null, new HashSet<string> { LinkedGroupMembersRules.Never }, _None)
            .Select(m => m.DisplayName), Is.EqualTo(["Bob", "Cy"]))),
        ("rôle ou aucun rôle", () => Assert.That(LinkedGroupMembersRules.Filter(_Members, null, _None, new HashSet<string> { "Lecture", LinkedGroupMembersRules.NoRole })
            .Select(m => m.DisplayName), Is.EqualTo(["Bob", "Cy"]))),
        ("rôles proposés, aucun en dernier", () => Assert.That(LinkedGroupMembersRules.RoleValues(_Members), Is.EqualTo(["Lecture", "Support", LinkedGroupMembersRules.NoRole]))),
        ("compte de la colonne Personnes", () => Assert.That(LinkedGroupMembersRules.Counts(12, 3), Does.StartWith("12 ").And.Contain("Entra").And.Contain(" · 3 "))));
}
