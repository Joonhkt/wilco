using System.Reflection;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Base of Health's "Set up": registry of actions, explanations without instructions, safe actions done on their own.</summary>
[TestFixture]
public sealed class HealthFixTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Day = TimeSpan.FromHours(24);

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("Explanation_WhenAnyCheckIsExplained_ShouldNeverTellThePersonWhatToDo", () => { Explanation_WhenAnyCheckIsExplained_ShouldNeverTellThePersonWhatToDo(); return Task.CompletedTask; }),
            ("ApplyAsync_WhenTheGestureTakesUpAnotherAction_ShouldAlsoRequireItsRoleAndScope (UserRoles.Proxmox, true, false)", () => ApplyAsync_WhenTheGestureTakesUpAnotherAction_ShouldAlsoRequireItsRoleAndScope(UserRoles.Proxmox, true, false)),
            ("ApplyAsync_WhenTheGestureTakesUpAnotherAction_ShouldAlsoRequireItsRoleAndScope (UserRoles.DevOps, false, false)", () => ApplyAsync_WhenTheGestureTakesUpAnotherAction_ShouldAlsoRequireItsRoleAndScope(UserRoles.DevOps, false, false)),
            ("ApplyAsync_WhenTheGestureTakesUpAnotherAction_ShouldAlsoRequireItsRoleAndScope (UserRoles.DevOps, true, true)", () => ApplyAsync_WhenTheGestureTakesUpAnotherAction_ShouldAlsoRequireItsRoleAndScope(UserRoles.DevOps, true, true)),
            ("Registry_WhenBuiltWithTheExistingGestures_ShouldKnowThe23EPointsAndNeverRunThemAlone", () => { Registry_WhenBuiltWithTheExistingGestures_ShouldKnowThe23EPointsAndNeverRunThemAlone(); return Task.CompletedTask; }),
            ("""ApplyAsync_WhenNodesMaintenanceCoversOnlyDatacenterA_ShouldRunOnAAndRefuseB ("dcA", true)""", () => ApplyAsync_WhenNodesMaintenanceCoversOnlyDatacenterA_ShouldRunOnAAndRefuseB("dcA", true)),
            ("""ApplyAsync_WhenNodesMaintenanceCoversOnlyDatacenterA_ShouldRunOnAAndRefuseB ("dcB", false)""", () => ApplyAsync_WhenNodesMaintenanceCoversOnlyDatacenterA_ShouldRunOnAAndRefuseB("dcB", false)),
            ("ApplyAsync_WhenReplicationRerunLacksBackupsOnTheDatacenter_ShouldRefuse (dcB)", () => ApplyAsync_WhenReplicationRerunLacksBackupsOnTheDatacenter_ShouldRefuse("dcB", false)),
            ("ApplyAsync_WhenReplicationRerunLacksBackupsOnTheDatacenter_ShouldRefuse (dcA)", () => ApplyAsync_WhenReplicationRerunLacksBackupsOnTheDatacenter_ShouldRefuse("dcA", true)),
            ("TaskRerunAllowed_WhenTheFunctionOfTheRedoneActionIsMissingOnTheDatacenter_ShouldRefuse", () => { TaskRerunAllowed_WhenTheFunctionOfTheRedoneActionIsMissingOnTheDatacenter_ShouldRefuse(); return Task.CompletedTask; }),
            ("IsHeavyRead_WhenTheFixCanReachTheMachine_ShouldBeTrueUnlessOnlyTheGestureDoes", () => { IsHeavyRead_WhenTheFixCanReachTheMachine_ShouldBeTrueUnlessOnlyTheGestureDoes(); return Task.CompletedTask; }),
            ("RunSafeFixes_WhenASafeGestureIsDetected_ShouldRunItOnceAuditItAndReport", RunSafeFixes_WhenASafeGestureIsDetected_ShouldRunItOnceAuditItAndReport),
            ("RunSafeFixes_WhenTheSystemUserIsNotArmedInProduction_ShouldNotTryTheGestureButSayIt", RunSafeFixes_WhenTheSystemUserIsNotArmedInProduction_ShouldNotTryTheGestureButSayIt),
            ("HealthMarkup_WhenScanned_ShouldShowNoQueFaireAnywhere", () => { HealthMarkup_WhenScanned_ShouldShowNoQueFaireAnywhere(); return Task.CompletedTask; }),
            ("DiagnoseAsync_WhenLightRead_ShouldKeepItAndSkipTheHeavyOnes (false, 1, true)", () => DiagnoseAsync_WhenLightRead_ShouldKeepItAndSkipTheHeavyOnes(false, 1, true)),
            ("DiagnoseAsync_WhenLightRead_ShouldKeepItAndSkipTheHeavyOnes (true, 0, false)", () => DiagnoseAsync_WhenLightRead_ShouldKeepItAndSkipTheHeavyOnes(true, 0, false)),
            ("DiagnoseAsync_WhenTheCallerOnlyHasAPoolOfTheDatacenter_ShouldGiveNoDiagnosis", DiagnoseAsync_WhenTheCallerOnlyHasAPoolOfTheDatacenter_ShouldGiveNoDiagnosis),
            ("ApplyAsync_WhenThePointIsAPbsAndTheOperatorHasNoNodeMaintenance_ShouldRunWithThePbsRightOnly", ApplyAsync_WhenThePointIsAPbsAndTheOperatorHasNoNodeMaintenance_ShouldRunWithThePbsRightOnly),
            ("ApplyAsync_WhenThePbsRightCoversAnotherServer_ShouldRefuse", ApplyAsync_WhenThePbsRightCoversAnotherServer_ShouldRefuse),
            ("FixDialog_WhenABlockerHasNoGesture_ShouldShowNoTargetCardNorArming", () => { FixDialog_WhenABlockerHasNoGesture_ShouldShowNoTargetCardNorArming(); return Task.CompletedTask; }),
            ("FixDialog_WhenAMigrationNeedsAnArrivalStorage_ShouldAskItWithASingleSelectAndWaitForIt", () => { FixDialog_WhenAMigrationNeedsAnArrivalStorage_ShouldAskItWithASingleSelectAndWaitForIt(); return Task.CompletedTask; }),
            ("ForOrFix_WhenACheckHasNoDirectGesture_ShouldOfferSettle", () => { ForOrFix_WhenACheckHasNoDirectGesture_ShouldOfferSettle(); return Task.CompletedTask; }),
            ("SettleOf_WhenTheGestureIsUnique_ShouldNameItsVerbWithItsTone", () => { SettleOf_WhenTheGestureIsUnique_ShouldNameItsVerbWithItsTone(); return Task.CompletedTask; }),
            ("SettleOf_WhenOnlyRootLacksTwoFactor_ShouldOfferNoSettleButOnlyAnExplanation", () => { SettleOf_WhenOnlyRootLacksTwoFactor_ShouldOfferNoSettleButOnlyAnExplanation(); return Task.CompletedTask; }),
            ("RunSafeFixes_WhenTheSettingIsOff_ShouldRunNothing", RunSafeFixes_WhenTheSettingIsOff_ShouldRunNothing),
            ("ApplyAsync_WhenTheWindowSentWhatItShowed_ShouldPassItToTheGesture", ApplyAsync_WhenTheWindowSentWhatItShowed_ShouldPassItToTheGesture),
            ("ApplyAsync_WhenTheGestureRanTheNodeScript_ShouldReturnItsConsoleAndNoneOtherwise", ApplyAsync_WhenTheGestureRanTheNodeScript_ShouldReturnItsConsoleAndNoneOtherwise),
            ("ApplyAsync_WhenHealthIsRefreshedAfterTheGesture_ShouldNotHandItsConsoleToTheBackgroundRun", ApplyAsync_WhenHealthIsRefreshedAfterTheGesture_ShouldNotHandItsConsoleToTheBackgroundRun),
            ("ShouldRun_WhenSettingSafetyDeletionAndLastRunVary_ShouldOnlyRunSafeGesturesOncePerWindow (false, true, false, null, false)", () => { ShouldRun_WhenSettingSafetyDeletionAndLastRunVary_ShouldOnlyRunSafeGesturesOncePerWindow(false, true, false, null, false); return Task.CompletedTask; }),
            ("ShouldRun_WhenSettingSafetyDeletionAndLastRunVary_ShouldOnlyRunSafeGesturesOncePerWindow (true, false, false, null, false)", () => { ShouldRun_WhenSettingSafetyDeletionAndLastRunVary_ShouldOnlyRunSafeGesturesOncePerWindow(true, false, false, null, false); return Task.CompletedTask; }),
            ("ShouldRun_WhenSettingSafetyDeletionAndLastRunVary_ShouldOnlyRunSafeGesturesOncePerWindow (true, true, true, null, false)", () => { ShouldRun_WhenSettingSafetyDeletionAndLastRunVary_ShouldOnlyRunSafeGesturesOncePerWindow(true, true, true, null, false); return Task.CompletedTask; }),
            ("ShouldRun_WhenSettingSafetyDeletionAndLastRunVary_ShouldOnlyRunSafeGesturesOncePerWindow (true, true, false, null, true)", () => { ShouldRun_WhenSettingSafetyDeletionAndLastRunVary_ShouldOnlyRunSafeGesturesOncePerWindow(true, true, false, null, true); return Task.CompletedTask; }),
            ("ShouldRun_WhenSettingSafetyDeletionAndLastRunVary_ShouldOnlyRunSafeGesturesOncePerWindow (true, true, false, 2, false)", () => { ShouldRun_WhenSettingSafetyDeletionAndLastRunVary_ShouldOnlyRunSafeGesturesOncePerWindow(true, true, false, 2, false); return Task.CompletedTask; }),
            ("ShouldRun_WhenSettingSafetyDeletionAndLastRunVary_ShouldOnlyRunSafeGesturesOncePerWindow (true, true, false, 25, true)", () => { ShouldRun_WhenSettingSafetyDeletionAndLastRunVary_ShouldOnlyRunSafeGesturesOncePerWindow(true, true, false, 25, true); return Task.CompletedTask; }));

        void Explanation_WhenAnyCheckIsExplained_ShouldNeverTellThePersonWhatToDo()
        {
            string[] orders = ["Ouvrir", "Vérifier", "Lancer", "Relancer", "Corriger", "Régler", "Sur ", "Fiche", "Page", "Onglet", "Dans ", "Demander", "Choisir",
                "Faire", "Renommer", "Ajouter", "Les ajouter", "Rallumer", "Migrer", "Libérer", "Infrastructure :"];
            var checks = typeof(HealthCheckIds).GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                .Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!).Append("ceph.pg_degraded");
            foreach (var check in checks)
            {
                foreach (var line in HealthSolutionRules.Explanation(check) ?? [])
                {
                    Assert.That(orders.Any(o => line.StartsWith(o, StringComparison.Ordinal)), Is.False, $"{check} : « {line} » est une consigne");
                    Assert.That(line, Does.Not.Contain("ligne de commande").And.Not.Contain("pvecm").And.Not.Contain("timedatectl"), check);
                }
            }
        }

        async Task ApplyAsync_WhenTheGestureTakesUpAnotherAction_ShouldAlsoRequireItsRoleAndScope(string role, bool datacentersGrant, bool runs)
        {
            AccessGrant[] grants = datacentersGrant
                ? [Grant(Capabilities.NodesMaintenance, "dcA"), Grant(Capabilities.Datacenters, "dcA")]
                : [Grant(Capabilities.NodesMaintenance, "dcA")];
            var (service, fix, _) = BuildApply(grants);
            fix.Right.Returns(new HealthFixRight(UserRoles.ManageDatacenters, Capabilities.Datacenters));
            var user = new AppUser("u", "u@x", [role], null, null);

            if (runs)
                await service.ApplyAsync(user, "dcA", "replication-failed", "101", CancellationToken.None);
            else
                Assert.That((await Assert.ThrowsAsync<ApiException>(() => service.ApplyAsync(user, "dcA", "replication-failed", "101", CancellationToken.None)))!.StatusCode,
                    Is.EqualTo(403));
            await fix.Received(runs ? 1 : 0).ApplyAsync(Arg.Any<HealthFixContext>(), Arg.Any<CancellationToken>());
        }

        void Registry_WhenBuiltWithTheExistingGestures_ShouldKnowThe23EPointsAndNeverRunThemAlone()
        {
            var registry = new HealthFixRegistry([new ExistingHealthGestures()]);
            Assert.That(registry.Checks, Has.Count.EqualTo(23), "pbs-gc (PbsGcFix), backup-fleecing, node-ram (NodeLoadMigrateFix) et les dépôts (RepositoriesFix) ont leur propre geste");
            foreach (var check in registry.Checks)
            {
                var fix = registry.Find(check)!;
                Assert.That(fix.IsExisting && !fix.IsSafeAuto, Is.True, check);
                Assert.That(HealthSolutionRules.For(check), Is.Not.Null, $"{check} : le geste existant de la page");
            }
        }

        // Restarting a replication from Health requires "Backups" on THIS datacenter, like the other actions.
        async Task ApplyAsync_WhenReplicationRerunLacksBackupsOnTheDatacenter_ShouldRefuse(string backupsOn, bool runs)
        {
            var (service, fix, _) = BuildApply(Grant(Capabilities.NodesMaintenance, "dcA"), Grant(Capabilities.VmBackups, backupsOn));
            var right = new ReplicationRunFix(null!, null!, null!, null!).Right;
            Assert.That(right, Is.EqualTo(new HealthFixRight(UserRoles.BackupVm, Capabilities.VmBackups)));
            fix.Right.Returns(right);
            var user = new AppUser("u", "u@x", [UserRoles.Proxmox], null, null);

            if (runs)
                await service.ApplyAsync(user, "dcA", "replication-failed", "101", CancellationToken.None);
            else
                Assert.That((await Assert.ThrowsAsync<ApiException>(() => service.ApplyAsync(user, "dcA", "replication-failed", "101", CancellationToken.None)))!.StatusCode,
                    Is.EqualTo(403));
            await fix.Received(runs ? 1 : 0).ApplyAsync(Arg.Any<HealthFixContext>(), Arg.Any<CancellationToken>());
        }

        // "Retry" of failed tasks checks again the function of each redone action on the datacenter, not the role alone.
        void TaskRerunAllowed_WhenTheFunctionOfTheRedoneActionIsMissingOnTheDatacenter_ShouldRefuse()
        {
            IAccessContext Access(params AccessGrant[] grants)
            {
                var access = Substitute.For<IAccessContext>();
                access.Scope(Arg.Any<string>()).Returns(call => AccessScope.Of(grants, call.Arg<string>()));
                return access;
            }

            var operator_ = new AppUser("u", "u@x", [UserRoles.Proxmox], null, null);
            var nobody = new AppUser("v", "v@x", [UserRoles.Support], null, null);
            Assert.Multiple(() =>
            {
                Assert.That(TasksFailedRerunFix.Allowed(operator_, Access(Grant(Capabilities.VmBackups, "dcA")), "dcA", TaskRerunKind.Backup), Is.True);
                Assert.That(TasksFailedRerunFix.Allowed(operator_, Access(Grant(Capabilities.VmBackups, "dcB")), "dcA", TaskRerunKind.Backup), Is.False, "fonction sur un autre datacenter");
                Assert.That(TasksFailedRerunFix.Allowed(operator_, Access(Grant(Capabilities.VmBackups, "dcA")), "dcA", TaskRerunKind.Replication), Is.True);
                Assert.That(TasksFailedRerunFix.Allowed(operator_, Access(Grant(Capabilities.VmPower, "dcB")), "dcA", TaskRerunKind.Replication), Is.False);
                Assert.That(TasksFailedRerunFix.Allowed(operator_, Access(Grant(Capabilities.VmPower, "dcA")), "dcA", TaskRerunKind.Start), Is.True);
                Assert.That(TasksFailedRerunFix.Allowed(operator_, Access(Grant(Capabilities.VmBackups, "dcA")), "dcA", TaskRerunKind.Start), Is.False, "démarrer demande Alimentation");
                Assert.That(TasksFailedRerunFix.Allowed(nobody, Access(Grant(Capabilities.VmBackups, "dcA")), "dcA", TaskRerunKind.Backup), Is.False, "rôle absent");
            });
        }

        async Task ApplyAsync_WhenNodesMaintenanceCoversOnlyDatacenterA_ShouldRunOnAAndRefuseB(string target, bool runs)
        {
            var (service, fix, _) = BuildApply(Grant(Capabilities.NodesMaintenance, "dcA"));
            var user = new AppUser("u", "u@x", [UserRoles.Proxmox], null, null);

            if (runs)
                await service.ApplyAsync(user, target, "replication-failed", "101", CancellationToken.None);
            else
                Assert.That((await Assert.ThrowsAsync<ApiException>(() => service.ApplyAsync(user, target, "replication-failed", "101", CancellationToken.None)))!.StatusCode,
                    Is.EqualTo(403));
            await fix.Received(runs ? 1 : 0).ApplyAsync(Arg.Any<HealthFixContext>(), Arg.Any<CancellationToken>());
        }

        void IsHeavyRead_WhenTheFixCanReachTheMachine_ShouldBeTrueUnlessOnlyTheGestureDoes()
        {
            // The light read does neither SSH nor IPMI; a new action that receives them must be heavy or listed above.
            Type[] machine = [typeof(NodeSshService), typeof(INodeHardwareService), typeof(IStorageIoReader)];
            var light = typeof(IHealthFix).Assembly.GetTypes()
                .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IHealthFix).IsAssignableFrom(t))
                .Where(t => t.GetConstructors().Any(c => c.GetParameters().Any(p => machine.Contains(p.ParameterType))))
                .Where(t => !((IHealthFix)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(t)).IsHeavyRead)
                .Select(t => t.Name).Order(StringComparer.Ordinal);

            Assert.That(light, Is.EqualTo(MachineOnlyInGesture));
        }

        async Task RunSafeFixes_WhenASafeGestureIsDetected_ShouldRunItOnceAuditItAndReport()
        {
            var (service, safe, deletion, audit, notifications) = Build(enabled: true);

            Assert.That(await service.RunSafeFixesAsync(CancellationToken.None), Is.EqualTo(1));
            Assert.That(await service.RunSafeFixesAsync(CancellationToken.None), Is.Zero, "une fois par fenêtre de temps");
            await safe.Received(1).ApplyAsync(Arg.Is<HealthFixContext>(c => c.Auto && c.TargetId == "dc1"), Arg.Any<CancellationToken>());
            await deletion.DidNotReceive().ApplyAsync(Arg.Any<HealthFixContext>(), Arg.Any<CancellationToken>());
            await audit.Received(1).LogAsync(AppUser.System, AuditActions.HealthAutoFix, Arg.Any<string>(), "dc1|replication-failed|101", Arg.Any<AuditContext?>());
            await notifications.ReceivedWithAnyArgs(1).NotifyItAsync(default!, default, default, default, default!);
        }

        async Task RunSafeFixes_WhenTheSystemUserIsNotArmedInProduction_ShouldNotTryTheGestureButSayIt()
        {
            // In Production, the veto refuses the system user that is never armed; the action is not attempted on its own (nor audited as failed), the
            // report says so.
            var (service, safe, _, audit, notifications) = Build(enabled: true, armed: false);

            Assert.That(await service.RunSafeFixesAsync(CancellationToken.None), Is.EqualTo(1));
            await safe.DidNotReceive().ApplyAsync(Arg.Any<HealthFixContext>(), Arg.Any<CancellationToken>());
            await audit.DidNotReceiveWithAnyArgs().LogAsync(default!, default!, default!, default!, default);
            await notifications.Received(1).NotifyItAsync(Arg.Is<Func<NotificationText>>(f => f().Body.Contains(Messages.Sante_AutoFix_NotArmed)), Arg.Any<NotificationPerson?>(),
                Arg.Any<bool>(), Arg.Any<NotificationLink?>(), Arg.Any<AppUser>(), Arg.Any<IReadOnlyCollection<IntegrationType>?>());
        }

        void HealthMarkup_WhenScanned_ShouldShowNoQueFaireAnywhere()
        {
            var root = RepositoryRoot();
            var files = Directory.GetFiles(Path.Combine(root, "Wilco.Web", "Pages", "Health"), "*.razor");
            Assert.That(files, Is.Not.Empty);
            Assert.That(File.Exists(Path.Combine(root, "Wilco.Web", "Pages", "Health", "HealthStepsDialog.razor")), Is.False, "remplacée par HealthFixDialog");
            foreach (var file in files)
                Assert.That(File.ReadAllText(file), Does.Not.Contain("Que faire").IgnoreCase, Path.GetFileName(file));
        }

        async Task DiagnoseAsync_WhenLightRead_ShouldKeepItAndSkipTheHeavyOnes(bool heavy, int reads, bool answered)
        {
            var (service, fix, _) = BuildApply(Grant(Capabilities.Infrastructure, "dcA"));
            fix.IsHeavyRead.Returns(heavy);

            var first = await service.DiagnoseAsync(AppUser.System, "dcA", "replication-failed", "101", CancellationToken.None, light: true);
            await service.DiagnoseAsync(AppUser.System, "dcA", "replication-failed", "101", CancellationToken.None, light: true);

            Assert.That(first is not null, Is.EqualTo(answered));
            await fix.Received(reads).DiagnoseAsync(Arg.Any<HealthFixContext>(), Arg.Any<CancellationToken>());
        }

        // An account limited to a pool sees the items of its VMs, never their diagnosis (reads of the whole datacenter).
        async Task DiagnoseAsync_WhenTheCallerOnlyHasAPoolOfTheDatacenter_ShouldGiveNoDiagnosis()
        {
            var (service, fix, _) = BuildApply(new AccessGrant(Capabilities.Infrastructure, ScopeType.Pool, AccessRules.PoolScopeId("dcA", "client-a"), "dcA"));

            Assert.That(await service.DiagnoseAsync(AppUser.System, "dcA", "replication-failed", "101", CancellationToken.None), Is.Null);
            await fix.DidNotReceive().DiagnoseAsync(Arg.Any<HealthFixContext>(), Arg.Any<CancellationToken>());
        }

        async Task ApplyAsync_WhenThePointIsAPbsAndTheOperatorHasNoNodeMaintenance_ShouldRunWithThePbsRightOnly()
        {
            var (service, fix, _) = BuildApply(new AccessGrant(Capabilities.PbsOperate, ScopeType.All, null, null), new AccessGrant(Capabilities.Pbs, ScopeType.All, null, null),
                Grant(Capabilities.NodesMaintenance, "dcA"));
            fix.Right.Returns(new HealthFixRight(UserRoles.OperatePbs, Capabilities.PbsOperate));
            var user = new AppUser("u", "u@x", [UserRoles.Proxmox], null, null);

            await service.ApplyAsync(user, "dcB", "replication-failed", "101", CancellationToken.None);

            await fix.Received(1).ApplyAsync(Arg.Any<HealthFixContext>(), Arg.Any<CancellationToken>());
        }

        async Task ApplyAsync_WhenThePbsRightCoversAnotherServer_ShouldRefuse()
        {
            var (service, fix, _) = BuildApply(new AccessGrant(Capabilities.PbsOperate, ScopeType.PbsServer, "dcA", "dcA"),
                new AccessGrant(Capabilities.Pbs, ScopeType.All, null, null));
            fix.Right.Returns(new HealthFixRight(UserRoles.OperatePbs, Capabilities.PbsOperate));
            var user = new AppUser("u", "u@x", [UserRoles.Proxmox], null, null);

            await Assert.ThrowsAsync<ApiException>(() => service.ApplyAsync(user, "dcB", "replication-failed", "101", CancellationToken.None));
            await fix.DidNotReceive().ApplyAsync(Arg.Any<HealthFixContext>(), Arg.Any<CancellationToken>());

            await service.ApplyAsync(user, "dcA", "replication-failed", "101", CancellationToken.None);
            await fix.Received(1).ApplyAsync(Arg.Any<HealthFixContext>(), Arg.Any<CancellationToken>());
        }

        void FixDialog_WhenAMigrationNeedsAnArrivalStorage_ShouldAskItWithASingleSelectAndWaitForIt()
        {
            // The list only appears if the diagnosis carries destination storages; "Migrate the VM" greyed out until something is chosen.
            var markup = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Health", "HealthFixDialog.razor"));
            var block = markup.IndexOf("@if (fix.Arrival is { } arrival)", StringComparison.Ordinal);

            Assert.That(block, Is.GreaterThan(0));
            Assert.That(markup.IndexOf("<SingleSelect", block, StringComparison.Ordinal), Is.LessThan(markup.IndexOf("@if (fix.Zones.Count > 1)", StringComparison.Ordinal)));
            Assert.That(markup, Does.Contain("(shown.Arrival is not null && _Arrival is null)"));
            Assert.That(markup, Does.Contain("HealthFixArrival.With(fix.Shown, _Arrival)"));
        }

        void FixDialog_WhenABlockerHasNoGesture_ShouldShowNoTargetCardNorArming()
        {
            // A block without an action only has "Close" in the footer; the target and arming card is only shown with an action.
            var markup = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Health", "HealthFixDialog.razor"));
            var card = markup.IndexOf("<OperationTargetCard", StringComparison.Ordinal);
            var guard = markup.LastIndexOf("else if (", card, StringComparison.Ordinal);

            Assert.That(markup[guard..card], Does.Contain("fix.Gesture is not null"));
        }

        void ForOrFix_WhenACheckHasNoDirectGesture_ShouldOfferSettle()
        {
            Assert.That(HealthSolutionRules.Settle.Tone, Is.EqualTo(ActionTones.OfLabel(HealthSolutionRules.Settle.Label)));
        }

        void SettleOf_WhenTheGestureIsUnique_ShouldNameItsVerbWithItsTone()
        {
            var corosync = HealthSolutionRules.SettleOf("corosync-single-link", null)!;
            Assert.That(corosync.Label, Is.EqualTo(Messages.Sante_Fix_Corosync_Gesture));
            Assert.That(corosync.Tone, Is.EqualTo(ActionTones.OfLabel(corosync.Label) ?? HealthSolutionRules.Settle.Tone));
            Assert.That(HealthSolutionRules.SettleOf("tasks-failed", null)!.Label, Is.EqualTo(Messages.Sante_Fix_Tasks_Gesture));
        }

        void SettleOf_WhenOnlyRootLacksTwoFactor_ShouldOfferNoSettleButOnlyAnExplanation()
        {
            HealthItemDto[] root = [new() { Label = "root@pam" }];
            HealthItemDto[] mixed = [new() { Label = "root@pam" }, new() { Label = "ana@pve" }];
            Assert.That(HealthSolutionRules.SettleOf("account-2fa", root), Is.Null);
            Assert.That(HealthSolutionRules.SettleOf("account-2fa", mixed)!.Label, Is.EqualTo(Messages.Sante_Fix_Accounts_Gesture));
        }

        async Task RunSafeFixes_WhenTheSettingIsOff_ShouldRunNothing()
        {
            var (service, safe, _, _, _) = Build(enabled: false);
            Assert.That(await service.RunSafeFixesAsync(CancellationToken.None), Is.Zero);
            await safe.DidNotReceive().ApplyAsync(Arg.Any<HealthFixContext>(), Arg.Any<CancellationToken>());
        }

        async Task ApplyAsync_WhenTheWindowSentWhatItShowed_ShouldPassItToTheGesture()
        {
            var (service, fix, _) = BuildApply(Grant(Capabilities.NodesMaintenance, "dcA"));

            await service.ApplyAsync(AppUser.System, "dcA", "replication-failed", "101", CancellationToken.None, "pve1 /dev/sdc");

            await fix.Received(1).ApplyAsync(Arg.Is<HealthFixContext>(c => c.Shown == "pve1 /dev/sdc"), Arg.Any<CancellationToken>());
        }

        // Console: what the script wrote during the action comes back in the result (dialog, folded); an action without a script has none.
        async Task ApplyAsync_WhenTheGestureRanTheNodeScript_ShouldReturnItsConsoleAndNoneOtherwise()
        {
            var (service, fix, _) = BuildApply(Grant(Capabilities.NodesMaintenance, "dcA"));
            fix.ApplyAsync(Arg.Any<HealthFixContext>(), Arg.Any<CancellationToken>()).Returns(_ =>
            {
                HealthFixOutput.Current?.Add("pve1", NodeSshCommand.KernelPurge, "removed=proxmox-kernel-6.8\npurged=0\n", "");
                return Task.FromResult(new OperationResult { Done = "ok" });
            });
            var ran = await service.ApplyAsync(AppUser.System, "dcA", "replication-failed", "101", CancellationToken.None);

            fix.ApplyAsync(Arg.Any<HealthFixContext>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(new OperationResult { Done = "ok" }));
            var silent = await service.ApplyAsync(AppUser.System, "dcA", "replication-failed", "101", CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(ran?.Output, Is.EqualTo("# pve1 : kernel-purge\nremoved=proxmox-kernel-6.8\npurged=0"));
                Assert.That(ran?.Done, Is.EqualTo("ok"), "le reste du résultat gardé");
                Assert.That(silent?.Output, Is.Null, "sans script : aucune console, rien gardé du geste d'avant");
                Assert.That(HealthFixOutput.Current, Is.Null, "hors d'un geste : aucun collecteur");
            });
        }

        // Health rerun after the action goes off in the background (then the safe actions done on their own): it does not inherit the action's
        // console, otherwise a script launched later would write into the console of an already returned action (and would carry it in the details of
        // its own failure).
        async Task ApplyAsync_WhenHealthIsRefreshedAfterTheGesture_ShouldNotHandItsConsoleToTheBackgroundRun()
        {
            var (_, fix, health) = BuildApply(Grant(Capabilities.NodesMaintenance, "dcA"));
            var provider = Substitute.For<IServiceProvider>();
            provider.GetService(typeof(IHealthService)).Returns(health);
            var access = Substitute.For<IAccessContext>();
            access.Scope(Arg.Any<string>()).Returns(call => AccessScope.Of([Grant(Capabilities.NodesMaintenance, "dcA")], call.Arg<string>()));
            var service = new HealthFixService(new HealthFixRegistry([fix]), health, new HealthAfterChange(provider),
                Substitute.For<ISettingsService>(), Substitute.For<IAuditService>(), Substitute.For<INotificationService>(), TimeProvider.System, access,
                Substitute.For<IArmingService>(), Substitute.For<IDatacenterRepository>(), Substitute.For<IPbsServerRepository>(), NullLogger<HealthFixService>.Instance);
            HealthFixOutput? during = null, inherited = null;
            var refreshed = false;
            fix.ApplyAsync(Arg.Any<HealthFixContext>(), Arg.Any<CancellationToken>()).Returns(_ =>
            {
                during = HealthFixOutput.Current;
                during?.Add("pve1", NodeSshCommand.KernelPurge, "purged=1\n", "");
                return Task.FromResult(new OperationResult());
            });
            health.When(h => h.RefreshAfterChange("dcA")).Do(_ => (refreshed, inherited) = (true, HealthFixOutput.Current));

            var ran = await service.ApplyAsync(AppUser.System, "dcA", "replication-failed", "101", CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(during, Is.Not.Null, "pendant le geste : la console est ouverte");
                Assert.That(refreshed, Is.True, "la Santé est relancée");
                Assert.That(inherited, Is.Null, "la relance de fond ne voit plus la console du geste");
                Assert.That(ran?.Output, Is.EqualTo("# pve1 : kernel-purge\npurged=1"), "la console du geste est rendue quand même");
            });
        }

        void ShouldRun_WhenSettingSafetyDeletionAndLastRunVary_ShouldOnlyRunSafeGesturesOncePerWindow(bool enabled, bool safe, bool deletion, int? hoursAgo,
        bool expected) =>
            Assert.That(HealthAutoFixRules.ShouldRun(enabled, safe, deletion, hoursAgo is { } h ? Now.AddHours(-h) : null, Now, Day), Is.EqualTo(expected));
    }

    [Test]
    public async Task DiagnoseRowsAsync_WhenABlockHasSeveralPoints_ShouldAnswerInOneCallWhatEachLightReadAnswers()
    {
        // Speed: the page read one GET per item; one call per block returns the same diagnoses, without the item in error.
        var fix = Fix("node-swap", safe: false, deletion: false);
        fix.DiagnoseAsync(Arg.Is<HealthFixContext>(c => c.Finding.Subject == "pve2"), Arg.Any<CancellationToken>()).Returns<HealthFixDiagnosis>(_ => throw new HttpRequestException("ko"));
        var health = Substitute.For<IHealthService>();
        HealthFindingDto Finding(string check, string subject) => new() { Category = "c", Title = "t", Check = check, Subject = subject };
        health.GetLastAsync(Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(new HealthReportDto
        {
            Sections =
            [
                new HealthSectionDto { Id = "dcA", Name = "A", Findings = [Finding("node-swap", "pve1"), Finding("node-swap", "pve2"), Finding("node-swap", "pve3"), Finding("info-only", "x")] },
                new HealthSectionDto { Id = "dcB", Name = "B", Findings = [Finding("node-swap", "pve9")] }
            ]
        });
        var everything = Substitute.For<IAccessContext>();
        everything.Scope(Arg.Any<string>()).Returns(AccessScope.Everything);
        var service = new HealthFixService(new HealthFixRegistry([fix]), health, new HealthAfterChange(Substitute.For<IServiceProvider>()),
            Substitute.For<ISettingsService>(), Substitute.For<IAuditService>(), Substitute.For<INotificationService>(), TimeProvider.System, everything,
            Substitute.For<IArmingService>(), Substitute.For<IDatacenterRepository>(), Substitute.For<IPbsServerRepository>(), NullLogger<HealthFixService>.Instance);

        var rows = await service.DiagnoseRowsAsync(AppUser.System, "dcA", CancellationToken.None);
        var single = await service.DiagnoseAsync(AppUser.System, "dcA", "node-swap", "pve1", CancellationToken.None, light: true);

        Assert.That(rows.Select(r => (r.Check, r.Subject, r.TargetId, r.Gesture)), Is.EqualTo(new[] { ("node-swap", (string?)"pve1", "dcA", (string?)"Relancer"), ("node-swap", "pve3", "dcA", "Relancer") }));
        Assert.That(single, Is.SameAs(rows[0]), "même lecture légère, gardée 30 s");
    }

    private static IHealthFix Fix(string check, bool safe, bool deletion)
    {
        var fix = Substitute.For<IHealthFix>();
        fix.Checks.Returns([check]);
        fix.IsSafeAuto.Returns(safe);
        fix.IsDeletion.Returns(deletion);
        fix.IsExisting.Returns(false);
        fix.DiagnoseAsync(Arg.Any<HealthFixContext>(), Arg.Any<CancellationToken>()).Returns(new HealthFixDiagnosis("cause", "Relancer"));
        fix.ApplyAsync(Arg.Any<HealthFixContext>(), Arg.Any<CancellationToken>()).Returns(new OperationResult());
        return fix;
    }

    /// <summary>Actions that receive SSH or IPMI but only use them at action time, never in the light diagnosis of the line (EntryPointFix:
    /// trials in the dialog only).</summary>
    private static readonly string[] MachineOnlyInGesture =
    [
        "AccountTwoFactorFix", "CorosyncLinkDownFix", "DiskReplacementFix", "EntryPointFix", "HostTimezonesFix", "LvmThinMetadataFix", "MtuAlignFix", "QDeviceDownFix",
        "ReplicationRunFix", "RepositoriesFix", "TwoNodesQDeviceFix", "ZfsPoolFix"
    ];

    private static AccessGrant Grant(string capability, string datacenter) => new(capability, ScopeType.Datacenter, datacenter, datacenter);

    /// <summary>The short diagnosis is kept per person: never handed over from the full rights to a "view as", nor kept from it.</summary>
    [Test]
    public async Task DiagnoseAsync_WhenTheSamePersonViewsAsSomeoneElse_ShouldReadAgainWithTheirRights()
    {
        var access = Substitute.For<IAccessContext>();
        var (service, fix, _) = BuildApply(access, Grant(Capabilities.Infrastructure, "dcA"));
        Task<HealthFixDto?> ReadAsync() => service.DiagnoseAsync(AppUser.System, "dcA", "replication-failed", "101", CancellationToken.None, light: true);

        var mine = await ReadAsync();
        access.Current.Returns(new EffectiveAccessDto { PrincipalId = "group:other", ViewAs = true });
        access.Scope(Arg.Any<string>()).Returns(AccessScope.Of([], Capabilities.Infrastructure));
        var viewed = await ReadAsync();

        Assert.That(mine, Is.Not.Null);
        Assert.That(viewed, Is.Null);
        await fix.Received(1).DiagnoseAsync(Arg.Any<HealthFixContext>(), Arg.Any<CancellationToken>());
    }

    private static (HealthFixService, IHealthFix, IHealthService) BuildApply(params AccessGrant[] grants) => BuildApply(Substitute.For<IAccessContext>(), grants);

    private static (HealthFixService, IHealthFix, IHealthService) BuildApply(IAccessContext access, params AccessGrant[] grants)
    {
        var fix = Fix("replication-failed", safe: false, deletion: false);
        var health = Substitute.For<IHealthService>();
        HealthSectionDto Section(string id) => new()
        {
            Id = id, Name = id, Findings = [new HealthFindingDto { Category = "c", Title = "t", Check = "replication-failed", Subject = "101" }]
        };
        health.GetLastAsync(Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(new HealthReportDto { Sections = [Section("dcA"), Section("dcB")] });
        access.Scope(Arg.Any<string>()).Returns(call => AccessScope.Of(grants, call.Arg<string>()));
        var service = new HealthFixService(new HealthFixRegistry([fix]), health, new HealthAfterChange(Substitute.For<IServiceProvider>()),
            Substitute.For<ISettingsService>(), Substitute.For<IAuditService>(), Substitute.For<INotificationService>(), TimeProvider.System, access,
            Substitute.For<IArmingService>(), Substitute.For<IDatacenterRepository>(), Substitute.For<IPbsServerRepository>(), NullLogger<HealthFixService>.Instance);
        return (service, fix, health);
    }

    private static (HealthFixService, IHealthFix, IHealthFix, IAuditService, INotificationService) Build(bool enabled, bool armed = true, bool waits = false)
    {
        var safe = Fix("replication-failed", safe: true, deletion: false);
        var deletion = Fix("storage-full", safe: true, deletion: true);
        var health = Substitute.For<IHealthService>();
        HealthFindingDto Finding(string check, string subject) => new() { Category = "c", Title = check, Check = check, Subject = subject };
        health.CurrentSectionsAsync(Arg.Any<CancellationToken>()).Returns([
            new HealthSectionDto { Id = "dc1", Name = "DC 1", Findings = [Finding("replication-failed", "101"), Finding("storage-full", "local")] }
        ]);
        var settings = Substitute.For<ISettingsService>();
        settings.GetBoolean(HealthSettings.SafeFixesAuto).Returns(enabled);
        settings.GetInteger(HealthSettings.SafeFixesWindowHours).Returns(24L);
        var audit = Substitute.For<IAuditService>();
        var notifications = Substitute.For<INotificationService>();
        var dc1 = new DatacenterRecord { Id = "dc1", Name = "DC 1", ApiUrl = "https://dc1:8006", TokenId = "t", TokenSecret = "s", Protection = DatacenterProtection.Production };
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAsync("dc1", Arg.Any<CancellationToken>()).Returns(dc1);
        if (waits)
            datacenters.GetAutomaticWaitsAsync(Arg.Any<CancellationToken>()).Returns(new Dictionary<string, bool> { ["dc1"] = false });
        var arming = Substitute.For<IArmingService>();
        arming.IsArmed(AppUser.System.Id, dc1).Returns(armed);
        var service = new HealthFixService(new HealthFixRegistry([safe, deletion]), health, new HealthAfterChange(Substitute.For<IServiceProvider>()), settings, audit,
            notifications, TimeProvider.System, Substitute.For<IAccessContext>(), arming, datacenters, Substitute.For<IPbsServerRepository>(),
            NullLogger<HealthFixService>.Instance);
        return (service, safe, deletion, audit, notifications);
    }

    [Test]
    public async Task RunSafeFixes_WhenTheAutomaticTasksAreNotAllowedYet_ShouldLeaveTheDatacenterAlone()
    {
        var (service, safe, _, _, _) = Build(enabled: true, waits: true);

        Assert.That(await service.RunSafeFixesAsync(CancellationToken.None), Is.Zero);
        await safe.DidNotReceive().ApplyAsync(Arg.Any<HealthFixContext>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task GesteBloqueNEstPasRetenteSeulNiAudite()
    {
        // A safe action whose diagnosis has a reason not to act (token without rights, datastore full): no action, no failure audit, the line
        // says "not done on its own".
        var (service, safe, _, audit, notifications) = Build(enabled: true);
        safe.DiagnoseAsync(Arg.Any<HealthFixContext>(), Arg.Any<CancellationToken>()).Returns(new HealthFixDiagnosis("cause", "Relancer", Blocker: "jeton sans droits"));

        Assert.That(await service.RunSafeFixesAsync(CancellationToken.None), Is.EqualTo(1));
        await safe.DidNotReceive().ApplyAsync(Arg.Any<HealthFixContext>(), Arg.Any<CancellationToken>());
        await audit.DidNotReceiveWithAnyArgs().LogAsync(default!, default!, default!, default!, default);
        await notifications.Received(1).NotifyItAsync(
            Arg.Is<Func<NotificationText>>(f => f().Body.Contains(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Sante_AutoFix_Blocked, "jeton sans droits"))),
            Arg.Any<NotificationPerson?>(), Arg.Any<bool>(), Arg.Any<NotificationLink?>(), Arg.Any<AppUser>(), Arg.Any<IReadOnlyCollection<IntegrationType>?>());
    }
}
