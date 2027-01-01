namespace Wilco.Api.Tests.Services;

/// <summary>
///     Maintenance of the whole cluster: the action is prominent (three big buttons at the top of the settings), "Confirm" next to
///     "Run", and "Read the servers again" which no longer wraps.
/// </summary>
[TestFixture]
public sealed class MaintenanceClusterActionMarkupTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Validate_WhenThenLaunched_ShouldNeitherReserveNorLetLaunchRaceTheFirstChecks", Validate_WhenThenLaunched_ShouldNeitherReserveNorLetLaunchRaceTheFirstChecks),
            ("Wizard_WhenOnTheWholeCluster_ShouldNoLongerCallTheCheckButtonSimuler", Wizard_WhenOnTheWholeCluster_ShouldNoLongerCallTheCheckButtonSimuler),
            ("PackageUpdateSummary_WhenTitled_ShouldKeepASpaceBeforeTheHeadline", PackageUpdateSummary_WhenTitled_ShouldKeepASpaceBeforeTheHeadline),
            ("BlockerRow_WhenAVmHasFewerChoices_ShouldStillTakeTheWholeWidth", BlockerRow_WhenAVmHasFewerChoices_ShouldStillTakeTheWholeWidth),
            ("ShutdownOffer_WhenSeveralVmsHaveNoRoom_ShouldSpeakInThePlural", ShutdownOffer_WhenSeveralVmsHaveNoRoom_ShouldSpeakInThePlural),
            ("StuckChoices_WhenShown_ShouldBeTheVerbOnlyWithTheTextBelowTheButton", StuckChoices_WhenShown_ShouldBeTheVerbOnlyWithTheTextBelowTheButton),
            ("NodeWizard_WhenRedone_ShouldPutDecisionsFirstGroupVmsByFateAndShowTheOperationAsATimeline", NodeWizard_WhenRedone_ShouldPutDecisionsFirstGroupVmsByFateAndShowTheOperationAsATimeline),
            ("NodeWizard_WhenOneNode_ShouldOfferValidateBeforeLaunchWithTheSharedResult", NodeWizard_WhenOneNode_ShouldOfferValidateBeforeLaunchWithTheSharedResult));

        // The Move, Shut down and Leave buttons are exactly those of the VM page, text underneath, like all buttons of this kind:
        // a single component (ActionChoice), the PowerButtons classes.
        void StuckChoices_WhenShown_ShouldBeTheVerbOnlyWithTheTextBelowTheButton()
        {
            var wizard = Wizard();
            var razor = Read("Wilco.Web", "Shared", "Components", "Proxmox", "NodeMaintenanceWizard.razor");
            var button = Read("Wilco.Web", "Shared", "Components", "Proxmox", "ActionChoice.razor");
            var buttonCss = Read("Wilco.Web", "Shared", "Components", "Proxmox", "ActionChoice.razor.css");
            var vmPage = Read("Wilco.Web", "Shared", "Components", "Proxmox", "PowerButtons.razor");
            var labels = System.Text.RegularExpressions.Regex.Matches(wizard[wizard.IndexOf("BlockerChoice(MaintenanceGuestDto guest", StringComparison.Ordinal)..],
                    @"=> \(T\(""([^""]+)""\)").Cast<System.Text.RegularExpressions.Match>().Take(5).Select(m => m.Groups[1].Value).Distinct().Order();
            Assert.Multiple(() =>
            {
                Assert.That(labels, Is.EqualTo(new[] { "Déplacer", "Éteindre", "Laisser" }.Order()), "le verbe seul");
                Assert.That(wizard, Does.Contain("MaintenanceBlockerRules.DeleteSnapshots => (T(\"Déplacer\"), SnapshotsHint(guest)"), "ce qui est supprimé, toujours dit");
                // The classes and markup of the VM page: "btn-cmd na-btn", act-* color of ActionTones, icon then <span> of the verb.
                Assert.That(vmPage, Does.Contain("class=\"btn-cmd na-btn pw-btn pw-migrate @ActionTones.Css(ActionTone.Violet)\""));
                Assert.That(vmPage, Does.Contain("<i class=\"bi bi-arrow-left-right\" aria-hidden=\"true\"></i><span>@T(\"Migrer\")</span>"));
                Assert.That(vmPage, Does.Contain("<i class=\"bi bi-power\" aria-hidden=\"true\"></i><span>@T(\"Éteindre\")</span>"));
                Assert.That(button, Does.Contain("class=\"btn-cmd na-btn ac-btn @ActionTones.Css(Tone)"), "les mêmes classes que la fiche VM");
                Assert.That(button, Does.Contain("<i class=\"bi @Icon\" aria-hidden=\"true\"></i><span>@Label</span>"), "le même balisage : icône, puis le verbe");
                Assert.That(button, Does.Match(@"</button>\s*@if \(!string\.IsNullOrEmpty\(Hint\)\)\s*\{\s*<small class=""ac-hint"">@Hint</small>"), "l'explication sous le bouton, hors du bouton");
                Assert.That(buttonCss, Does.Match(@"\.ac-hint \{[^}]*color: var\(--text-secondary\);[^}]*overflow-wrap: anywhere;"), "discrète, jamais coupée");
                Assert.That(buttonCss, Does.Contain(".ac-btn.on"), "le choisi reste allumé");
                // All choice buttons of the wizard go through it: blocked VMs, powered-off VMs, local disks, insufficient room.
                Assert.That(System.Text.RegularExpressions.Regex.Count(razor, "<ActionChoice "), Is.GreaterThanOrEqualTo(12));
                Assert.That(razor, Does.Not.Contain("<span class=\"mw-seg\">").And.Not.Contain("class=\"btn btn-cmd @("), "plus de segments maison");
                Assert.That(razor, Does.Not.Contain("mw-stuck-choice-hint").And.Not.Contain("btn btn-sm btn-cmd mw-stuck-choice"));
                Assert.That(razor, Does.Contain("<ActionChoice Label=\"@label\" Icon=\"@icon\" Tone=\"tone\" Hint=\"@(said ? null : hint)\" Title=\"@(said ? hint : null)\" On=\"on\""));
                // Several VMs held by snapshots: the deletion is written once (above, or on "Move all"), never under each button; a lone VM keeps it under its own.
                Assert.That(razor, Does.Match(@"@if \(severalHeld\)\s*\{\s*<p class=""mw-held-note"">.*@T\(""Déplacer supprime les snapshots""\)"), "dit une seule fois au-dessus");
                Assert.That(razor, Does.Contain("Hint=\"@(held.Count == 1 ? SnapshotsHint(guest) : null)\" Title=\"@(held.Count == 1 ? null : SnapshotsHint(guest))\""));
                Assert.That(wizard, Does.Contain("\"bi-arrow-left-right\", ActionTone.Violet").And.Contain("\"bi-power\", ActionTone.Red").And.Contain("\"bi-skip-end-fill\", ActionTone.Grey"),
                    "Déplacer violet comme Migrer, Éteindre rouge, Laisser gris");
                // The questions of a running operation (job page, My tasks, step tree) and the cluster plan: the same button.
                foreach (var file in new[] { "JobAnswer.razor", "JobTree.razor" })
                {
                    var markup = Read("Wilco.Web", "Shared", "Components", "Proxmox", file);
                    Assert.That(markup, Does.Contain("<ActionChoice Label=\"@choice.Label\" Icon=\"@choice.Icon\" Tone=\"@JobQuestionRules.Tone(choice)\" Hint=\"@choice.Hint\""), file);
                    Assert.That(markup, Does.Not.Contain("btn btn-sm btn-cmd @(choice.Danger"), file);
                    Assert.That(markup, Does.Contain("JobQuestionRules.Countdown(manual"), $"{file} : compte à rebours du choix par défaut");
                }

                Assert.That(Read("Wilco.Web", "Shared", "Components", "Proxmox", "ClusterMigrationPlan.razor"), Does.Contain("<ActionChoice Label=\"@T(\"Éteindre\")\" Icon=\"bi-power\" Tone=\"ActionTone.Red\""));
            });
        }

        // "To decide" at the top, VMs grouped by fate, the operation as a timeline with the icon of each step.
        void NodeWizard_WhenRedone_ShouldPutDecisionsFirstGroupVmsByFateAndShowTheOperationAsATimeline()
        {
            var razor = Read("Wilco.Web", "Shared", "Components", "Proxmox", "NodeMaintenanceWizard.razor");
            var tree = Read("Wilco.Web", "Shared", "Components", "Proxmox", "JobTree.razor");
            var chosen = Read("Wilco.Web", "Shared", "Components", "Proxmox", "JobChosenSteps.razor");
            int At(string text) => razor.IndexOf(text, StringComparison.Ordinal);
            Assert.Multiple(() =>
            {
                Assert.That(At("aria-label=\"@T(\"À décider\")\""), Is.GreaterThan(0).And.LessThan(At("<MaintenanceFlow Preview=\"preview\"")), "les choix avant « Où vont les VM »");
                Assert.That(At("<MaintenanceFlow Preview=\"preview\""), Is.LessThan(At("MaintenanceFateRules.Groups(preview.Guests, shutsAll)")));
                Assert.That(At("MaintenanceFateRules.Groups(preview.Guests, shutsAll)"), Is.LessThan(At("<ol class=\"mw-tl\">")), "puis l'opération en frise");
                Assert.That(At("<ol class=\"mw-tl\">"), Is.LessThan(At("@onclick=\"SimulateAsync\"")), "Valider et Lancer en bas");
                Assert.That(razor, Does.Contain("MaintenanceFateRules.OpenByDefault(fate, members)"), "groupe de la HA ouvert seul s'il y a un risque");
                Assert.That(razor, Does.Contain("T(\"Rien à décider\")").And.Contain("T(\"Modifier\")").And.Contain("T(\"Pourquoi ?\")"));
                Assert.That(razor, Does.Contain("AriaLabel=\"VM qui ne peuvent pas partir\" Options=\"_NonMigratableOptions\""), "le choix global « VM non migrables » reste");
                Assert.That(razor, Does.Not.Contain("<table class=\"table table-sm tool-table\">").And.Not.Contain("class=\"maintenance-plan\""), "plus de tableau de 65 lignes ni de liste du bas");
                // A single step → icon mapping: wizard timeline, "The operation", page of the running operation.
                Assert.That(razor, Does.Contain("<i class=\"bi @PlanIcon(step.Operation)\""));
                Assert.That(tree, Does.Contain("MaintenanceWizardLabelRules.PhaseIcon(Job, phase)"));
                Assert.That(chosen, Does.Contain("<i class=\"bi @MaintenanceWizardLabelRules.StepIcon(step.Operation)\"").And.Not.Contain("? \"bi-check-lg\" :"), "l'icône de l'étape reste, même faite");
            });
        }

        // Maintenance of a single node: the simulation with the Confirm button, as for the whole cluster.
        void NodeWizard_WhenOneNode_ShouldOfferValidateBeforeLaunchWithTheSharedResult()
        {
            var markup = Read("Wilco.Web", "Shared", "Components", "Proxmox", "NodeMaintenanceWizard.razor");
            var single = markup[markup.IndexOf("@onclick=\"SimulateAsync\"", StringComparison.Ordinal)..];
            Assert.Multiple(() =>
            {
                Assert.That(single.IndexOf("bi-clipboard-check", StringComparison.Ordinal), Is.LessThan(single.IndexOf("@onclick=\"StartAsync\"", StringComparison.Ordinal)), "Valider avant Lancer");
                Assert.That(single, Does.Contain("T(\"Fait toutes les vérifications et le plan, sans rien écrire\")"));
                Assert.That(System.Text.RegularExpressions.Regex.Count(markup, "<MaintenanceSimulation Simulation="), Is.EqualTo(2), "le même rendu pour le cluster et le nœud");
                Assert.That(markup, Does.Not.Contain("class=\"mw-sim-lines\""), "pas de copie du rendu");
            });
        }

        // Two VMs without room at step 2 → "shut down a, b …, restarted on its return?" and "Shut it down" button.
        void ShutdownOffer_WhenSeveralVmsHaveNoRoom_ShouldSpeakInThePlural()
        {
            var markup = Read("Wilco.Web", "Shared", "Components", "Proxmox", "ClusterMigrationPlan.razor");
            Assert.Multiple(() =>
            {
                Assert.That(markup, Does.Contain("open.ShutdownSuggestion.Count > 1 ? T(\"Éteintes proprement pendant l'étape, redémarrées au retour de leur serveur\") : T(\"Éteinte proprement pendant l'étape, redémarrée au retour de son serveur\")"));
                Assert.That(markup, Does.Contain("redémarrées à leur retour ?").And.Contain("redémarrée à son retour ?"));
                Assert.That(markup, Does.Contain("redémarrées au retour de leur serveur"));
            });
        }

        // ve2-b (without "Move anyway") offset: the shorter line centered itself in the card (.mw-card is a column, the flex-basis 100% only applied
        // to the height).
        void BlockerRow_WhenAVmHasFewerChoices_ShouldStillTakeTheWholeWidth() =>
            Assert.That(Read("Wilco.Web", "Shared", "Components", "Proxmox", "NodeMaintenanceWizard.razor.css"),
                Does.Contain(".mw-blockers { flex-direction: column; flex-wrap: nowrap; align-items: stretch; }"));

        // "Update of pve-demo3 :kernel" in French, with the space misplaced (Blazor removes the space alone between the title and what follows); now,
        // title and summary are two blocks separated by the row gap, never stuck together.
        void PackageUpdateSummary_WhenTitled_ShouldKeepASpaceBeforeTheHeadline()
        {
            var markup = Read("Wilco.Web", "Shared", "Components", "Proxmox", "PackageUpdateSummary.razor");
            Assert.Multiple(() =>
            {
                Assert.That(markup, Does.Contain("<span class=\"mw-section-title pus-title\">").And.Contain("<span class=\"pus-headline\">"));
                Assert.That(Read("Wilco.Web", "Shared", "Components", "Proxmox", "PackageUpdateSummary.razor.css"), Does.Contain(".pus-head { display: flex; flex-wrap: wrap; align-items: baseline; gap: 0.25rem 0.75rem; }"));
                Assert.That(markup, Does.Not.Contain("tool-note"), "un sous-titre replié, plus la petite pastille bleue");
            });
        }

        void Validate_WhenThenLaunched_ShouldNeitherReserveNorLetLaunchRaceTheFirstChecks()
        {
            // "Confirm" then "Run" → red cross "already running" on the first server. The checks of the first server
            // take back the datacenter reservation: the job only learns its identifier once the launch (or resume) has given it back.
            var simulate = Read("Wilco.Api", "Services", "MaintenanceService.Simulate.cs");
            var cluster = Read("Wilco.Api", "Services", "MaintenanceService.Cluster.cs");
            var service = Read("Wilco.Api", "Services", "MaintenanceService.cs");
            var wizard = Wizard();
            var start = cluster[cluster.IndexOf("StartClusterReservedAsync(DatacenterRecord", StringComparison.Ordinal)..];
            start = start[..start.IndexOf("ClusterMaintenanceRequest(ClusterUpdateRequest", StringComparison.Ordinal)];
            var resume = cluster[cluster.IndexOf("ResumeClusterAsync(DatacenterRecord", StringComparison.Ordinal)..];
            resume = resume[..resume.IndexOf("private sealed class ClusterRun", StringComparison.Ordinal)];

            Assert.Multiple(() =>
            {
                Assert.That(simulate, Does.Not.Contain("TryReserve").And.Not.Contain("Register").And.Not.Contain("MoveTo").And.Not.Contain("jobs."),
                    "Valider n'enregistre ni ne verrouille rien");
                Assert.That(start.IndexOf("JobId.TrySetResult", StringComparison.Ordinal),
                    Is.GreaterThan(start.LastIndexOf("maintenances.Release(", StringComparison.Ordinal)), "lancement : identifiant après la réservation rendue");
                Assert.That(resume, Does.Not.Contain("JobId.TrySetResult"), "reprise : l'appelant donne l'identifiant");
                var released = service.IndexOf("// Cluster maintenance resumed: its checks", StringComparison.Ordinal);
                Assert.That(released, Is.GreaterThan(0));
                Assert.That(service.IndexOf("Run.JobId.TrySetResult", StringComparison.Ordinal), Is.GreaterThan(released), "reprise : identifiant après la réservation rendue");
                Assert.That(wizard, Does.Contain("disabled=\"@(_Starting || _Simulating || _ClusterLoading"), "« Lancer » grisé pendant la validation");
            });
        }

        void Wizard_WhenOnTheWholeCluster_ShouldNoLongerCallTheCheckButtonSimuler()
        {
            var markup = Wizard();

            Assert.That(markup, Does.Not.Contain("@T(\"Simuler\")"));
        }
    }

    /// <summary>The maintenance wizard: markup, code (partial) and label cores.</summary>
    private static string Wizard() => string.Concat(Read("Wilco.Web", "Shared", "Components", "Proxmox", "NodeMaintenanceWizard.razor"),
        Read("Wilco.Web", "Shared", "Components", "Proxmox", "NodeMaintenanceWizard.razor.cs"),
        Read("Entities", "Services", "MaintenanceWizardLabelRules.cs"), Read("Entities", "Services", "MaintenanceWizardStepRules.cs"));

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path]));
}
