using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class InventoryCreateRulesTests
{
    private static readonly DateTimeOffset _Until = new(2026, 10, 21, 14, 30, 0, TimeSpan.Zero);

    private static DatacenterHealth Dc(string id, bool reachable = true) =>
        new() { Datacenter = new DatacenterRef(id, id.ToUpperInvariant(), DatacenterProtection.Production), Color = "#2563eb", Reachable = reachable };

    private static IReadOnlyList<CreateTarget> Targets(IEnumerable<DatacenterHealth> datacenters, Func<string, bool>? canCreate = null,
        Func<string, ArmingStatusDto?>? armingOf = null) =>
        InventoryCreateRules.Targets(datacenters, canCreate ?? (_ => true), armingOf ?? (_ => new ArmingStatusDto()));

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Targets_WhenArmedUntil_ShouldGiveTheEndTime", Targets_WhenArmedUntil_ShouldGiveTheEndTime),
            ("Targets_WhenNotArmed_ShouldStayChoosable", Targets_WhenNotArmed_ShouldStayChoosable),
            ("Targets_WhenUnreachable_ShouldBeGreyedAsUnreachable", Targets_WhenUnreachable_ShouldBeGreyedAsUnreachable),
            ("Targets_WhenNoCreationRight_ShouldBeGreyedWithItsReason", Targets_WhenNoCreationRight_ShouldBeGreyedWithItsReason),
            ("Targets_WhenArmingNotReadYet_ShouldStayChoosableWithoutState", Targets_WhenArmingNotReadYet_ShouldStayChoosableWithoutState),
            ("Mode_WhenAllAndOneDatacenterPossible_ShouldOpenTheWindowDirectly", Mode_WhenAllAndOneDatacenterPossible_ShouldOpenTheWindowDirectly),
            ("Mode_WhenAllAndSeveralDatacentersPossible_ShouldShowTheMenu", Mode_WhenAllAndSeveralDatacentersPossible_ShouldShowTheMenu),
            ("Targets_WhenArmedByDefault_ShouldSayArmedByDefault", Targets_WhenArmedByDefault_ShouldSayArmedByDefault),
            ("StateText_WhenArmedUntil_ShouldGiveTheLocalEndTime", StateText_WhenArmedUntil_ShouldGiveTheLocalEndTime),
            ("Targets_WhenDatacenters_ShouldKeepTheTabOrder", Targets_WhenDatacenters_ShouldKeepTheTabOrder),
            ("Targets_WhenUnreachableAndNoRight_ShouldSayUnreachableFirst", Targets_WhenUnreachableAndNoRight_ShouldSayUnreachableFirst),
            ("Mode_WhenADatacenterIsShown_ShouldFollowItsRight (true, CreateMode.Direct)", () => Mode_WhenADatacenterIsShown_ShouldFollowItsRight(true, CreateMode.Direct)),
            ("Mode_WhenADatacenterIsShown_ShouldFollowItsRight (false, CreateMode.Hidden)", () => Mode_WhenADatacenterIsShown_ShouldFollowItsRight(false, CreateMode.Hidden)),
            ("Mode_WhenAllAndNoDatacenterPossible_ShouldHideTheButton", Mode_WhenAllAndNoDatacenterPossible_ShouldHideTheButton),
            ("""StateText_WhenState_ShouldSayItBesideTheName (CreateTargetState.ArmedByDefault, "armé d'office")""", () => StateText_WhenState_ShouldSayItBesideTheName(CreateTargetState.ArmedByDefault, "armé d'office")),
            ("""StateText_WhenState_ShouldSayItBesideTheName (CreateTargetState.NotArmed, "non armé")""", () => StateText_WhenState_ShouldSayItBesideTheName(CreateTargetState.NotArmed, "non armé")),
            ("""StateText_WhenState_ShouldSayItBesideTheName (CreateTargetState.Unreachable, "injoignable")""", () => StateText_WhenState_ShouldSayItBesideTheName(CreateTargetState.Unreachable, "injoignable")),
            ("""StateText_WhenState_ShouldSayItBesideTheName (CreateTargetState.NoRight, "sans droit de création")""", () => StateText_WhenState_ShouldSayItBesideTheName(CreateTargetState.NoRight, "sans droit de création")),
            ("""StateText_WhenState_ShouldSayItBesideTheName (CreateTargetState.Unknown, "")""", () => StateText_WhenState_ShouldSayItBesideTheName(CreateTargetState.Unknown, "")));

        void Targets_WhenArmedUntil_ShouldGiveTheEndTime()
        {
            var target = Targets([Dc("a")], armingOf: _ => new ArmingStatusDto { IsArmed = true, ArmedUntil = _Until }).Single();

            Assert.Multiple(() =>
            {
                Assert.That(target.State, Is.EqualTo(CreateTargetState.ArmedUntil));
                Assert.That(target.ArmedUntil, Is.EqualTo(_Until));
                Assert.That(target.Enabled, Is.True);
            });
        }

        void Targets_WhenNotArmed_ShouldStayChoosable()
        {
            var target = Targets([Dc("a")]).Single();

            Assert.Multiple(() =>
            {
                Assert.That(target.State, Is.EqualTo(CreateTargetState.NotArmed));
                Assert.That(target.Enabled, Is.True);
                Assert.That(target.ArmedUntil, Is.Null);
            });
        }

        void Targets_WhenUnreachable_ShouldBeGreyedAsUnreachable()
        {
            var target = Targets([Dc("a", reachable: false)]).Single();

            Assert.Multiple(() =>
            {
                Assert.That(target.State, Is.EqualTo(CreateTargetState.Unreachable));
                Assert.That(target.Enabled, Is.False);
            });
        }

        void Targets_WhenNoCreationRight_ShouldBeGreyedWithItsReason()
        {
            var target = Targets([Dc("a")], _ => false).Single();

            Assert.Multiple(() =>
            {
                Assert.That(target.State, Is.EqualTo(CreateTargetState.NoRight));
                Assert.That(target.Enabled, Is.False);
            });
        }

        void Targets_WhenArmingNotReadYet_ShouldStayChoosableWithoutState()
        {
            var target = Targets([Dc("a")], armingOf: _ => null).Single();

            Assert.Multiple(() =>
            {
                Assert.That(target.State, Is.EqualTo(CreateTargetState.Unknown));
                Assert.That(target.Enabled, Is.True);
            });
        }

        void Mode_WhenAllAndOneDatacenterPossible_ShouldOpenTheWindowDirectly()
        {
            var targets = Targets([Dc("a"), Dc("b", reachable: false), Dc("c")], id => id != "c");

            Assert.Multiple(() =>
            {
                Assert.That(InventoryCreateRules.Mode(true, false, targets), Is.EqualTo(CreateMode.Direct));
                Assert.That(InventoryCreateRules.Single(targets), Is.EqualTo("a"));
            });
        }

        void Mode_WhenAllAndSeveralDatacentersPossible_ShouldShowTheMenu()
        {
            var targets = Targets([Dc("a"), Dc("b"), Dc("c", reachable: false)]);

            Assert.Multiple(() =>
            {
                Assert.That(InventoryCreateRules.Mode(true, false, targets), Is.EqualTo(CreateMode.Menu));
                Assert.That(InventoryCreateRules.Single(targets), Is.Null);
            });
        }

        void Targets_WhenArmedByDefault_ShouldSayArmedByDefault() =>
            Assert.That(Targets([Dc("a")], armingOf: _ => new ArmingStatusDto { IsArmed = true, ArmedByDefault = true }).Single().State,
                Is.EqualTo(CreateTargetState.ArmedByDefault));

        void StateText_WhenArmedUntil_ShouldGiveTheLocalEndTime() =>
            Assert.That(InventoryCreateRules.StateText(new CreateTarget("a", "A", "", CreateTargetState.ArmedUntil, _Until)),
                Is.EqualTo($"armé jusqu'à {_Until.ToLocalTime():HH:mm}"));

        void Targets_WhenDatacenters_ShouldKeepTheTabOrder() =>
            Assert.That(Targets([Dc("b"), Dc("a"), Dc("c")]).Select(t => t.DatacenterId), Is.EqualTo(new[] { "b", "a", "c" }));

        void Targets_WhenUnreachableAndNoRight_ShouldSayUnreachableFirst() =>
            Assert.That(Targets([Dc("a", reachable: false)], _ => false).Single().State, Is.EqualTo(CreateTargetState.Unreachable));

        void Mode_WhenADatacenterIsShown_ShouldFollowItsRight(bool canCreateHere, CreateMode expected) =>
            Assert.That(InventoryCreateRules.Mode(false, canCreateHere, []), Is.EqualTo(expected));

        void Mode_WhenAllAndNoDatacenterPossible_ShouldHideTheButton() =>
            Assert.That(InventoryCreateRules.Mode(true, false, Targets([Dc("a", reachable: false), Dc("b")], id => id == "a")), Is.EqualTo(CreateMode.Hidden));

        void StateText_WhenState_ShouldSayItBesideTheName(CreateTargetState state, string expected) =>
            Assert.That(InventoryCreateRules.StateText(new CreateTarget("a", "A", "", state, null)), Is.EqualTo(expected));
    }
}
