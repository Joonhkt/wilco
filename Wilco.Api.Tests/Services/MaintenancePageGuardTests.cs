using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Around maintenance: fixes without a component or service test bench, guarded by reading the code (Razor dialogs, services
///     of maintenance, full shutdown and relocation).
/// </summary>
[TestFixture]
public sealed class MaintenancePageGuardTests
{
    private static string Source(params string[] path) => File.ReadAllText(Path.Combine([RepositoryFiles.RepositoryRoot(), .. path])).Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string Web(params string[] path) => Source(["Wilco.Web", .. path]);

    private static string Api(params string[] path) => Source(["Wilco.Api", "Services", .. path]);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("CorosyncLinkDialog_Priority_WhenDefaultClicked_ShouldClear", CorosyncLinkDialog_Priority_WhenDefaultClicked_ShouldClear),
            ("CorosyncLinkDialog_Close_WhileJobRunning_ShouldStillRefreshTheCardWhenDone", CorosyncLinkDialog_Close_WhileJobRunning_ShouldStillRefreshTheCardWhenDone),
            ("HaRuleDialog_WhenResourceRule_ShouldNotCheckHiddenPriorities", HaRuleDialog_WhenResourceRule_ShouldNotCheckHiddenPriorities),
            ("NodeMaintenanceWizard_Render_ShouldShowEvacuatedByShortName", NodeMaintenanceWizard_Render_ShouldShowEvacuatedByShortName),
            ("SshScriptDialog_Run_AfterFailure_ShouldClearErrorAndNotRelaunch", SshScriptDialog_Run_AfterFailure_ShouldClearErrorAndNotRelaunch),
            ("HaRepairStepButton_WhenTestDatacenter_ShouldNotShowProduction", HaRepairStepButton_WhenTestDatacenter_ShouldNotShowProduction),
            ("LateResponses_WhenAnotherObjectIsOpen_ShouldBeIgnored", LateResponses_WhenAnotherObjectIsOpen_ShouldBeIgnored),
            ("ClusterPower_Shutdown_Resumed_AfterHaDisarm_WaitAcceptsDisarmedState", ClusterPower_Shutdown_Resumed_AfterHaDisarm_WaitAcceptsDisarmedState),
            ("MaintenanceCluster_Start_WhenNetworkAlignRunning_ShouldRefuse", MaintenanceCluster_Start_WhenNetworkAlignRunning_ShouldRefuse),
            ("UnsetNoout_WhenLastAttemptFailsWith500_ShouldReturnFalse", UnsetNoout_WhenLastAttemptFailsWith500_ShouldReturnFalse),
            ("RestartStep_WhenVmDeleted_ShouldMarkRestartedAndContinue", RestartStep_WhenVmDeleted_ShouldMarkRestartedAndContinue),
            ("ZoneReboot_WhenManualActionRequired_ShouldKeepGuardValid", ZoneReboot_WhenManualActionRequired_ShouldKeepGuardValid),
            ("Relocation_Return_WhenNoMigrationRightOnArrivalCopy_ShouldRefuse", Relocation_Return_WhenNoMigrationRightOnArrivalCopy_ShouldRefuse),
            ("Relocation_Retry_AfterPbsStop_StillStartsArrivalCopy", Relocation_Retry_AfterPbsStop_StillStartsArrivalCopy),
            ("MaintenanceLaunchDialog_Open_WhenEditingScheduleWhileBlocked_ShouldKeepScheduledHour", MaintenanceLaunchDialog_Open_WhenEditingScheduleWhileBlocked_ShouldKeepScheduledHour),
            ("Relocation_Run_WhenRebootFails_ShouldNameRebootStep", Relocation_Run_WhenRebootFails_ShouldNameRebootStep),
            ("Relocation_Run_WhenStorageOnSomeNodes_ShouldPickNodeWithStorage", Relocation_Run_WhenStorageOnSomeNodes_ShouldPickNodeWithStorage),
            ("MaintenanceTexts_WhenEnglishUi_ShouldNotContainFrenchSur", MaintenanceTexts_WhenEnglishUi_ShouldNotContainFrenchSur));

        void CorosyncLinkDialog_Priority_WhenDefaultClicked_ShouldClear() =>
            Assert.That(Regex.IsMatch(Web("Pages", "Datacenters", "CorosyncLinkDialog.razor"), "Remettre la priorité par défaut[^\n]*@onclick=\"\\(\\) => _Priority = null\""), Is.True,
                "un bouton remet la priorité à « défaut »");

        void CorosyncLinkDialog_Close_WhileJobRunning_ShouldStillRefreshTheCardWhenDone()
        {
            var razor = Web("Pages", "Datacenters", "CorosyncLinkDialog.razor");
            Assert.Multiple(() =>
            {
                Assert.That(razor, Does.Not.Contain("OnClose=\"Stop\""), "fermer la fenêtre ne coupe pas le suivi");
                Assert.That(razor, Does.Contain("FollowAsync(job.Id, _Alive.Token)"), "suivi jusqu'à la fin du job, la carte relue par OnDone");
                Assert.That(razor, Does.Not.Contain("Reach(0)"), "les liens restants viennent de CorosyncLinkRemoval");
            });
        }

        void HaRuleDialog_WhenResourceRule_ShouldNotCheckHiddenPriorities()
        {
            var razor = Web("Pages", "Datacenters", "HaRuleDialog.razor");
            Assert.Multiple(() =>
            {
                Assert.That(razor, Does.Contain("TypedPriorityError => IsResource ? null :"));
                Assert.That(razor, Does.Contain("(!IsResource && _Priorities.Values.Any("));
            });
        }

        void NodeMaintenanceWizard_Render_ShouldShowEvacuatedByShortName() =>
            Assert.That(Web("Shared", "Components", "Proxmox", "NodeMaintenanceWizard.razor"), Does.Contain("Sidebar.DisplayName(vm.EvacuatedBy)"));

        void SshScriptDialog_Run_AfterFailure_ShouldClearErrorAndNotRelaunch()
        {
            var razor = Web("Shared", "Components", "Proxmox", "SshScriptDialog.razor");
            var run = razor[razor.IndexOf("private async Task RunAsync()", StringComparison.Ordinal)..];
            Assert.Multiple(() =>
            {
                Assert.That(run, Does.Contain("(_Busy, _Error) = (true, null);"), "l'ancienne erreur s'efface au nouvel essai");
                Assert.That(run, Does.Contain("_Checked.Remove(KeyOf(host));"), "un datacenter lancé ne repart pas");
                Assert.That(run, Does.Contain("CheckedByEndpoint(hosts).ToList()"));
            });
        }

        void HaRepairStepButton_WhenTestDatacenter_ShouldNotShowProduction()
        {
            var button = Web("Shared", "Components", "Proxmox", "HaRepairStepButton.razor");
            Assert.Multiple(() =>
            {
                Assert.That(button, Does.Not.Contain("new DatacenterRef(DatacenterId, DatacenterName, DatacenterProtection.Production)"));
                Assert.That(button, Does.Contain("public DatacenterProtection? Protection { get; set; }"));
                Assert.That(Web("Shared", "Components", "Proxmox", "JobTree.razor"), Does.Contain("Protection=\"@_Datacenter?.Protection\""));
            });
        }

        void LateResponses_WhenAnotherObjectIsOpen_ShouldBeIgnored()
        {
            var relocation = Web("Pages", "Vms", "RelocationDialog.razor");
            var remove = Web("Pages", "Tools", "RemoveNodePage.razor");
            var proxy = Web("Pages", "ReverseProxy", "ReverseProxySiteDialog.razor");
            var vnet = Web("Pages", "Sdn", "SdnVnetIpsDialog.razor");
            var fleecing = Web("Pages", "Datacenters", "FleecingPicker.razor");
            var storage = Web("Pages", "Datacenters", "StorageAddDialog.razor");
            var docker = Web("Pages", "Docker", "DockerStackPage.razor.cs");
            var labo = Web("Pages", "Labo", "LaboEnvironment.razor");
            Assert.Multiple(() =>
            {
                Assert.That(relocation, Does.Contain("(_ActionError, _Verdicts, _VmIdVerdicts) = (response.Error,"), "Déménager : verdicts vidés à l'échec");
                Assert.That(remove.IndexOf("_Loading = false;", remove.IndexOf("GetNodeRemovalAsync(dc, node)", StringComparison.Ordinal), StringComparison.Ordinal),
                    Is.GreaterThan(remove.IndexOf("if ((Dc, Node) != (dc, node))", remove.IndexOf("GetNodeRemovalAsync(dc, node)", StringComparison.Ordinal), StringComparison.Ordinal)),
                    "Retirer un nœud : lecture ancienne ignorée avant de couper « Lecture en cours »");
                Assert.That(proxy, Does.Contain("_Version++;\n        _Debounce?.Cancel();\n        var opened = ++_Opens;"), "Reverse proxy : aperçu d'avant ignoré à la réouverture");
                var open = proxy[proxy.IndexOf("var opened = ++_Opens;", StringComparison.Ordinal)..proxy.IndexOf("Fill(_Options);", StringComparison.Ordinal)];
                Assert.That(Regex.Count(open, @"await _Api\.[^\n]*\n\s+if \(opened != _Opens\)"), Is.EqualTo(3),
                    "Reverse proxy : chaque lecture de l'ouverture contrôlée avant d'écrire dans la fenêtre");
                Assert.That(open.IndexOf("_Options = options", StringComparison.Ordinal), Is.GreaterThan(open.LastIndexOf("if (opened != _Opens)", StringComparison.Ordinal)),
                    "rien écrit dans la fenêtre avant le dernier contrôle");
                Assert.That(open, Does.Not.Contain("_Guests = [.. ((await"));
                Assert.That(vnet, Does.Contain("if (read != _Loads || vnet != _Vnet)"), "IP d'un VNet");
                Assert.That(fleecing, Does.Contain("_Reads++;\n            _CheckReads.Next();"), "Fleecing : session précédente ignorée");
                Assert.That(Regex.Count(storage, "var ct = _Scans.Renew\\(\\);"), Is.EqualTo(5), "Stockage : scan, partages NFS et CIFS, cibles iSCSI, empreinte");
                Assert.That(docker, Does.Contain("if (host != (DatacenterId, VmId))"), "pile Docker");
                Assert.That(labo, Does.Contain("var job = (await _Api.GetLaboJobAsync(Id)).Data;\n            if (id != Id)"), "environnement Labo");
            });
        }

        void ClusterPower_Shutdown_Resumed_AfterHaDisarm_WaitAcceptsDisarmedState() =>
            Assert.That(Api("ClusterPowerService.cs"), Does.Contain("new PowerRun(datacenter, user, Gate(read.Guests)) { HaDisarmed = row?.HaDisarmed == true }"));

        void MaintenanceCluster_Start_WhenNetworkAlignRunning_ShouldRefuse()
        {
            var source = Api("MaintenanceService.Cluster.cs");
            var busy = source[source.IndexOf("private JobDto? ClusterBusy(", StringComparison.Ordinal)..];
            Assert.That(busy[..busy.IndexOf(';', StringComparison.Ordinal)], Does.Contain("j.Tool == ToolIds.NetworkAlign"));
        }

        void UnsetNoout_WhenLastAttemptFailsWith500_ShouldReturnFalse()
        {
            var source = Api("MaintenanceService.NodeOps.cs");
            var method = source[source.IndexOf("UnsetNooutRetriedAsync(MaintenanceRun", StringComparison.Ordinal)..];
            Assert.That(method[..method.IndexOf("RetryGap", StringComparison.Ordinal)], Does.Contain("catch (ApiException ex)\n").And.Not.Contain("when (attempt < attempts)"));
        }

        void RestartStep_WhenVmDeleted_ShouldMarkRestartedAndContinue()
        {
            var source = Api("MaintenanceService.Plan.cs");
            var step = source[source.IndexOf("private JobStep RestartStep(", StringComparison.Ordinal)..];
            step = step[..step.IndexOf("ReplacedSinceShutDownAsync(run, guest", StringComparison.Ordinal)];
            Assert.That(step, Does.Contain("catch (ApiException ex) when (ex.Code == ApiErrorCodes.NotFound)").And.Contain("Messages.Maintenance_RestartDeleted")
                .And.Contain("shutdowns.MarkRestartedAsync"));
        }

        void ZoneReboot_WhenManualActionRequired_ShouldKeepGuardValid()
        {
            var source = Api("MaintenanceService.Zone.cs");
            var manual = source.IndexOf("catch (JobManualActionRequiredException)", StringComparison.Ordinal);
            Assert.Multiple(() =>
            {
                Assert.That(manual, Is.GreaterThan(0));
                Assert.That(source.IndexOf("state.Sent.Add(run.Node);", manual, StringComparison.Ordinal), Is.LessThan(source.IndexOf("state.Stale = true;", manual, StringComparison.Ordinal)),
                    "redémarrage fait à la main : noté envoyé, la garde n'est pas périmée");
            });
        }

        void Relocation_Return_WhenNoMigrationRightOnArrivalCopy_ShouldRefuse()
        {
            var source = Api("RelocationService.Kept.cs");
            var ret = source[source.IndexOf("public async Task<JobDto> ReturnAsync(", StringComparison.Ordinal)..];
            ret = ret[..ret.IndexOf("var steps =", StringComparison.Ordinal)];
            Assert.That(ret, Does.Contain("migrate.CoversGuest(destination.Id, row.ArrivalVmId, copy.Guest.Pool)"));
        }

        // Editing a planned maintenance during a temporary refusal: "as soon as it ends" must not overwrite the scheduled time.
        void MaintenanceLaunchDialog_Open_WhenEditingScheduleWhileBlocked_ShouldKeepScheduledHour() =>
            Assert.That(Web("Shared", "Components", "Proxmox", "MaintenanceLaunchDialog.razor"), Does.Contain("MaintenanceScheduleRules.WhenClear(whenClear, Schedule is not null)"));

        // Only the shutdown made by the PBS is kept in memory: with a direct link, a VM stopped by hand before "Resume" arrives stopped.
        void Relocation_Retry_AfterPbsStop_StillStartsArrivalCopy() =>
            Assert.That(Api("RelocationService.Run.cs"), Does.Contain("attempt.WasRunning = running || (attempt.Mode == RelocationMode.Pbs && attempt.WasRunning);"));

        void Relocation_Run_WhenRebootFails_ShouldNameRebootStep()
        {
            var source = Api("RelocationService.Run.cs");
            var reboot = source[source.IndexOf("PowerAction.Reboot", StringComparison.Ordinal)..];
            Assert.That(reboot[..reboot.IndexOf(';', StringComparison.Ordinal)], Does.Contain("Messages.Relocation_Step_Reboot").And.Not.Contain("Relocation_Step_CopyCold"));
        }

        void Relocation_Run_WhenStorageOnSomeNodes_ShouldPickNodeWithStorage()
        {
            var source = Api("RelocationService.Run.cs");
            Assert.Multiple(() =>
            {
                Assert.That(source, Does.Contain("LeastLoadedAsync(destination, attempt.Guest.Type == GuestType.Qemu, attempt.Storage, ct)"));
                Assert.That(source, Does.Contain("Where(s => s.Storage == storage && s.Active)"));
            });
        }

        void MaintenanceTexts_WhenEnglishUi_ShouldNotContainFrenchSur()
        {
            foreach (var file in new[] { "MaintenanceService.Survey.cs", "MaintenanceService.Plan.cs" })
                Assert.That(Api(file), Does.Not.Contain(") sur {i.Node}"), file);
        }
    }
}
