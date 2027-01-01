using Entities.Models;
using Entities.Services;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Tests.Passkeys;

/// <summary>Each window that arms: what it signs covers the calls its action makes, and nothing beside it.</summary>
public sealed partial class JugeGestesTests
{
    private const string Labo = "Pages/Labo/AccueilLabo.razor Pages/Labo/LaboAll.razor Pages/Labo/LaboEnvironment.razor";
    private const string Pbs = "Pages/Pbs/PbsDetail.razor";
    private const string Fiche = "Pages/Clients/ClientDetail.razor.cs";
    private const string Start104 = "POST nodes/pve1/qemu/104/status/start";

    private static readonly LaboEnvironmentDto _Env = new()
    {
        Id = "e1", Name = "test", Vms = [new LaboVmDto { VmId = 104 }, new LaboVmDto { VmId = 105 }]
    };

    private static readonly ClientVmDto[] _ClientVms = [new() { VmId = 104, Type = GuestType.Qemu }, new() { VmId = 105, Type = GuestType.Lxc }];

    /// <summary>Window(s), the plan as it is written there, that plan, the code of the operation, the calls it makes, a call it must not allow.</summary>
    private static IEnumerable<TestCaseData> Windows()
    {
        // Lab: each VM of the environment is named.
        yield return Window("Pages/Labo/LaboNewDialog.razor", "PasskeyPlan.ForCode(OperationCodes.LaboGestures.Create)", PasskeyPlan.ForCode(OperationCodes.LaboGestures.Create),
            "5371", ["POST pools poolid=labo", "POST nodes/pve1/qemu/900/clone newid=104&name=web&full=0"], "DELETE nodes/pve1/qemu/106");
        yield return Window(Labo, "PasskeyPlan.ForLaboPower(action, ", PasskeyPlan.ForLaboPower(LaboPowerAction.Shutdown, _Env),
            "1112", ["POST nodes/pve1/qemu/104/status/shutdown timeout=180", "POST nodes/pve1/qemu/105/status/shutdown timeout=180"], "POST nodes/pve1/qemu/106/status/shutdown timeout=180");
        yield return Window(Labo, "PasskeyPlan.ForLaboPower(action, ", PasskeyPlan.ForLaboPower(LaboPowerAction.Reboot, _Env),
            "1113", ["POST nodes/pve1/qemu/104/status/reboot"], "POST nodes/pve1/qemu/106/status/reboot");
        yield return Window(Labo, "PasskeyPlan.ForLabo(OperationCodes.LaboGestures.Rollback, ", PasskeyPlan.ForLabo(OperationCodes.LaboGestures.Rollback, _Env),
            "5342", ["POST nodes/pve1/qemu/104/snapshot/propre/rollback start=1", "POST nodes/pve1/qemu/105/status/start"], "POST nodes/pve1/qemu/106/snapshot/propre/rollback start=1");
        yield return Window("Pages/Labo/LaboEnvironment.razor", "PasskeyPlan.ForLabo(OperationCodes.LaboGestures.Snapshot, ", PasskeyPlan.ForLabo(OperationCodes.LaboGestures.Snapshot, _Env),
            "5341", ["DELETE nodes/pve1/qemu/104/snapshot/propre", "POST nodes/pve1/qemu/105/snapshot snapname=propre&vmstate=1"], "POST nodes/pve1/qemu/106/snapshot snapname=propre");
        yield return Window("Pages/Labo/LaboEnvironment.razor", "PasskeyPlan.ForLabo(OperationCodes.LaboGestures.SnapshotDelete, ", PasskeyPlan.ForLabo(OperationCodes.LaboGestures.SnapshotDelete, _Env),
            "5343", ["DELETE nodes/pve1/qemu/104/snapshot/perso-a"], "DELETE nodes/pve1/qemu/106/snapshot/perso-a");
        yield return Window(Labo, "PasskeyPlan.ForLabo(OperationCodes.LaboGestures.Delete, ", PasskeyPlan.ForLabo(OperationCodes.LaboGestures.Delete, _Env),
            "5373", ["POST nodes/pve1/qemu/104/status/stop", "DELETE nodes/pve1/qemu/104", "DELETE nodes/pve1/qemu/105"], "DELETE nodes/pve1/qemu/106");
        yield return Window(Labo, "PasskeyPlan.ForLaboExtension(", PasskeyPlan.ForLaboExtension(_Env),
            "5351", ["PUT nodes/pve1/qemu/104/config description=x", "PUT nodes/pve1/qemu/105/config description=x"], "PUT nodes/pve1/qemu/106/config description=x");

        // Backup server: signed for that server.
        yield return Window(Pbs, "PasskeyPlan.ForAudit(AuditActions.PbsGarbageCollect, kind: EndpointKind.Pbs)", PasskeyPlan.ForAudit(AuditActions.PbsGarbageCollect, kind: EndpointKind.Pbs),
            "3136", ["pbs POST admin/datastore/a/gc -"], "pbs POST admin/prune/j/run -");
        yield return Window(Pbs, "PasskeyPlan.ForAudit(AuditActions.PbsVerify, kind: EndpointKind.Pbs)", PasskeyPlan.ForAudit(AuditActions.PbsVerify, kind: EndpointKind.Pbs),
            "3134", ["pbs POST admin/datastore/a/verify ignore-verified=true"], "pbs POST admin/datastore/a/gc -");
        yield return Window(Pbs, "PasskeyPlan.ForTool(ToolIds.PbsGroups, kind: EndpointKind.Pbs)", PasskeyPlan.ForTool(ToolIds.PbsGroups, kind: EndpointKind.Pbs),
            "3197", ["pbs POST admin/prune/j/run -", "pbs POST admin/datastore/a/gc -"], "pbs DELETE config/prune/j -");
        yield return Window(Pbs, "PasskeyPlan.ForAudit(reboot ? AuditActions.NodeReboot : AuditActions.NodeShutdown, kind: EndpointKind.Pbs)",
            PasskeyPlan.ForAudit(AuditActions.NodeReboot, kind: EndpointKind.Pbs), "3113", ["pbs POST nodes/localhost/status command=reboot"], "pbs POST nodes/localhost/status command=shutdown");
        yield return Window(Pbs, "PasskeyPlan.ForAudit(reboot ? AuditActions.NodeReboot : AuditActions.NodeShutdown, kind: EndpointKind.Pbs)",
            PasskeyPlan.ForAudit(AuditActions.NodeShutdown, kind: EndpointKind.Pbs), "3112", ["pbs POST nodes/localhost/status command=shutdown"], "pbs POST nodes/localhost/status command=reboot");
        yield return Window(Pbs, "PasskeyPlan.ForTool(ToolIds.PbsUpgrade, kind: EndpointKind.Pbs)", PasskeyPlan.ForTool(ToolIds.PbsUpgrade, kind: EndpointKind.Pbs),
            "3181", ["ssh upgrade"], "ssh self-update");
        foreach (var (type, code, call) in new[]
                 {
                     ("prune", "3135", "pbs POST admin/prune/j/run -"), ("verify", "3134", "pbs POST admin/verify/j/run -"), ("sync", "3189", "pbs POST admin/sync/j/run -"),
                     ("gc", "3136", "pbs POST admin/datastore/a/gc -")
                 })
            yield return Window("Pages/Pbs/PbsJobsTab.razor", "PasskeyPlan.ForPbsJob(job.Type)", PasskeyPlan.ForPbsJob(type), code, [call], "pbs DELETE config/prune/j -");
        yield return Window("Pages/Pbs/PbsJobsTab.razor", "PasskeyPlan.ForAudit(AuditActions.PbsJob, kind: EndpointKind.Pbs)", PasskeyPlan.ForAudit(AuditActions.PbsJob, kind: EndpointKind.Pbs),
            "3133", ["pbs DELETE config/sync/j -"], "pbs DELETE config/remote/r -");
        yield return Window("Pages/Pbs/PbsJobsTab.razor", "PasskeyPlan.ForAudit(AuditActions.PbsRemote, kind: EndpointKind.Pbs)", PasskeyPlan.ForAudit(AuditActions.PbsRemote, kind: EndpointKind.Pbs),
            "3156", ["pbs DELETE config/remote/r -"], "pbs DELETE config/sync/j -");

        // Clients: the VMs are named; what goes through Semaphore or the register signs nothing on Proxmox.
        yield return Window("Pages/Clients/ClientVmPower.cs", "PasskeyPlan.ForPower(action, vm.Type, vm.VmId)", PasskeyPlan.ForPower(PowerAction.Reboot, GuestType.Qemu, 104),
            "1113", ["POST nodes/pve1/qemu/104/status/reboot"], "POST nodes/pve1/qemu/105/status/reboot");
        yield return Window(Fiche, "PasskeyPlan.ForClientAction(action, d.Vms)", PasskeyPlan.ForClientAction(ClientActionKind.RestartAll, _ClientVms)!,
            "5151", ["POST nodes/pve1/qemu/104/status/reboot", "POST nodes/pve1/lxc/105/status/start"], "POST nodes/pve1/qemu/106/status/reboot");
        yield return Window(Fiche, "PasskeyPlan.ForClientAction(action, d.Vms)", PasskeyPlan.ForClientAction(ClientActionKind.RelaunchApp, _ClientVms)!, "5152", [], Start104);
        yield return Window(Fiche, "PasskeyPlan.ForAudit(AuditActions.ClientDelete)", PasskeyPlan.ForAudit(AuditActions.ClientDelete), "5174", [], Start104);
        yield return Window(Fiche, "PasskeyPlan.ForAudit(AuditActions.ClientCheck)", PasskeyPlan.ForAudit(AuditActions.ClientCheck), "5193", [], Start104);
        yield return Window("Pages/Clients/ClientDeployRecoveryPanel.razor", "PasskeyPlan.ForAudit(AuditActions.ClientDeployRetry)", PasskeyPlan.ForAudit(AuditActions.ClientDeployRetry), "5158", [], Start104);
        yield return Window("Pages/Clients/ClientRunPanel.razor Pages/Clients/ClientRunLive.razor", "PasskeyPlan.ForAudit(AuditActions.ClientRunStop)", PasskeyPlan.ForAudit(AuditActions.ClientRunStop), "5154", [], Start104);
        yield return Window("Pages/Clients/DetectedClients.razor", "PasskeyPlan.ForAudit(AuditActions.ClientTakeOver)", PasskeyPlan.ForAudit(AuditActions.ClientTakeOver), "5179", [], Start104);
        yield return Window("Pages/Clients/ClientCompose.razor", "PasskeyPlan.ForTool(ToolIds.ClientNetwork)", PasskeyPlan.ForTool(ToolIds.ClientNetwork), "5156", [], Start104);
        yield return Window("Pages/Clients/ClientOperationDialog.razor", "PasskeyPlan.ForAudit(AuditActions.ClientRun)", PasskeyPlan.ForAudit(AuditActions.ClientRun), "5152", [], Start104);
        yield return Window("Pages/Clients/ClientDestroyDialog.razor", "PasskeyPlan.ForAudit(AuditActions.ClientDestroy)", PasskeyPlan.ForAudit(AuditActions.ClientDestroy), "5173", [], "DELETE nodes/pve1/qemu/104");

        // Nodes: each one named; a backup server is its own node.
        const string tuning = "Pages/Tools/NodeTuningPanel.razor";
        yield return Window(tuning, "PasskeyPlan.ForNodes(AuditActions.NodeGovernor, ", PasskeyPlan.ForNodes(AuditActions.NodeGovernor, ["pve1", "pve2"], EndpointKind.Pve),
            "2384", ["ssh governor performance", "ssh@pve2 governor performance"], "ssh@pve3 governor performance");
        yield return Window(tuning, "PasskeyPlan.ForNodes(AuditActions.SubscriptionNag, ", PasskeyPlan.ForNodes(AuditActions.SubscriptionNag, ["pve1"], EndpointKind.Pve), "2385", ["ssh nag-remove"], "ssh@pve2 nag-remove");
        yield return Window(tuning, "PasskeyPlan.ForNodes(AuditActions.NodeSshScript, ", PasskeyPlan.ForNodes(AuditActions.NodeSshScript, ["pve1"], EndpointKind.Pve), "2383", ["ssh self-update"], "ssh@pve2 self-update");
        yield return Window(tuning, "PasskeyPlan.ForNodes(AuditActions.NodeGovernor, ", PasskeyPlan.ForNodes(AuditActions.NodeGovernor, ["pbs1"], EndpointKind.Pbs), "3184", ["ssh@pbs1 governor performance"], "ssh@pbs1 nag-remove");
        // Job of the scripts: the number of the hosts on a backup server too, as the server asks for it.
        yield return Window("Shared/Components/Proxmox/SshScriptDialog.razor", "PasskeyPlan.ForNodeScripts()", PasskeyPlan.ForNodeScripts(),
            OperationCodes.ForTool(ToolIds.ClusterNodeScripts, EndpointKind.Pbs).ToString(), ["ssh@pbs self-update", "ssh@pbs nag-remove"], "ssh@pbs governor performance");

        // Settings, reverse proxy, datacenters: the server asks for an armed production, the signature allows nothing on Proxmox.
        yield return Window("Pages/ReverseProxy/ReverseProxySiteDialog.razor", "PasskeyPlan.ForAudit(change switch", PasskeyPlan.ForAudit(AuditActions.ReverseProxySiteAdd), "4451", [], Start104);
        yield return Window("Pages/Settings/PublicAddressCard.razor", "PasskeyPlan.ForAudit(AuditActions.PublicAddressChange)", PasskeyPlan.ForAudit(AuditActions.PublicAddressChange), "9475", [], Start104);
        yield return Window("Pages/Settings/SignInProvidersCard.razor", "PasskeyPlan.ForAudit(AuditActions.SignInMethod)", PasskeyPlan.ForAudit(AuditActions.SignInMethod), "9454", [], Start104);
        yield return Window("Pages/Settings/EntraAppDialog.razor", "PasskeyPlan.ForAudit(AuditActions.SignInMethod)", PasskeyPlan.ForAudit(AuditActions.SignInMethod), "9454", [], Start104);
        yield return Window("Pages/Settings/ClientDirectoryDialog.razor", "PasskeyPlan.ForAudit(_Renew ? AuditActions.Update : AuditActions.Create, AuditEntityTypes.Integration)",
            PasskeyPlan.ForAudit(AuditActions.Create, AuditEntityTypes.Integration), PasskeyPlan.ForAudit(AuditActions.Create, AuditEntityTypes.Integration).Gestures[0], [], Start104);
        yield return Window("Shared/Components/Admin/CoffreSecoursCard.razor", "PasskeyPlan.ForAudit(AuditActions.VaultRescueCreate)", PasskeyPlan.ForAudit(AuditActions.VaultRescueCreate), "9431", [], Start104);
        yield return Window("Shared/Components/Admin/CoffreSecoursCard.razor", "PasskeyPlan.ForAudit(AuditActions.VaultRescueRestore)", PasskeyPlan.ForAudit(AuditActions.VaultRescueRestore), "9450", [], Start104);
        yield return Window("Pages/Infrastructure/DatacenterFormDialog.razor.cs", "PasskeyPlan.ForAudit(AuditActions.Create)", PasskeyPlan.ForAudit(AuditActions.Create), "2171", [], Start104);
    }

    [TestCaseSource(nameof(Windows))]
    public void Window_WhenItsPlanIsSigned_ShouldCoverItsCallsOnly(string windows, string written, PasskeyPlan plan, string code, string[] calls, string refused) =>
        Assert.Multiple(() =>
        {
            foreach (var window in windows.Split(' '))
                Assert.That(File.ReadAllText(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Web", window)), Does.Contain(written), $"{window} signe ce plan");
            Assert.That(plan.Gestures, Is.EqualTo(windows.EndsWith("SshScriptDialog.razor", StringComparison.Ordinal) ? [code, "2385"] : new[] { code }), "le geste du numéro");
            Assert.That(plan.GestureLabels()[0], Does.Not.StartWith(code), "le geste est dit en mots");
            Assert.That(PorteeDe(plan).EstBienFormee(), Is.True, "portée acceptée par le connecteur");
            foreach (var call in calls)
                Assert.That(Couvre(plan.Gestures, plan.Targets, code, call), Is.True, call);
            Assert.That(Couvre(plan.Gestures, plan.Targets, code, refused), Is.False, refused);
        });

    // Sent directly, each write is an operation: the signed number is that of the VMs, or of the nodes.
    [Test]
    public void Window_WhenItWritesOnSeveralObjects_ShouldSignAsManyOperations()
    {
        var temps = Substitute.For<TimeProvider>();
        temps.GetUtcNow().Returns(_Maintenant);
        Assert.Multiple(() =>
        {
            foreach (var (plan, code, call) in new[]
                     {
                         (PasskeyPlan.ForLaboPower(LaboPowerAction.Start, _Env), "1111", "POST nodes/pve1/qemu/10{0}/status/start"),
                         (PasskeyPlan.ForLaboExtension(_Env), "5351", "PUT nodes/pve1/qemu/10{0}/config description=x"),
                         (PasskeyPlan.ForNodes(AuditActions.NodeGovernor, ["pve4", "pve5"], EndpointKind.Pve), "2384", "ssh@pve{0} governor performance")
                     })
            {
                var registre = new RegistrePortees(temps);
                registre.Enregistrer(PorteeDe(plan));
                string? Send(int objet, int numero)
                {
                    var ordre = Ordre(code, string.Format(System.Globalization.CultureInfo.InvariantCulture, call, objet));
                    ordre = ordre with { Emetteur = ordre.Emetteur with { NumeroOperation = $"{code}1.26A-{numero}" } };
                    return registre.Consommer(ordre, EcritureDe(ordre, OrigineInvite.NonJugee));
                }

                Assert.That(Send(4, 1), Is.Null, $"{code} : premier objet");
                Assert.That(Send(5, 2), Is.Null, $"{code} : second objet");
                Assert.That(Send(4, 3), Is.EqualTo(CodesPasskey.PorteeDepassee), $"{code} : rien de plus");
            }
        });
    }

    [Test]
    public void ClientSequence_WhenItsVmsCannotBeRead_ShouldSignNothing() =>
        Assert.That(PasskeyPlan.ForClientAction(ClientActionKind.StopAll, []), Is.Null);

    private static PorteePasskey PorteeDe(PasskeyPlan plan) => Portee(plan.Gestures, plan.Targets) with { NombreMax = plan.Count };

    private static TestCaseData Window(string windows, string written, PasskeyPlan plan, string code, string[] calls, string refused) =>
        new TestCaseData(windows, written, plan, code, calls, refused).SetArgDisplayNames(windows.Split('/', ' ')[^1], code);
}
