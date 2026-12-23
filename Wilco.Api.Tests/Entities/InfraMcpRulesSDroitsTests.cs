using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Sensitive MCP tools for rights: objects of an object group entered as "kind:identifier" for "What it changes".</summary>
[TestFixture]
public sealed class InfraMcpRulesSDroitsTests
{
    [Test]
    public void ParseObjectMembers_WhenKindAndIdAreGivenOrNot_ShouldReadThemOrNameTheBadEntry()
    {
        static (IReadOnlyList<ObjectGroupMemberDto> Members, string? Problem) Parse(params string[] entries) =>
            (InfraMcpRules.ParseObjectMembers(entries, out var problem), problem);

        Scenarios.Run(
            ("nature sans casse, identifiant avec « : » et « / »", () =>
            {
                var (members, problem) = Parse("vm:dc1/101", " Group : g-1 ", "Network:dc1/localnetwork/vmbr0:10");
                Assert.That(problem, Is.Null);
                Assert.That(members.Select(m => (m.Type, m.Id)), Is.EqualTo(new[]
                {
                    (ObjectMemberType.Vm, "dc1/101"), (ObjectMemberType.Group, "g-1"), (ObjectMemberType.Network, "dc1/localnetwork/vmbr0:10")
                }));
            }),
            ("aucun objet : groupe vide", () => Assert.That(Parse().Members, Is.Empty)),
            ("sans « : »", () => AssertBad(Parse("vm dc1/101"), "vm dc1/101")),
            ("nature inconnue", () => AssertBad(Parse("Disk:dc1/1"), "Disk:dc1/1")),
            ("nature chiffrée (valeur d'énumération)", () => AssertBad(Parse("3:dc1/101"), "3:dc1/101")),
            ("identifiant vide", () => AssertBad(Parse("Vm: "), "Vm: ")),
            ("identifiant trop long", () => AssertBad(Parse("Vm:" + new string('x', InfraMcpRules.ObjectIdMax + 1)), "Vm:x")));
    }

    private static void AssertBad((IReadOnlyList<ObjectGroupMemberDto> Members, string? Problem) result, string named)
    {
        Assert.That(result.Members, Is.Empty);
        Assert.That(result.Problem, Does.Contain(named));
    }
}
