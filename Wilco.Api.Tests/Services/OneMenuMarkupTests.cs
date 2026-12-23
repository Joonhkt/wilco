namespace Wilco.Api.Tests.Services;

/// <summary>
///     A single menu at the bottom: My tasks says everything about an operation, which arrives (light blue) and which ends (green, yellow,
///     red), without a duplicate toast.
/// </summary>
[TestFixture]
public sealed class OneMenuMarkupTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("TaskTray_ShouldOfferAnIconOnlyStopOnRunningLinesThroughTheExistingGestures", TaskTray_ShouldOfferAnIconOnlyStopOnRunningLinesThroughTheExistingGestures),
            ("TaskTray_ShouldNeverShowAFinishedPillOrTitleItAsDone", TaskTray_ShouldNeverShowAFinishedPillOrTitleItAsDone),
            ("AlertLines_ShouldUseTheThemeColoursAndHonourReducedMotion", AlertLines_ShouldUseTheThemeColoursAndHonourReducedMotion),
            ("Toasts_ShouldNeverAnnounceAnOperationLaunchOrEnd", Toasts_ShouldNeverAnnounceAnOperationLaunchOrEnd),
            ("TaskTray_ShouldOpenAndCloseWithTheBubbleAnimationAndNeverCutAClosingInProgress", TaskTray_ShouldOpenAndCloseWithTheBubbleAnimationAndNeverCutAClosingInProgress),
            ("Toasts_ShouldComeFromNoCallerThatFollowsAnOperation", Toasts_ShouldComeFromNoCallerThatFollowsAnOperation),
            ("TaskTray_ShouldFoldWhenNothingRunsOrWaitsWhateverWayItWasOpenedAndNeverSayEverythingIsDone", TaskTray_ShouldFoldWhenNothingRunsOrWaitsWhateverWayItWasOpenedAndNeverSayEverythingIsDone),
            ("TaskTray_ShouldKeepTheSameTypeSizesInTheBubbleAndTheOpenMenu", TaskTray_ShouldKeepTheSameTypeSizesInTheBubbleAndTheOpenMenu),
            ("TaskTray_ShouldShowTheArrivingAndEndingLineInsteadOfExpandingOrToasting", TaskTray_ShouldShowTheArrivingAndEndingLineInsteadOfExpandingOrToasting),
            ("TaskTray_ShouldCloseInAQuarterOfASecondInCssAndCode", TaskTray_ShouldCloseInAQuarterOfASecondInCssAndCode),
            ("TaskTray_ShouldListOnlyMyTasksWithoutAGroupOfTheOthers", TaskTray_ShouldListOnlyMyTasksWithoutAGroupOfTheOthers));

        // An Interrupt button in My tasks, in the menu, as an icon only.
        void TaskTray_ShouldOfferAnIconOnlyStopOnRunningLinesThroughTheExistingGestures()
        {
            var tray = Read("Wilco.Web", "Shared", "Components", "Proxmox", "TaskTray.razor");
            var session = Read("Wilco.Web", "Shared", "Components", "Proxmox", "TaskLogSession.cs");
            var css = Read("Wilco.Web", "wwwroot", "css", "proxmox.css");
            var english = Read("Entities", "Resources", "Ui", "en", "commun.json");

            Assert.Multiple(() =>
            {
                Assert.That(tray, Does.Contain("class=\"btn btn-link btn-sm btn-icon task-tray-stop\"").And.Contain("aria-label=\"@T(\"Interrompre\")\"")
                    .And.Contain("CommandIcons.Interrupt").And.Contain("@onclick:stopPropagation"), "icône seule, libellé en title et aria-label, le clic n'ouvre pas la ligne");
                Assert.That(tray, Does.Contain("entry.Job is { IsFinished: false } runningJob").And.Contain("task is { IsFinished: false } runningTask"), "lignes en cours seulement");
                Assert.That(tray, Does.Contain("JobAccessRules.CanInterrupt(jobAccess").And.Contain("TaskLogSession.StopRolesOf(runningTask)"), "mêmes droits que la page de l'opération et le journal");
                Assert.That(tray, Does.Contain("disabled=\"@_Access.IsViewingAs\"").And.Contain("Messages.Error_ViewAs_ReadOnly"), "grisé en « voir comme », avec la raison");
                Assert.That(tray, Does.Contain("JobCancelGesture.RunAsync(_Api").And.Contain("TaskLogSession.StopTaskAsync(_Api"), "même confirmation, même appel");
                var gesture = Read("Wilco.Web", "Shared", "Components", "Proxmox", "JobCancelGesture.cs");
                Assert.That(gesture, Does.Contain("api.CancelJobAsync(job.Id)").And.Contain("Messages.Ui_SousTaches_CancelConfirm"), "la confirmation et l'appel de la page de l'opération");
                Assert.That(session, Does.Contain("public static async Task<bool> StopTaskAsync(").And.Contain("Messages.Ui_TaskStop_Confirm"), "le geste d'arrêt d'une tâche est partagé");
                Assert.That(css, Does.Contain(".task-tray .task-tray-stop.btn, .task-tray .task-tray-stop.btn:hover:not(:disabled) { color: var(--danger-text); }"), "rouge de l'action Arrêter");
                Assert.That(english, Does.Contain("\"Interrompre\": \"Stop\""), "libellé anglais");
            });
        }

        // Ratchet: the "Tasks finished" mini-toast (folded end pill, cut title) does not come back: nothing to say, nothing shown.
        void TaskTray_ShouldNeverShowAFinishedPillOrTitleItAsDone()
        {
            var tray = Read("Wilco.Web", "Shared", "Components", "Proxmox", "TaskTray.razor");
            var css = Read("Wilco.Web", "wwwroot", "css", "proxmox.css");
            var offenders = new List<string>();
            foreach (var file in Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), "Wilco.Web"), "*.razor", SearchOption.AllDirectories)
                         .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
            {
                var text = File.ReadAllText(file);
                if (text.Contains("Ui_Tray_AllDone", StringComparison.Ordinal) || text.Contains("Tâches terminées", StringComparison.Ordinal))
                    offenders.Add(Path.GetRelativePath(RepositoryRoot(), file));
            }

            Assert.Multiple(() =>
            {
                Assert.That(tray, Does.Contain("TaskTrayGroups.ShowsPill(_Collapsed").And.Not.Contain("task-tray-done"), "replié et tout fini : pas de pastille");
                Assert.That(css, Does.Not.Contain("task-tray-done"));
                Assert.That(offenders, Is.Empty, "aucun écran n'affiche « Tâches terminées »");
            });
        }

        void AlertLines_ShouldUseTheThemeColoursAndHonourReducedMotion()
        {
            var css = Read("Wilco.Web", "wwwroot", "css", "proxmox.css");
            var start = css.IndexOf("/* My tasks collapsed", StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThan(0));
            var block = css[start..css.IndexOf("/* Small system icon", start, StringComparison.Ordinal)];

            Assert.Multiple(() =>
            {
                Assert.That(block, Does.Contain("task-tray-tone-success { background: var(--success-bg); }").And.Contain("task-tray-tone-warning { background: var(--warning-bg); }")
                    .And.Contain("task-tray-tone-danger { background: var(--danger-bg); }").And.Contain("var(--primary-light"));
                Assert.That(block, Does.Contain("task-tray-arrive 1s ease-out 1"), "le bleu repasse au fond normal en 1 s, une seule fois");
                Assert.That(block, Does.Not.Contain("infinite"));
                Assert.That(block, Does.Contain("@media (prefers-reduced-motion: reduce)").And.Contain("animation: none"));
            });
        }

        // Ratchet: "the other toast disappears completely". A task launch, follow-up or end toast does not come back.
        void Toasts_ShouldNeverAnnounceAnOperationLaunchOrEnd()
        {
            var service = Read("Wilco.Web", "Services", "ToastService.cs");
            var container = Read("Wilco.Web", "Shared", "Components", "ToastContainer.razor");
            var tray = Read("Wilco.Web", "Shared", "Components", "Proxmox", "TaskTray.razor");

            Assert.Multiple(() =>
            {
                Assert.That(service, Does.Not.Contain("ShowLaunched").And.Not.Contain("ShowTaskEnd").And.Not.Contain("bool Pending").And.Not.Contain("operationNumber"),
                    "ni « lancé », ni fin de tâche, ni n° d'opération dans un toast");
                Assert.That(container, Does.Not.Contain("Pending").And.Not.Contain("OperationNumber").And.Not.Contain("ToastRules").And.Not.Contain("TaskLogDialog"),
                    "le conteneur n'attend aucune fin et n'ouvre aucune tâche");
                Assert.That(tray, Does.Not.Contain("ShowInfo").And.Not.Contain("ShowSuccess").And.Not.Contain("ShowWarning"),
                    "Mes tâches ne fait aucun toast d'annonce : il montre la ligne (seul le refus d'une interruption se dit en toast d'erreur)");
            });
        }

        void TaskTray_ShouldOpenAndCloseWithTheBubbleAnimationAndNeverCutAClosingInProgress()
        {
            var tray = Read("Wilco.Web", "Shared", "Components", "Proxmox", "TaskTray.razor");
            var css = Read("Wilco.Web", "wwwroot", "css", "proxmox.css");

            Assert.Multiple(() =>
            {
                Assert.That(tray, Does.Contain("_Alerts.EmptiesOnExpire(").And.Contain("CloseThenAsync(() => _Alerts.Expire(DateTimeOffset.UtcNow), wholeBubble)"),
                    "une ligne échue seule ne fait pas ressortir toute la bulle");
                Assert.That(tray, Does.Contain("|| _Closing)"), "aucune échéance replanifiée pendant le retour dans la pastille");
                Assert.That(tray, Does.Contain("private async Task Toggle()").And.Contain("await FoldAsync();"), "le repli à la main retourne dans la pastille");
                Assert.That(css, Does.Contain(".task-tray:not(.collapsed) { transform-origin: bottom right; animation: task-tray-bubble-in"),
                    "le dépliage à la main sort de la pastille comme la bulle");
            });
        }

        void Toasts_ShouldComeFromNoCallerThatFollowsAnOperation()
        {
            var offenders = new List<string>();
            foreach (var file in Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), "Wilco.Web"), "*.*", SearchOption.AllDirectories)
                         .Where(f => (f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal)) && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
            {
                var text = File.ReadAllText(file);
                if (text.Contains("ShowLaunched", StringComparison.Ordinal) || text.Contains("ShowTaskEnd", StringComparison.Ordinal)
                    || text.Contains("TrackQuietly", StringComparison.Ordinal) || text.Contains("TrackJobQuietly", StringComparison.Ordinal))
                    offenders.Add(Path.GetRelativePath(RepositoryRoot(), file));
            }

            Assert.That(offenders, Is.Empty, "plus de toast de lancement ni de fin : tout passe par Mes tâches");
        }

        // Action finished: My actions folds instead of staying on "all actions are finished".
        void TaskTray_ShouldFoldWhenNothingRunsOrWaitsWhateverWayItWasOpenedAndNeverSayEverythingIsDone()
        {
            var tray = Read("Wilco.Web", "Shared", "Components", "Proxmox", "TaskTray.razor");
            var groups = Read("Entities", "Services", "TaskTrayGroups.cs");

            Assert.Multiple(() =>
            {
                Assert.That(tray, Does.Contain("TaskTrayGroups.AutoCollapses(_Collapsed, active, waiting)"), "le repli suit l'état (rien ne tourne ni n'attend), à chaque changement");
                Assert.That(tray, Does.Not.Contain("_FailuresSeen").And.Not.Contain("newFailure"), "un échec listé ou arrivé pendant l'ouverture ne retient plus le menu");
                Assert.That(tray, Does.Contain("if (_CollapseTimer is not null)"), "l'échéance lancée n'est pas relancée à chaque changement");
                Assert.That(tray, Does.Contain("!TaskTrayGroups.AutoCollapses(_Collapsed, TaskTrayGroups.ActiveCount(_Entries)"), "à l'échéance, une tâche repartie annule le repli");
                Assert.That(groups, Does.Not.Contain("Messages.Ui_Tray_AllDone"), "la pastille ne dit jamais « Tâches terminées »");
            });
        }

        // Font too large in the dialog: the title of a single task (button) took the 15 px of the body.
        void TaskTray_ShouldKeepTheSameTypeSizesInTheBubbleAndTheOpenMenu()
        {
            var css = Read("Wilco.Web", "wwwroot", "css", "proxmox.css");

            Assert.Multiple(() =>
            {
                Assert.That(css, Does.Contain("button.task-tray-title-button { padding: 0; border: 0; background: transparent; font-family: inherit; font-size: 0.8125rem; font-weight: 600;"),
                    "titre d'une tâche seule : 0.8125rem / 600 comme celui d'un job");
                Assert.That(css, Does.Not.Contain("button.task-tray-title-button { padding: 0; border: 0; background: transparent; font: inherit"));
                Assert.That(css, Does.Contain(".task-tray.task-tray-alerting .task-tray-toggle { font-size: 0.875rem; }"), "en-tête de la bulle : 0.875rem comme le menu déplié");
                Assert.That(css, Does.Contain(".task-tray-title {\n    font-size: 0.8125rem;\n    font-weight: 600;").Or.Contain(".task-tray-title {\r\n    font-size: 0.8125rem;\r\n    font-weight: 600;"));
                Assert.That(css, Does.Contain(".task-tray-sub { overflow: hidden; font-size: 0.75rem;"));
            });
        }

        void TaskTray_ShouldShowTheArrivingAndEndingLineInsteadOfExpandingOrToasting()
        {
            var tray = Read("Wilco.Web", "Shared", "Components", "Proxmox", "TaskTray.razor");

            Assert.Multiple(() =>
            {
                Assert.That(tray, Does.Contain("_Alerts.Update(alertEntries").And.Contain("TaskTrayAlerts.Visible(_Alerts.Alerts, TaskTrayAlerts.MaxVisible)"), "au plus 3 lignes, puis « + N »");
                Assert.That(tray, Does.Not.Contain("ShowEnd(").And.Not.Contain("task-tray-bump").And.Not.Contain("task-tray-new"), "plus d'agrandissement ni de rebond");
                Assert.That(tray, Does.Contain("HideAlerts").And.Contain("IgnoreAlert").And.Contain("aria-label=\"@T(\"Masquer\")\"").And.Contain("@T(\"Ignorer\")"), "chaque ligne : Masquer et Ignorer, en icônes");
                Assert.That(tray, Does.Contain("OpenAlertAsync"), "clic sur la ligne : la tâche");
                Assert.That(tray, Does.Contain("InterfaceSettings.TrayEndOkSeconds").And.Contain("InterfaceSettings.TrayEndWarningSeconds"), "délais = réglages");
            });
        }

        // My tasks only shows my tasks, not all the running Proxmox tasks.
        void TaskTray_ShouldListOnlyMyTasksWithoutAGroupOfTheOthers()
        {
            var tray = Read("Wilco.Web", "Shared", "Components", "Proxmox", "TaskTray.razor");
            var css = Read("Wilco.Web", "wwwroot", "css", "proxmox.css");
            var menu = Read("Wilco.Web", "Shared", "Components", "Layout", "OperationsMenu.razor");

            Assert.Multiple(() =>
            {
                Assert.That(tray, Does.Not.Contain("Les autres ·").And.Not.Contain("_Others").And.Not.Contain("task-tray-others"), "plus de groupe « Les autres »");
                Assert.That(css, Does.Not.Contain("task-tray-others").And.Not.Contain("task-tray-other "), "ni son style");
                Assert.That(tray, Does.Contain("_Hub.Tasks.Where(IsMine)"), "le bandeau ne prend que mes tâches");
                Assert.That(menu, Does.Contain("tasks.Where(t => OperationsPanel.IsMine(t, _UserEmail))"), "le menu aussi");
            });
        }

        // Faster closing animation: 0.25 s in CSS and in the code, both equal; opening stays at 0.6 s.
        void TaskTray_ShouldCloseInAQuarterOfASecondInCssAndCode()
        {
            var tray = Read("Wilco.Web", "Shared", "Components", "Proxmox", "TaskTray.razor");
            var css = Read("Wilco.Web", "wwwroot", "css", "proxmox.css");

            Assert.Multiple(() =>
            {
                Assert.That(css, Does.Contain("animation: task-tray-bubble-out 0.25s ease-in 1 forwards;"));
                Assert.That(tray, Does.Contain("ClosingTime = TimeSpan.FromMilliseconds(250);"));
                Assert.That(css, Does.Contain("animation: task-tray-bubble-in 0.6s cubic-bezier(0.2, 0.8, 0.2, 1) 1;"), "l'ouverture reste à 0,6 s");
            });
        }
    }

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path]));
}
