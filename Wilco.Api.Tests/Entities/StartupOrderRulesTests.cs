using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Bulk start in the Proxmox order: groups by order, "up" pause, VMs without order last, node delay, reverse shutdown.</summary>
[TestFixture]
public sealed class StartupOrderRulesTests
{
    private sealed record Vm(int VmId, GuestStartup Startup);

    private static Vm G(int vmId, int? order = null, int? up = null, int? down = null) => new(vmId, new GuestStartup(order, up, down));

    private static StartupPlan<Vm> Plan(IEnumerable<Vm> guests, int nodeDelay = 0) => StartupOrderRules.Start(guests, g => g.VmId, g => g.Startup, nodeDelay);

    private static int[][] Ids(IEnumerable<StartupGroup<Vm>> groups) => [.. groups.Select(g => g.Guests.Select(v => v.VmId).ToArray())];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Start_ShouldGroupByOrderFromTheSmallestAndStartTheGuestsOfAGroupTogether", Start_ShouldGroupByOrderFromTheSmallestAndStartTheGuestsOfAGroupTogether),
            ("Start_WhenAGuestHasNoOrder_ShouldStartItLast", Start_WhenAGuestHasNoOrder_ShouldStartItLast),
            ("Start_WhenAGuestOfAGroupHasUp_ShouldPauseTheLongestUpBeforeTheNextGroup", Start_WhenAGuestOfAGroupHasUp_ShouldPauseTheLongestUpBeforeTheNextGroup),
            ("Start_WhenNoGuestHasAnOrder_ShouldBePlainLikeBefore", Start_WhenNoGuestHasAnOrder_ShouldBePlainLikeBefore),
            ("Start_WhenTheNodeHasAStartDelay_ShouldWaitItFirst", Start_WhenTheNodeHasAStartDelay_ShouldWaitItFirst),
            ("Start_WhenDelaysAreOutOfRange_ShouldBoundThem", Start_WhenDelaysAreOutOfRange_ShouldBoundThem),
            ("Shutdown_ShouldReverseTheStartOrderWithoutPause", Shutdown_ShouldReverseTheStartOrderWithoutPause),
            ("NodeDelay_ShouldReadStartallOnbootDelay", NodeDelay_ShouldReadStartallOnbootDelay),
            ("ShutdownSeconds_WhenDownIsSet_ShouldUseIt", ShutdownSeconds_WhenDownIsSet_ShouldUseIt));

        void Start_ShouldGroupByOrderFromTheSmallestAndStartTheGuestsOfAGroupTogether()
        {
            var plan = Plan([G(105, 2), G(101, 1), G(103, 2), G(102, 1)]);

            Assert.Multiple(() =>
            {
                Assert.That(Ids(plan.Groups), Is.EqualTo(new[] { new[] { 101, 102 }, new[] { 103, 105 } }));
                Assert.That(plan.Groups.Select(g => g.Order), Is.EqualTo(new int?[] { 1, 2 }));
                Assert.That(plan.Plain, Is.False, "deux groupes : le second attend le premier");
            });
        }

        void Start_WhenAGuestHasNoOrder_ShouldStartItLast()
        {
            var plan = Plan([G(100), G(110, 3), G(90), G(120, 0)]);

            Assert.That(Ids(plan.Groups), Is.EqualTo(new[] { new[] { 120 }, new[] { 110 }, new[] { 90, 100 } }));
        }

        void Start_WhenAGuestOfAGroupHasUp_ShouldPauseTheLongestUpBeforeTheNextGroup()
        {
            var plan = Plan([G(101, 1, up: 30), G(102, 1, up: 60), G(103, 2, up: 10), G(104, up: 90)]);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Groups.Select(g => g.PauseAfter), Is.EqualTo(new[] { 60, 10, 0 }), "rien à attendre après le dernier groupe");
                Assert.That(plan.InitialDelay, Is.Zero);
            });
        }

        void Start_WhenNoGuestHasAnOrder_ShouldBePlainLikeBefore()
        {
            var plan = Plan([G(102, up: 30), G(101)]);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Plain, Is.True, "un seul groupe sans délai : toutes ensemble, comme avant");
                Assert.That(Ids(plan.Groups), Is.EqualTo(new[] { new[] { 101, 102 } }));
                Assert.That(Plan([]).Groups, Is.Empty);
            });
        }

        void Start_WhenTheNodeHasAStartDelay_ShouldWaitItFirst()
        {
            var plan = Plan([G(101)], nodeDelay: 20);

            Assert.Multiple(() =>
            {
                Assert.That(plan.InitialDelay, Is.EqualTo(20));
                Assert.That(plan.Plain, Is.False, "le délai du nœud est attendu avant la première VM");
            });
        }

        void Start_WhenDelaysAreOutOfRange_ShouldBoundThem()
        {
            var plan = Plan([G(101, 1, up: 99999), G(102, 2)], nodeDelay: 5000);
            var negative = Plan([G(101, 1, up: -5), G(102, 2)], nodeDelay: -1);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Groups[0].PauseAfter, Is.EqualTo(StartupRules.MaxDelay));
                Assert.That(plan.InitialDelay, Is.EqualTo(StartupOrderRules.MaxNodeDelay));
                Assert.That(negative.Groups[0].PauseAfter, Is.Zero);
                Assert.That(negative.InitialDelay, Is.Zero);
            });
        }

        void Shutdown_ShouldReverseTheStartOrderWithoutPause()
        {
            var groups = StartupOrderRules.Shutdown([G(101, 1, up: 30), G(102, 2), G(90)], g => g.VmId, g => g.Startup);

            Assert.Multiple(() =>
            {
                Assert.That(Ids(groups), Is.EqualTo(new[] { new[] { 90 }, new[] { 102 }, new[] { 101 } }));
                Assert.That(groups.Select(g => g.PauseAfter), Is.All.Zero);
            });
        }

        void NodeDelay_ShouldReadStartallOnbootDelay()
        {
            Assert.Multiple(() =>
            {
                Assert.That(StartupOrderRules.NodeDelay(new Dictionary<string, string> { ["startall-onboot-delay"] = "45" }), Is.EqualTo(45));
                Assert.That(StartupOrderRules.NodeDelay(new Dictionary<string, string> { ["startall-onboot-delay"] = "x" }), Is.Zero);
                Assert.That(StartupOrderRules.NodeDelay(new Dictionary<string, string>()), Is.Zero);
                Assert.That(StartupOrderRules.NodeDelay(new Dictionary<string, string> { ["startall-onboot-delay"] = "900" }), Is.EqualTo(StartupOrderRules.MaxNodeDelay));
            });
        }

        void ShutdownSeconds_WhenDownIsSet_ShouldUseIt()
        {
            Assert.Multiple(() =>
            {
                Assert.That(StartupOrderRules.ShutdownSeconds(new GuestStartup(1, null, 300), 120), Is.EqualTo(300));
                Assert.That(StartupOrderRules.ShutdownSeconds(GuestStartup.None, 120), Is.EqualTo(120), "sans « down » : le réglage de wilco");
                Assert.That(StartupOrderRules.ShutdownSeconds(new GuestStartup(null, null, 99999), 120), Is.EqualTo(StartupRules.MaxDelay));
            });
        }
    }
}
