using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"What it changes" of a linked group: effective rights before and after, summed up as what the person loses or gains.</summary>
[TestFixture]
public sealed class LinkedGroupChangeRulesTests
{
    private static readonly AccessPlace[] _Datacenters =
        [new(ScopeType.Datacenter, "paris", "Paris DC1", "paris"), new(ScopeType.Datacenter, "lyon", "Lyon Lab", "lyon")];

    private static AssignmentDto Assign(string profile, ScopeType scope = ScopeType.All, string? id = null, string? label = null) =>
        new() { PrincipalId = "g", PrincipalType = PrincipalType.Group, Profile = profile, ScopeType = scope, ScopeId = id, ScopeLabel = label };

    /// <summary>Effective rights as the API computes them (AccessRules), with the original functions of the built-in roles.</summary>
    private static EffectiveAccessDto Access(params AssignmentDto[] assignments) => new()
    {
        PrincipalId = "p",
        Profiles = assignments.Select(a => a.Profile).Distinct().ToList(),
        Grants = AccessRules.Grants(assignments),
        Blocked = AccessRules.IsBlocked(assignments)
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("KeepsScope_WhenRoleGiven_ShouldMatchTheValidator", KeepsScope_WhenRoleGiven_ShouldMatchTheValidator),
            ("Compare_WhenScopeNarrowedToOneDatacenter_ShouldSayTheOtherDatacenterOnly", Compare_WhenScopeNarrowedToOneDatacenter_ShouldSayTheOtherDatacenterOnly),
            ("Compare_WhenClientScopeMovedToItsDatacenter_ShouldNotSayTheClientIsLost", Compare_WhenClientScopeMovedToItsDatacenter_ShouldNotSayTheClientIsLost),
            ("Compare_WhenRoleLowered_ShouldSayTheLostRole", Compare_WhenRoleLowered_ShouldSayTheLostRole),
            ("Compare_WhenScopeWidened_ShouldSayTheGainedDatacenter", Compare_WhenScopeWidened_ShouldSayTheGainedDatacenter),
            ("Compare_WhenMovedToBlocked_ShouldListEveryRoleLost", Compare_WhenMovedToBlocked_ShouldListEveryRoleLost),
            ("Compare_WhenAnotherGroupGivesTheSame_ShouldSayNothingChanges", Compare_WhenAnotherGroupGivesTheSame_ShouldSayNothingChanges),
            ("Compare_WhenBlockedByAnotherGroup_ShouldSayAlreadyBlocked", Compare_WhenBlockedByAnotherGroup_ShouldSayAlreadyBlocked),
            ("Compare_WhenBlockedGroupGetsARole_ShouldSayUnblocked", Compare_WhenBlockedGroupGetsARole_ShouldSayUnblocked),
            ("Narrows_WhenScopesGiven_ShouldBeTrueFromAllOnly (ScopeType.All, ScopeType.Datacenter, true)", () => Narrows_WhenScopesGiven_ShouldBeTrueFromAllOnly(ScopeType.All, ScopeType.Datacenter, true)),
            ("Narrows_WhenScopesGiven_ShouldBeTrueFromAllOnly (ScopeType.All, ScopeType.Labo, true)", () => Narrows_WhenScopesGiven_ShouldBeTrueFromAllOnly(ScopeType.All, ScopeType.Labo, true)),
            ("Narrows_WhenScopesGiven_ShouldBeTrueFromAllOnly (ScopeType.Datacenter, ScopeType.All, false)", () => Narrows_WhenScopesGiven_ShouldBeTrueFromAllOnly(ScopeType.Datacenter, ScopeType.All, false)),
            ("Narrows_WhenScopesGiven_ShouldBeTrueFromAllOnly (ScopeType.Datacenter, ScopeType.Client, false)", () => Narrows_WhenScopesGiven_ShouldBeTrueFromAllOnly(ScopeType.Datacenter, ScopeType.Client, false)));

        void KeepsScope_WhenRoleGiven_ShouldMatchTheValidator()
        {
            (string profile, ScopeType scope, bool expected)[] table =
            [
                (Profiles.AdminInfra, ScopeType.All, true),
                (Profiles.AdminInfra, ScopeType.Datacenter, true),
                (Profiles.AdminInfra, ScopeType.Pool, false),
                (Profiles.AdminInfra, ScopeType.Client, false),
                (Profiles.AdminInfra, ScopeType.Labo, false),
                (Profiles.Bloque, ScopeType.All, true),
                (Profiles.Bloque, ScopeType.Datacenter, false),
                (Profiles.LectureInfra, ScopeType.Pool, true),
            ];
            var fautes = new List<string>();
            foreach (var (profile, scope, expected) in table)
                try { KeepsScope_WhenRoleGiven_ShouldMatchTheValidatorCas(profile, scope, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({profile}, {scope}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Compare_WhenScopeNarrowedToOneDatacenter_ShouldSayTheOtherDatacenterOnly()
        {
            var (kind, roles, places) = LinkedGroupChangeRules.Compare(Access(Assign(Profiles.LectureInfra)),
                Access(Assign(Profiles.LectureInfra, ScopeType.Datacenter, "paris", "Paris DC1")), _Datacenters);

            Assert.Multiple(() =>
            {
                Assert.That(kind, Is.EqualTo(RightsChangeKind.Loses));
                Assert.That(roles, Is.Empty);
                // Infra read gives nothing on the lab: the lab is not "lost".
                Assert.That(places.Select(p => p.Label), Is.EqualTo(new[] { "Lyon Lab" }));
            });
        }

        void Compare_WhenClientScopeMovedToItsDatacenter_ShouldNotSayTheClientIsLost()
        {
            var clients = new Dictionary<string, string> { ["acme"] = "paris" };
            var (kind, _, places) = LinkedGroupChangeRules.Compare(Access(Assign(Profiles.SupportClient, ScopeType.Client, "acme", "Acme")),
                Access(Assign(Profiles.SupportClient, ScopeType.Datacenter, "paris", "Paris DC1")), _Datacenters, clients);

            Assert.Multiple(() =>
            {
                Assert.That(kind, Is.EqualTo(RightsChangeKind.Gains));
                Assert.That(places.Select(p => p.ScopeId), Is.EqualTo(new[] { "paris" }));
            });
        }

        void Compare_WhenRoleLowered_ShouldSayTheLostRole()
        {
            var (kind, roles, places) = LinkedGroupChangeRules.Compare(Access(Assign(Profiles.AdminInfra)), Access(Assign(Profiles.LectureInfra)), _Datacenters);

            Assert.Multiple(() =>
            {
                Assert.That(kind, Is.EqualTo(RightsChangeKind.Loses));
                Assert.That(roles, Is.EqualTo(new[] { Profiles.AdminInfra }));
                Assert.That(places, Is.Empty);
            });
        }

        void Compare_WhenScopeWidened_ShouldSayTheGainedDatacenter()
        {
            var (kind, _, places) = LinkedGroupChangeRules.Compare(Access(Assign(Profiles.LectureInfra, ScopeType.Datacenter, "paris", "Paris DC1")),
                Access(Assign(Profiles.LectureInfra)), _Datacenters);

            Assert.Multiple(() =>
            {
                Assert.That(kind, Is.EqualTo(RightsChangeKind.Gains));
                Assert.That(places.Select(p => p.ScopeId), Is.EqualTo(new[] { "lyon" }));
            });
        }

        void Compare_WhenMovedToBlocked_ShouldListEveryRoleLost()
        {
            var other = Assign(Profiles.SupportClient);
            var (kind, roles, _) = LinkedGroupChangeRules.Compare(Access(other, Assign(Profiles.AdminInfra)), Access(other, Assign(Profiles.Bloque)), _Datacenters);

            Assert.Multiple(() =>
            {
                Assert.That(kind, Is.EqualTo(RightsChangeKind.Blocked));
                Assert.That(roles, Is.EquivalentTo(new[] { Profiles.SupportClient, Profiles.AdminInfra }));
            });
        }

        void Compare_WhenAnotherGroupGivesTheSame_ShouldSayNothingChanges()
        {
            var other = Assign(Profiles.AdminInfra);
            var (kind, roles, places) = LinkedGroupChangeRules.Compare(Access(other, Assign(Profiles.LectureInfra)), Access(other, Assign(Profiles.AdminInfra)), _Datacenters);

            Assert.That((kind, roles.Count, places.Count), Is.EqualTo((RightsChangeKind.Same, 0, 0)));
        }

        void Compare_WhenBlockedByAnotherGroup_ShouldSayAlreadyBlocked()
        {
            var blocked = Assign(Profiles.Bloque);
            var (kind, _, _) = LinkedGroupChangeRules.Compare(Access(blocked, Assign(Profiles.AdminInfra)), Access(blocked, Assign(Profiles.LectureInfra)), _Datacenters);

            Assert.That(kind, Is.EqualTo(RightsChangeKind.AlreadyBlocked));
        }

        void Compare_WhenBlockedGroupGetsARole_ShouldSayUnblocked()
        {
            var (kind, roles, _) = LinkedGroupChangeRules.Compare(Access(Assign(Profiles.Bloque)), Access(Assign(Profiles.LectureInfra)), _Datacenters);

            Assert.That((kind, roles.Single()), Is.EqualTo((RightsChangeKind.Unblocked, Profiles.LectureInfra)));
        }

        void Narrows_WhenScopesGiven_ShouldBeTrueFromAllOnly(ScopeType from, ScopeType to, bool expected) =>
            Assert.That(LinkedGroupChangeRules.Narrows(from, to), Is.EqualTo(expected));
    }

    private static void KeepsScope_WhenRoleGiven_ShouldMatchTheValidatorCas(string profile, ScopeType scope, bool expected) =>
        Assert.That(LinkedGroupChangeRules.KeepsScope(profile, scope), Is.EqualTo(expected));
}
