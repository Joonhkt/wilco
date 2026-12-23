using System.Reflection;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class OperationCodesTests
{
    private static readonly HashSet<int> _Objects =
    [
        .. typeof(OperationObjects).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (int)f.GetValue(null)!)
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("LaboGestures_WhenJobOfTheLabo_ShouldHaveOneCodePerGesture", LaboGestures_WhenJobOfTheLabo_ShouldHaveOneCodePerGesture),
            ("DockerHostGestures_WhenSavedOrForgotten_ShouldFollowTheTable", DockerHostGestures_WhenSavedOrForgotten_ShouldFollowTheTable),
            ("ForAudit_WhenEndpointActionOnPbs_ShouldUseThePbsObject", ForAudit_WhenEndpointActionOnPbs_ShouldUseThePbsObject),
            ("ForTool_WhenKnownOrUnknownTool_ShouldGiveItsCodeOrRunTool", ForTool_WhenKnownOrUnknownTool_ShouldGiveItsCodeOrRunTool),
            ("ForAudit_WhenHostActionOnAPbs_ShouldUseThePbsObject", ForAudit_WhenHostActionOnAPbs_ShouldUseThePbsObject),
            ("ForAudit_WhenGuestAction_ShouldFollowTheEntityType", ForAudit_WhenGuestAction_ShouldFollowTheEntityType),
            ("ForAudit_WhenSameActionOnAnotherEntity_ShouldUseItsOwnObject", ForAudit_WhenSameActionOnAnotherEntity_ShouldUseItsOwnObject),
            ("ForAudit_WhenAnyCode_ShouldUseAKnownObjectAndATwoDigitFunction", ForAudit_WhenAnyCode_ShouldUseAKnownObjectAndATwoDigitFunction),
            ("Maintenance_WhenLaunchedNowOrAtItsTime_ShouldTakeRunToolOrScheduleOnTheHost", Maintenance_WhenLaunchedNowOrAtItsTime_ShouldTakeRunToolOrScheduleOnTheHost),
            ("ForAudit_WhenAnyAuditedAction_ShouldHaveACode", ForAudit_WhenAnyAuditedAction_ShouldHaveACode),
            ("ForAudit_WhenTwoActionsShareACode_ShouldBeAGestureListedUnderTheSameNumber", ForAudit_WhenTwoActionsShareACode_ShouldBeAGestureListedUnderTheSameNumber),
            ("ForTool_WhenAnyToolId_ShouldUseAKnownObject", ForTool_WhenAnyToolId_ShouldUseAKnownObject),
            ("ForAudit_WhenUnknownAction_ShouldReturnNull", ForAudit_WhenUnknownAction_ShouldReturnNull),
            ("ForAudit_WhenNetworkElementAdded_ShouldBeAnOtherActiveElement", ForAudit_WhenNetworkElementAdded_ShouldBeAnOtherActiveElement),
            ("""ForStopTask_WhenTaskOfAnObject_ShouldUseThatObject ("qmstart", "104", EndpointKind.Pve, "1199")""", () => ForStopTask_WhenTaskOfAnObject_ShouldUseThatObject("qmstart", "104", EndpointKind.Pve, "1199")),
            ("""ForStopTask_WhenTaskOfAnObject_ShouldUseThatObject ("vzdump", "104", EndpointKind.Pve, "1199")""", () => ForStopTask_WhenTaskOfAnObject_ShouldUseThatObject("vzdump", "104", EndpointKind.Pve, "1199")),
            ("""ForStopTask_WhenTaskOfAnObject_ShouldUseThatObject ("vzstart", "200", EndpointKind.Pve, "1299")""", () => ForStopTask_WhenTaskOfAnObject_ShouldUseThatObject("vzstart", "200", EndpointKind.Pve, "1299")),
            ("""ForStopTask_WhenTaskOfAnObject_ShouldUseThatObject ("aptupdate", null, EndpointKind.Pve, "2399")""", () => ForStopTask_WhenTaskOfAnObject_ShouldUseThatObject("aptupdate", null, EndpointKind.Pve, "2399")),
            ("""ForStopTask_WhenTaskOfAnObject_ShouldUseThatObject ("garbage_collection", "store1", EndpointKind.Pbs, "3199")""", () => ForStopTask_WhenTaskOfAnObject_ShouldUseThatObject("garbage_collection", "store1", EndpointKind.Pbs, "3199")),
            ("ForAudit_WhenGuestNotes_ShouldBeItsOwnConfigurationGesture", ForAudit_WhenGuestNotes_ShouldBeItsOwnConfigurationGesture));

        void LaboGestures_WhenJobOfTheLabo_ShouldHaveOneCodePerGesture()
        {
            OperationCode[] gestures =
            [
                OperationCodes.LaboGestures.Create, OperationCodes.LaboGestures.Snapshot, OperationCodes.LaboGestures.Rollback,
                OperationCodes.LaboGestures.SnapshotDelete, OperationCodes.LaboGestures.Delete, OperationCodes.LaboGestures.Configure,
                OperationCodes.LaboGestures.Shutdown
            ];

            Assert.Multiple(() =>
            {
                Assert.That(gestures.Select(g => g.Object), Is.All.EqualTo(OperationObjects.LaboEnvironment), "environnement du labo : 53");
                Assert.That(gestures.Distinct().Count(), Is.EqualTo(gestures.Length), "un code par geste");
                Assert.That(OperationCodes.LaboGestures.Create.ToString(), Is.EqualTo("5371"));
                Assert.That(OperationCodes.LaboGestures.Snapshot.ToString(), Is.EqualTo("5341"));
            });
        }

        void DockerHostGestures_WhenSavedOrForgotten_ShouldFollowTheTable()
        {
            // docs/numeros.md, Docker host: 71 connect, 75 modify, 73 remove (forgetting the connection is not connecting it).
            Assert.Multiple(() =>
            {
                Assert.That(OperationCodes.DockerHostGestures.Save(existing: false).ToString(), Is.EqualTo("1671"));
                Assert.That(OperationCodes.DockerHostGestures.Save(existing: true).ToString(), Is.EqualTo("1675"));
                Assert.That(OperationCodes.DockerHostGestures.Forget.ToString(), Is.EqualTo("1673"));
                Assert.That(OperationCodes.DockerHostGestures.InstallKey.ToString(), Is.EqualTo("1652"), "poser la clé");
            });
        }

        void ForAudit_WhenEndpointActionOnPbs_ShouldUseThePbsObject()
        {
            Assert.Multiple(() =>
            {
                Assert.That(OperationCodes.ForAudit(AuditActions.Create, AuditEntityTypes.Datacenter)!.Value.ToString(), Is.EqualTo("2171"));
                Assert.That(OperationCodes.ForAudit(AuditActions.Create, AuditEntityTypes.PbsServer)!.Value.ToString(), Is.EqualTo("3171"));
                Assert.That(OperationCodes.ForAudit(AuditActions.Arm, AuditEntityTypes.Security, EndpointKind.Pbs)!.Value.ToString(), Is.EqualTo("3194"));
                Assert.That(OperationCodes.ForAudit(AuditActions.AccessDenied, AuditEntityTypes.Security)!.Value.ToString(), Is.EqualTo("2196"));
            });
        }

        void ForTool_WhenKnownOrUnknownTool_ShouldGiveItsCodeOrRunTool()
        {
            Assert.Multiple(() =>
            {
                Assert.That(OperationCodes.ForTool(ToolIds.Maintenance).ToString(), Is.EqualTo("2387"));
                Assert.That(OperationCodes.ForTool(ToolIds.Migration).ToString(), Is.EqualTo("1121"));
                Assert.That(OperationCodes.ForTool("labo").ToString(), Is.EqualTo("2197"));
                Assert.That(OperationCodes.ForTool("inconnu", EndpointKind.Pbs).ToString(), Is.EqualTo("3197"));
            });
        }

        void ForAudit_WhenHostActionOnAPbs_ShouldUseThePbsObject()
        {
            Assert.Multiple(() =>
            {
                Assert.That(OperationCodes.ForAudit(AuditActions.NodeUpgrade, AuditEntityTypes.Node, EndpointKind.Pbs)!.Value.ToString(), Is.EqualTo("3181"));
                Assert.That(OperationCodes.ForAudit(AuditActions.NodeSshScript, AuditEntityTypes.Node, EndpointKind.Pbs)!.Value.ToString(), Is.EqualTo("3183"));
                Assert.That(OperationCodes.ForAudit(AuditActions.SubscriptionNag, AuditEntityTypes.Node, EndpointKind.Pbs)!.Value.ToString(), Is.EqualTo("3185"));
                Assert.That(OperationCodes.ForAudit(AuditActions.NodeUpgrade, AuditEntityTypes.Node)!.Value.ToString(), Is.EqualTo("2381"), "hôte d'un datacenter");
            });
        }

        void ForAudit_WhenGuestAction_ShouldFollowTheEntityType()
        {
            Assert.Multiple(() =>
            {
                Assert.That(OperationCodes.ForAudit(AuditActions.Reboot, AuditEntityTypes.VirtualMachine)!.Value.ToString(), Is.EqualTo("1113"));
                Assert.That(OperationCodes.ForAudit(AuditActions.Reboot, AuditEntityTypes.Container)!.Value.ToString(), Is.EqualTo("1213"));
                Assert.That(OperationCodes.ForAudit(AuditActions.Backup, AuditEntityTypes.Container)!.Value.ToString(), Is.EqualTo("1231"));
            });
        }

        void ForAudit_WhenSameActionOnAnotherEntity_ShouldUseItsOwnObject()
        {
            Assert.Multiple(() =>
            {
                Assert.That(OperationCodes.ForAudit(AuditActions.Update, AuditEntityTypes.Node)!.Value.ToString(), Is.EqualTo("2375"));
                Assert.That(OperationCodes.ForAudit(AuditActions.Delete, AuditEntityTypes.Network)!.Value.ToString(), Is.EqualTo("4473"));
                Assert.That(OperationCodes.ForAudit(AuditActions.SettingUpdate, AuditEntityTypes.Setting)!.Value.ToString(), Is.EqualTo("9451"));
                // Snapshot deletion planned on a VM: the snapshot action of the VM or the LXC, never that of the datacenter (21751).
                Assert.That(OperationCodes.ForAudit(SnapshotExpiryRules.AuditActionOf(false), AuditEntityTypes.VirtualMachine)!.Value.ToString(), Is.EqualTo("1143"));
                Assert.That(OperationCodes.ForAudit(SnapshotExpiryRules.AuditActionOf(false), AuditEntityTypes.Container)!.Value.ToString(), Is.EqualTo("1243"));
            });
        }

        void ForAudit_WhenAnyCode_ShouldUseAKnownObjectAndATwoDigitFunction()
        {
            var codes = AuditActions.All.Select(a => OperationCodes.ForAudit(a, null)!.Value).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(codes.Where(c => !_Objects.Contains(c.Object)), Is.Empty);
                Assert.That(codes.Where(c => c.Function is < 11 or > 99), Is.Empty);
            });
        }

        void Maintenance_WhenLaunchedNowOrAtItsTime_ShouldTakeRunToolOrScheduleOnTheHost()
        {
            Assert.Multiple(() =>
            {
                Assert.That(OperationCodes.MaintenanceNow.ToString(), Is.EqualTo("2397"), "tout de suite : lancer un outil");
                Assert.That(OperationCodes.MaintenanceScheduled.ToString(), Is.EqualTo("2387"), "programmée : inchangé");
            });
        }

        void ForAudit_WhenAnyAuditedAction_ShouldHaveACode()
        {
            // Every audited action writes something (or traces an action: console, refusal): it must have its code (docs/numeros.md).
            var missing = AuditActions.All.Where(a => OperationCodes.ForAudit(a, null) is null).ToList();

            Assert.That(missing, Is.Empty, "Action auditée sans code : l'ajouter à OperationCodes et à docs/numeros.md");
        }

        void ForAudit_WhenTwoActionsShareACode_ShouldBeAGestureListedUnderTheSameNumber()
        {
            // A code is never reused for another action (docs/numeros.md); only actions filed "under the same code" share it.
            string[][] sameGestures =
            [
                [AuditActions.SetOnboot, AuditActions.SetStartup], [AuditActions.Restore, AuditActions.BackupFileRestore],
                [AuditActions.NodeSetup, AuditActions.NodeFirmwareUpdate], [AuditActions.CloudImageDownload, AuditActions.TemplateDownload],
                [AuditActions.MaintenanceSchedule, AuditActions.MaintenanceUnschedule]
            ];
            var sameGesture = sameGestures.Select(g => string.Join("+", g.Order(StringComparer.Ordinal))).ToHashSet(StringComparer.Ordinal);
            var shared = OperationCodes.Actions.GroupBy(a => OperationCodes.ForAudit(a, null)!.Value)
                .Where(g => g.Count() > 1)
                .Select(g => string.Join("+", g.Order(StringComparer.Ordinal)))
                .Where(g => !sameGesture.Contains(g))
                .ToList();

            Assert.That(shared, Is.Empty, "Deux gestes sous le même code : donner un code libre au nouveau (docs/numeros.md)");
        }

        void ForTool_WhenAnyToolId_ShouldUseAKnownObject()
        {
            var tools = typeof(ToolIds).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (string)f.GetValue(null)!).ToList();

            Assert.That(tools.Select(t => OperationCodes.ForTool(t)).Where(c => !_Objects.Contains(c.Object)), Is.Empty);
        }

        void ForAudit_WhenUnknownAction_ShouldReturnNull()
        {
            Assert.That(OperationCodes.ForAudit("Inconnue", null), Is.Null);
        }

        void ForAudit_WhenNetworkElementAdded_ShouldBeAnOtherActiveElement()
        {
            Assert.That(OperationCodes.ForAudit(AuditActions.Create, AuditEntityTypes.Network)!.Value.ToString(), Is.EqualTo("4471"), "pas 2171 (datacenter)");
        }

        void ForStopTask_WhenTaskOfAnObject_ShouldUseThatObject(string type, string? target, EndpointKind kind, string expected)
        {
            Assert.That(OperationCodes.ForStopTask(type, target, kind).ToString(), Is.EqualTo(expected), "pas 2199 partout");
        }

        void ForAudit_WhenGuestNotes_ShouldBeItsOwnConfigurationGesture() =>
            Assert.That(OperationCodes.ForAudit(AuditActions.GuestNotes, null)?.ToString(), Is.EqualTo("1158"), "note d'une VM");
    }

    [Test]
    public void ForStopTask_WhenVzdumpOnContainer_ShouldReturnContainerCode()
    {
        Assert.Multiple(() =>
        {
            Assert.That(OperationCodes.ForStopTask("vzdump", "200", isContainer: true).ToString(), Is.EqualTo("1299"), "sauvegarde d'un conteneur");
            Assert.That(OperationCodes.ForStopTask("vzdump", "104").ToString(), Is.EqualTo("1199"), "sauvegarde d'une VM");
        });
    }

    [Test]
    public void IsKnown_WhenAnyAuditedActionOrTool_ShouldAccept()
    {
        var tools = typeof(ToolIds).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (string)f.GetValue(null)!).ToList();
        var codes = AuditActions.All.Select(a => OperationCodes.ForAudit(a, null)!.Value)
            .Concat(tools.Select(t => OperationCodes.ForTool(t))).Select(c => c.ToString()).ToList();

        Assert.That(codes.Where(c => !OperationCodes.IsKnown(c)), Is.Empty);
    }

    [TestCase("7713")]
    [TestCase("1100")]
    [TestCase("113")]
    [TestCase("11a3")]
    [TestCase(null)]
    public void IsKnown_WhenNotInTheCatalogue_ShouldRefuse(string? code) => Assert.That(OperationCodes.IsKnown(code), Is.False);
}
