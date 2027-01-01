using System.Text;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Hubs;

namespace Wilco.Api.Tests.Services;

/// <summary>Open console: maximum duration and rechecking of rights.</summary>
[TestFixture]
public sealed class ConsoleWatchdogTests
{
    private static readonly TimeSpan _Max = TimeSpan.FromHours(8);
    private static readonly TimeSpan _Interval = TimeSpan.FromMinutes(5);

    [Test]
    public async Task WatchAsync_WhenARecheckNeverAnswers_ShouldStillCloseAtTheMaximumDuration()
    {
        var never = new TaskCompletionSource<ConsoleCheck?>();

        var reason = await ConsoleWatchdog.WatchAsync(_ => never.Task, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), TimeProvider.System, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(20));

        Assert.That(reason, Does.Contain("durée maximale"));
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("WatchAsync_WhenRightsAreRevoked_ShouldReturnTheReasonAtTheNextCheck", WatchAsync_WhenRightsAreRevoked_ShouldReturnTheReasonAtTheNextCheck),
            ("CloseReason_ShouldCloseWhenAccountDisabledRightsRevokedOrDatacenterRemoved", () => { CloseReason_ShouldCloseWhenAccountDisabledRightsRevokedOrDatacenterRemoved(); return Task.CompletedTask; }),
            ("Fit_ShouldKeepCloseReasonsWithinTheProtocolLimit", () => { Fit_ShouldKeepCloseReasonsWithinTheProtocolLimit(); return Task.CompletedTask; }),
            ("""CanOpenForClient_WhenSupportConsole_ShouldFollowTheClientScopeAndItsPool (ScopeType.Client, "acme", "acme", 5000, true)""", () => { CanOpenForClient_WhenSupportConsole_ShouldFollowTheClientScopeAndItsPool(ScopeType.Client, "acme", "acme", 5000, true); return Task.CompletedTask; }),
            ("""CanOpenForClient_WhenSupportConsole_ShouldFollowTheClientScopeAndItsPool (ScopeType.Client, "boreal", "acme", 5000, false)""", () => { CanOpenForClient_WhenSupportConsole_ShouldFollowTheClientScopeAndItsPool(ScopeType.Client, "boreal", "acme", 5000, false); return Task.CompletedTask; }),
            ("""CanOpenForClient_WhenSupportConsole_ShouldFollowTheClientScopeAndItsPool (ScopeType.Client, "acme", "boreal", 5000, false)""", () => { CanOpenForClient_WhenSupportConsole_ShouldFollowTheClientScopeAndItsPool(ScopeType.Client, "acme", "boreal", 5000, false); return Task.CompletedTask; }),
            ("""CanOpenForClient_WhenSupportConsole_ShouldFollowTheClientScopeAndItsPool (ScopeType.Client, "acme", null, 5000, false)""", () => { CanOpenForClient_WhenSupportConsole_ShouldFollowTheClientScopeAndItsPool(ScopeType.Client, "acme", null, 5000, false); return Task.CompletedTask; }),
            ("""CanOpenForClient_WhenSupportConsole_ShouldFollowTheClientScopeAndItsPool (ScopeType.Vm, "metz/5000", "acme", 5000, true)""", () => { CanOpenForClient_WhenSupportConsole_ShouldFollowTheClientScopeAndItsPool(ScopeType.Vm, "metz/5000", "acme", 5000, true); return Task.CompletedTask; }),
            ("""CanOpenForClient_WhenSupportConsole_ShouldFollowTheClientScopeAndItsPool (ScopeType.Vm, "metz/5001", "acme", 5000, false)""", () => { CanOpenForClient_WhenSupportConsole_ShouldFollowTheClientScopeAndItsPool(ScopeType.Vm, "metz/5001", "acme", 5000, false); return Task.CompletedTask; }),
            ("Describe_ShouldGiveAReadableDuration", () => { Describe_ShouldGiveAReadableDuration(); return Task.CompletedTask; }),
            ("NextWake_ShouldWakeAtTheNextCheckOrAtTheEndOfSession", () => { NextWake_ShouldWakeAtTheNextCheckOrAtTheEndOfSession(); return Task.CompletedTask; }),
            ("""CanOperate_WhenConsoleOnAPool_ShouldOnlyAllowItsVms ("acme", true)""", () => { CanOperate_WhenConsoleOnAPool_ShouldOnlyAllowItsVms("acme", true); return Task.CompletedTask; }),
            ("""CanOperate_WhenConsoleOnAPool_ShouldOnlyAllowItsVms ("boreal", false)""", () => { CanOperate_WhenConsoleOnAPool_ShouldOnlyAllowItsVms("boreal", false); return Task.CompletedTask; }),
            ("CanOperate_WhenConsoleOnAPool_ShouldOnlyAllowItsVms (null, false)", () => { CanOperate_WhenConsoleOnAPool_ShouldOnlyAllowItsVms(null, false); return Task.CompletedTask; }),
            ("WatchAsync_WhenConsoleClosesFirst_ShouldReturnNull", WatchAsync_WhenConsoleClosesFirst_ShouldReturnNull),
            ("WatchAsync_WhenRightsAreAlreadyRevokedAtOpening_ShouldCloseWithoutWaitingForTheInterval", WatchAsync_WhenRightsAreAlreadyRevokedAtOpening_ShouldCloseWithoutWaitingForTheInterval),
            ("""CanOperate_WhenV01Role_ShouldFollowItsBuiltInRole ("DevOps", true)""", () => { CanOperate_WhenV01Role_ShouldFollowItsBuiltInRole("DevOps", true); return Task.CompletedTask; }),
            ("""CanOperate_WhenV01Role_ShouldFollowItsBuiltInRole ("IT", true)""", () => { CanOperate_WhenV01Role_ShouldFollowItsBuiltInRole("IT", true); return Task.CompletedTask; }),
            ("""CanOperate_WhenV01Role_ShouldFollowItsBuiltInRole ("Proxmox", true)""", () => { CanOperate_WhenV01Role_ShouldFollowItsBuiltInRole("Proxmox", true); return Task.CompletedTask; }),
            ("""CanOperate_WhenV01Role_ShouldFollowItsBuiltInRole ("Support", false)""", () => { CanOperate_WhenV01Role_ShouldFollowItsBuiltInRole("Support", false); return Task.CompletedTask; }),
            ("""CanOperate_WhenV01Role_ShouldFollowItsBuiltInRole ("Wilco.Labo", false)""", () => { CanOperate_WhenV01Role_ShouldFollowItsBuiltInRole("Wilco.Labo", false); return Task.CompletedTask; }),
            ("CloseReason_WhenMaxDurationReached_ShouldCloseWhateverTheRights", () => { CloseReason_WhenMaxDurationReached_ShouldCloseWhateverTheRights(); return Task.CompletedTask; }),
            ("""VmIdOf_WhenGuestPath_ShouldReadTheVmid ("nodes/pve-node-01/qemu/5000", 5000)""", () => { VmIdOf_WhenGuestPath_ShouldReadTheVmid("nodes/pve-node-01/qemu/5000", 5000); return Task.CompletedTask; }),
            ("""VmIdOf_WhenGuestPath_ShouldReadTheVmid ("nodes/pve-node-02/lxc/200", 200)""", () => { VmIdOf_WhenGuestPath_ShouldReadTheVmid("nodes/pve-node-02/lxc/200", 200); return Task.CompletedTask; }),
            ("""VmIdOf_WhenGuestPath_ShouldReadTheVmid ("nodes/pve-node-02", 0)""", () => { VmIdOf_WhenGuestPath_ShouldReadTheVmid("nodes/pve-node-02", 0); return Task.CompletedTask; }));

        async Task WatchAsync_WhenRightsAreRevoked_ShouldReturnTheReasonAtTheNextCheck()
        {
            var checks = 0;
            var reason = await ConsoleWatchdog.WatchAsync(_ =>
            {
                checks++;
                return Task.FromResult<ConsoleCheck?>(new ConsoleCheck(true, false, true));
            }, TimeSpan.FromHours(1), TimeSpan.FromSeconds(1), TimeProvider.System, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Multiple(() =>
            {
                Assert.That(reason, Does.Contain("droit d'opérer les VM retiré"));
                Assert.That(checks, Is.EqualTo(1));
            });
        }

        void CloseReason_ShouldCloseWhenAccountDisabledRightsRevokedOrDatacenterRemoved()
        {
            var elapsed = TimeSpan.FromMinutes(10);

            Assert.Multiple(() =>
            {
                Assert.That(ConsoleSessionRules.CloseReason(elapsed, _Max, new ConsoleCheck(false, false, true)), Does.Contain("compte désactivé"));
                Assert.That(ConsoleSessionRules.CloseReason(elapsed, _Max, new ConsoleCheck(true, false, true)), Does.Contain("droit d'opérer les VM retiré"));
                Assert.That(ConsoleSessionRules.CloseReason(elapsed, _Max, new ConsoleCheck(true, true, false)), Does.Contain("datacenter retiré"));
                Assert.That(ConsoleSessionRules.CloseReason(elapsed, _Max, new ConsoleCheck(true, true, true)), Is.Null);
                Assert.That(ConsoleSessionRules.CloseReason(elapsed, _Max, new ConsoleCheck(true, true, true, Armed: false)), Does.Contain("armement terminé"),
                    "shell root : armement expiré ou retiré");
                Assert.That(ConsoleSessionRules.CloseReason(elapsed, _Max, null), Is.Null, "revérification impossible : la console continue");
            });
        }

        void Fit_ShouldKeepCloseReasonsWithinTheProtocolLimit()
        {
            var shortReason = "Console fermée : compte désactivé.";
            var longReason = string.Concat(Enumerable.Repeat("Console fermée : durée maximale atteinte. ", 6));

            var fitted = WebSocketRelay.Fit(longReason)!;
            Assert.Multiple(() =>
            {
                Assert.That(WebSocketRelay.Fit(shortReason), Is.EqualTo(shortReason));
                Assert.That(Encoding.UTF8.GetByteCount(fitted), Is.LessThanOrEqualTo(123));
                Assert.That(fitted, Does.EndWith("…"));
            });
        }

        void CanOpenForClient_WhenSupportConsole_ShouldFollowTheClientScopeAndItsPool(ScopeType scope, string scopeId, string? pool, int vmId, bool expected)
        {
            // Support: "VM access" on the client (or on a VM), never "VM console"; the VM leaving the pool closes the console.
            var grants = AccessRules.Grants([new AssignmentDto { PrincipalId = "user:1", Profile = Profiles.SupportClient, ScopeType = scope, ScopeId = scopeId }]);
            var client = new ClientDto { Code = "acme", Name = "ACME Industrie", DatacenterId = "metz", Pool = "acme" };

            Assert.Multiple(() =>
            {
                Assert.That(ConsoleSessionRules.CanOpenForClient(grants, client, vmId, pool), Is.EqualTo(expected));
                Assert.That(ConsoleSessionRules.CanOperate(grants, "metz", vmId, pool), Is.False, "la console de l'infrastructure reste fermée au support");
            });
        }

        void Describe_ShouldGiveAReadableDuration()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ConsoleSessionRules.Describe(TimeSpan.FromHours(8)), Is.EqualTo("8h"));
                Assert.That(ConsoleSessionRules.Describe(TimeSpan.FromMinutes(90)), Is.EqualTo("1h30"));
                Assert.That(ConsoleSessionRules.Describe(TimeSpan.FromMinutes(45)), Is.EqualTo("45 min"));
                Assert.That(ConsoleSessionRules.Describe(TimeSpan.FromSeconds(20)), Is.EqualTo("20 s"));
            });
        }

        void NextWake_ShouldWakeAtTheNextCheckOrAtTheEndOfSession()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ConsoleSessionRules.NextWake(TimeSpan.Zero, _Max, _Interval), Is.EqualTo(_Interval));
                Assert.That(ConsoleSessionRules.NextWake(_Max - TimeSpan.FromMinutes(2), _Max, _Interval), Is.EqualTo(TimeSpan.FromMinutes(2)));
                Assert.That(ConsoleSessionRules.NextWake(_Max + TimeSpan.FromMinutes(2), _Max, _Interval), Is.EqualTo(TimeSpan.Zero));
            });
        }

        void CanOperate_WhenConsoleOnAPool_ShouldOnlyAllowItsVms(string? pool, bool expected)
        {
            var grants = AccessRules.Grants([
                new AssignmentDto { PrincipalId = "user:1", Profile = Profiles.OperateurInfra, ScopeType = ScopeType.Pool, ScopeId = "dc/acme" }
            ]);

            Assert.That(ConsoleSessionRules.CanOperate(grants, "dc", 5000, pool), Is.EqualTo(expected));
        }

        async Task WatchAsync_WhenConsoleClosesFirst_ShouldReturnNull()
        {
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

            var reason = await ConsoleWatchdog.WatchAsync(_ => Task.FromResult<ConsoleCheck?>(new ConsoleCheck(true, true, true)), TimeSpan.FromHours(1),
                TimeSpan.FromMinutes(5), TimeProvider.System, cancellation.Token).WaitAsync(TimeSpan.FromSeconds(10));

            Assert.That(reason, Is.Null);
        }

        // <summary>A right removed between the session request and the connection left the console open for 5 min.</summary>
        async Task WatchAsync_WhenRightsAreAlreadyRevokedAtOpening_ShouldCloseWithoutWaitingForTheInterval()
        {
            var reason = await ConsoleWatchdog.WatchAsync(_ => Task.FromResult<ConsoleCheck?>(new ConsoleCheck(true, false, true)), TimeSpan.FromHours(8),
                TimeSpan.FromMinutes(5), TimeProvider.System, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

            Assert.That(reason, Does.Contain("droit d'opérer les VM retiré"));
        }

        void CanOperate_WhenV01Role_ShouldFollowItsBuiltInRole(string role, bool expected)
        {
            var grants = AccessRules.Grants(AccessRules.FromLegacyRoles("entra", [role]));

            Assert.That(ConsoleSessionRules.CanOperate(grants, "dc", 100, null), Is.EqualTo(expected));
        }

        void CloseReason_WhenMaxDurationReached_ShouldCloseWhateverTheRights() =>
            Assert.That(ConsoleSessionRules.CloseReason(_Max, _Max, new ConsoleCheck(true, true, true)), Is.EqualTo("Console fermée : durée maximale de 8h atteinte."));

        void VmIdOf_WhenGuestPath_ShouldReadTheVmid(string path, int expected) =>
            Assert.That(ConsoleSessionRules.VmIdOf(path), Is.EqualTo(expected));
    }
}
