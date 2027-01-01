using System.Globalization;
using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Texts of the maintenance wizard derived from the preview: timeline subtitles and tooltips, chips, launch lines.</summary>
public static class MaintenanceWizardStepRules
{
    /// <summary>
    ///     "Update only" and "Remove the CD" on opening the wizard: those of the reopened schedule,
    ///     otherwise none; never inherited from another node or datacenter (the same VMID elsewhere is not the same VM).
    /// </summary>
    public static (bool InPlace, IReadOnlyList<int> EjectCdVmIds) OpeningInPlaceAndCd(MaintenanceRequest? scheduled) =>
        scheduled is null ? (false, []) : (scheduled.UpdateInPlace, [.. scheduled.EjectCdVmIds]);

    /// <summary>Name of a VM of the preview, its number if it is not in it (or without a preview).</summary>
    public static string GuestName(IReadOnlyList<MaintenanceGuestDto>? guests, int vmId) =>
        guests?.FirstOrDefault(g => g.VmId == vmId)?.Name ?? vmId.ToString(CultureInfo.InvariantCulture);

    /// <summary>"eval-test-1 and eval-test-2", "a, b and c", beyond 3: "a, b, c and 2 others".</summary>
    public static string GuestNames(IReadOnlyList<MaintenanceGuestDto> guests, IReadOnlyList<int> vmIds) => Words.List([.. vmIds.Select(id => GuestName(guests, id))]);

    /// <summary>
    ///     What changes when the preview is recomputed for the same request: VM arrived on the node or gone, target changed; at most
    ///     <paramref name="max" /> lines then "(+n)". Empty at the first preview, or if the node or the operations are no longer the same.
    /// </summary>
    public static IReadOnlyList<string> PlanChanges(MaintenancePreviewDto? before, MaintenancePreviewDto after, int max = 3)
    {
        ArgumentNullException.ThrowIfNull(after);
        if (before is null || before.Node != after.Node || before.Operations != after.Operations)
            return [];
        var lines = new List<string>();
        var old = before.Guests.ToDictionary(g => g.VmId);
        foreach (var guest in after.Guests)
        {
            if (!old.TryGetValue(guest.VmId, out var was))
                lines.Add(T("{0} est arrivée sur {1}", guest.Name, after.Node));
            // A VM that was leaving stays, a VM that was staying leaves (CD removed, moved anyway): said as such, never "stays in place → node".
            else if (was.Target != guest.Target)
                lines.Add(was.Target is null ? guest.EjectCd ? T("{0} : CD retiré, puis migrée vers {1}", guest.Name, guest.Target!)
                        : guest.DeleteSnapshots ? T("{0} : snapshots supprimés, puis migrée vers {1}", guest.Name, guest.Target!) : T("{0} : migrée vers {1}", guest.Name, guest.Target!)
                    : guest.Target is null ? T("{0} : reste sur place (au lieu de {1})", guest.Name, was.Target)
                    : T("{0} : {1} → {2}", guest.Name, was.Target, guest.Target));
        }

        lines.AddRange(before.Guests.Where(g => after.Guests.All(a => a.VmId != g.VmId)).Select(g => T("{0} a quitté {1}", g.Name, after.Node)));
        var shown = lines.Take(Math.Max(1, max)).ToList();
        if (lines.Count > shown.Count)
            shown.Add(T("(+{0})", lines.Count - shown.Count));
        return shown;
    }

    /// <summary>Running VMs that cannot leave ("VMs that cannot migrate" chip in yellow), those hidden from a node member included.</summary>
    public static int StuckRunning(MaintenancePreviewDto? preview) =>
        preview is null ? 0 : preview.Guests.Count(g => g is { Migratable: false, HaMoved: false, RetriedAtTurn: false, Status: "running" }) + preview.HiddenStuck;

    /// <summary>
    ///     VMs that the maintenance will shut down: those chosen one by one, then, with "VMs that cannot migrate: shut them down" and "Evacuate", the
    ///     running VMs that cannot leave (neither left running, nor moved anyway, nor taken by HA, nor CD removed); like the plan.
    /// </summary>
    public static IReadOnlyList<int> ShutDownVmIds(IReadOnlyList<MaintenanceGuestDto>? guests, IReadOnlyList<int> shutdownVmIds, MaintenanceOperations effective,
        bool shutdownAll)
    {
        ArgumentNullException.ThrowIfNull(shutdownVmIds);
        var ids = shutdownVmIds.ToList();
        if (shutdownAll && effective.HasFlag(MaintenanceOperations.Evacuate) && guests is not null)
            ids.AddRange(guests.Where(g => g is { Migratable: false, Status: "running", HaMoved: false, StayChosen: false, MoveAnyway: false, EjectCd: false })
                .Select(g => g.VmId).Where(id => !ids.Contains(id)));
        return ids;
    }

    /// <summary>Under the plan, one line each: VMs shut down during the maintenance, steps launched by hand.</summary>
    public static IReadOnlyList<string> LaunchDetails(IReadOnlyList<MaintenanceGuestDto>? guests, IReadOnlyList<int> shutdownVmIds,
        MaintenanceOperations manualOperations, MaintenanceOperations effective, string? node = null, bool shutdownAll = false)
    {
        var lines = new List<string>();
        if (ShutDownVmIds(guests, shutdownVmIds, effective, shutdownAll) is { Count: > 0 } off)
            lines.Add(T("Éteintes pendant la maintenance : {0}", string.Join(", ", off.Select(id => GuestName(guests, id)))));
        // Evacuate: the running VMs that will not leave, named before running, not discovered as "Partial failures".
        if (node is not null && MaintenanceFrictionRules.Staying(guests, effective, shutdownAll) is { Count: > 0 } staying)
            lines.Add(T("Resteront en marche sur {0} : {1}", node, string.Join(", ", staying)));

        var manual = MaintenancePlanner.Order.Where(o => manualOperations.HasFlag(o) && effective.HasFlag(o)).Select(MaintenancePlanner.Label).ToList();
        if (manual.Count > 0)
            lines.Add(T("À la main (« Lancer l'étape ») : {0}", string.Join(", ", manual)));
        return lines;
    }

    /// <summary>Timeline columns without "Back up the host" when the preview says the setting is off (before the first preview: shown).</summary>
    public static IReadOnlyList<IReadOnlyList<MaintenanceOperations>> FriseColumns(IReadOnlyList<IReadOnlyList<MaintenanceOperations>> columns,
        MaintenancePreviewDto? preview) =>
        preview is { HostBackupEnabled: false } ? [.. columns.Where(c => !c.Contains(MaintenanceOperations.BackupHost))] : columns;

    /// <summary>Tooltip of an operation: what it does, then its actions planned by the preview; if greyed out, why.</summary>
    public static string StepTitle(MaintenanceOperations operation, bool on, bool locked, MaintenancePreviewDto? preview)
    {
        var label = MaintenancePlanner.Label(operation);
        if (locked && on)
            return T("{0} : imposée par une autre opération cochée (voir la note sous la frise).", label);
        if (locked && operation == MaintenanceOperations.BackupHost)
            return T("Sauvegarder l'hôte : seulement avec « Mettre à jour » cochée.");
        if (locked)
            return operation == MaintenanceOperations.Return
                ? T("Aucune VM évacuée de ce nœud n'attend son retour : rien à récupérer (cochez « Évacuer » pour les ramener après).")
                : T("{0} : retirée (voir la note sous la frise).", label);
        var actions = preview?.Plan.FirstOrDefault(p => p.Operation == operation)?.Actions ?? [];
        return T("{0} : {1}", label, MaintenanceWizardLabelRules.Hint(operation)) + (actions.Count > 0 ? "\n· " + string.Join("\n· ", actions) : "");
    }

    /// <summary>What the operation touches, in two words: "noout Ceph", "HA · 14 VM", "20 VM", "23 packages", "kernel 6.8.12-9".</summary>
    /// <summary>A sentence for the step jargon: "noout" (Ceph does not react to a node shutdown, so no useless data copying).</summary>
    public static string? StepSubHint(MaintenanceOperations operation) => operation switch
    {
        MaintenanceOperations.Prepare or MaintenanceOperations.Control =>
            T("noout : Ceph ne recopie pas les données tant que le nœud est absent, il les retrouve à son retour."),
        _ => null
    };

    public static string StepSub(MaintenanceOperations operation, MaintenancePreviewDto? preview, MaintenanceOperations effective, MaintenanceRebootMode reboot)
    {
        if (operation == MaintenanceOperations.Shutdown)
            return T("rallumage à la main");
        if (preview is not { } p)
            return "";
        var ha = p.Guests.Count(g => g.Ha);
        return operation switch
        {
            MaintenanceOperations.Prepare => !p.CephPresent ? T("sans Ceph") : p.CephNooutAlready ? T("noout déjà posé") : "noout Ceph",
            MaintenanceOperations.HaMaintenance => p.NodeHaMaintenance ? T("déjà en maintenance") : ha > 0 ? T("HA · {0} VM", ha) : T("aucune VM sous HA"),
            MaintenanceOperations.Evacuate => MaintenancePlanner.EvacuateSummary(p.Guests, p.HiddenGuests, p.HiddenMoving),
            MaintenanceOperations.BackupHost => p.HostBackup is { Needed: false } ? T("non nécessaire") : T("avant la mise à jour"),
            MaintenanceOperations.Update => p.UpdatesError is not null ? T("illisible") : p.PackagesPending > 0 ? Words.N(p.PackagesPending, T("paquet"), T("paquets")) : T("à jour"),
            MaintenanceOperations.Reboot => reboot switch
            {
                MaintenanceRebootMode.Always => T("toujours"),
                MaintenanceRebootMode.Never => T("jamais"),
                _ => (p.RebootRequired || p.KernelUpdatePending) && p.InstalledKernel is { } kernel ? T("noyau {0}", kernel.Replace("-pve", "", StringComparison.Ordinal))
                    : p.RebootRequired || p.KernelUpdatePending ? T("nouveau noyau") : T("si requis")
            },
            MaintenanceOperations.Control => p.CephPresent ? "Ceph · noout" : T("en ligne"),
            MaintenanceOperations.HaExit => MaintenancePlanner.HaExitAsked(effective, p.HaManaged, p.NodeHaMaintenance) ? "HA"
                : effective.HasFlag(MaintenanceOperations.HaMaintenance) && p.NodeHaMaintenance ? T("laissée en place")
                : T("rien à lever"),
            _ => ReturnSub(p, effective)
        };
    }

    /// <summary>
    ///     Subtitle of "Bring back": "1 evacuated + 1 to bring back" when VMs leave now AND others are already waiting
    ///     (never a VM counted twice), otherwise "N VM", or "nothing".
    /// </summary>
    public static string ReturnSub(MaintenancePreviewDto preview, MaintenanceOperations effective)
    {
        // VMs outside their scope that leave are counted too (like Evacuate), never named.
        var moving = effective.HasFlag(MaintenanceOperations.Evacuate) ? MaintenancePlanner.MovingCount(preview.Guests) + preview.HiddenMoving : 0;
        var waiting = preview.PendingReturn.Count(r => !r.Stays);
        return moving > 0 && waiting > 0
            ? T("{0} + {1} à ramener", Words.N(moving, T("évacuée"), T("évacuées")), waiting)
            : moving + waiting is var count and > 0 ? Words.N(count, "VM", T("VM@@pluriel")) : T("rien");
    }

    /// <summary>Short label of a check (chip); the detail is on hover.</summary>
    public static string ShortLabel(MaintenanceCheckDto check, MaintenancePreviewDto preview, IReadOnlyCollection<int> shutdownVmIds) => check.Code switch
    {
        "operations" => T("Opérations"),
        "node" => check.Status == MaintenanceCheckStatus.Ok ? T("En ligne") : T("Hors ligne"),
        "concurrency" => T("Seul@@cluster"),
        "quorum" => "Quorum",
        "ceph" => "Ceph",
        "backups" => T("Sauvegarde"),
        "load" => T("Place@@ram"),
        "non-migratable" when check.Status == MaintenanceCheckStatus.Ok => T("Migrables"),
        "non-migratable" when preview.StaleLocks.Count > 0 && preview.Guests.All(g => g.Migratable || shutdownVmIds.Contains(g.VmId)) => T("Migrables"),
        "locks" => preview.StaleLocks.Count > 1 ? T("{0} verrous restés", preview.StaleLocks.Count) : T("Verrou resté"),
        // The count of the line (chosen, unable to migrate and shut down, already off), never just the chosen ones (not "1" when 24 are off).
        "shutdown-chosen" => Math.Max(check.Guests.Count, shutdownVmIds.Count) is var off && off > 1 ? T("{0} éteintes pendant la maintenance", off) : T("Éteinte pendant la maintenance"),
        MaintenancePlanner.RetriedCode => check.Guests.Count > 1 ? T("{0} tentées au moment voulu", check.Guests.Count) : T("1 tentée au moment voulu"),
        "ha-moved" => check.Guests.Count > 1 ? T("{0} déplacées par la HA", check.Guests.Count) : T("Déplacée par la HA"),
        // No running VM held: the line is about the stopped VMs left on the node, the chip too ("1 not migratable" for 13 left).
        "non-migratable" when StuckRunningCount(preview, shutdownVmIds) == 0 && StoppedLeft(preview) is var left and > 0 =>
            left > 1 ? T("{0} arrêtées laissées", left) : T("1 arrêtée laissée"),
        "non-migratable" => StuckRunningCount(preview, shutdownVmIds) is var stuck && stuck > 1 ? T("{0} non migrables", stuck) : T("1 non migrable"),
        "entry" => T("Point d'entrée"),
        "update-mode" => T("Mode"),
        "ha-policy" => preview.HaShutdownPolicy == HaPolicyRules.Migrate ? "HA migrate" : T("Politique HA"),
        "updates" => preview.UpdatesError is not null ? T("illisible") : Words.N(preview.PackagesPending, T("paquet"), T("paquets")),
        "return" => T("{0} à récupérer", preview.PendingReturn.Count(r => !r.Stays)),
        _ => check.Label
    };

    private static int StuckRunningCount(MaintenancePreviewDto preview, IReadOnlyCollection<int> shutdownVmIds) =>
        preview.Guests.Count(g => g is { Migratable: false, HaMoved: false, RetriedAtTurn: false, Status: "running" } && !shutdownVmIds.Contains(g.VmId)) + preview.HiddenStuck;

    /// <summary>Stopped VMs that the plan leaves on the node ("Leave" choice, or without a target).</summary>
    private static int StoppedLeft(MaintenancePreviewDto preview) => preview.Guests.Count(g => g is { Migratable: false, HaMoved: false } && g.Status != "running");

    /// <summary>
    ///     Reason that greys out "Run" for the whole cluster: that of the preview, the plan computation failed (the old plan no longer holds), an
    ///     impossible plan, then the arrival choice to be made.
    /// </summary>
    public static string? ClusterBlocked(string? previewBlocked, string? planError, ClusterPlanDto? plan, string? arrival) =>
        previewBlocked ?? planError ?? (plan is { Verdict: ClusterPlanVerdict.Impossible } impossible ? impossible.Reason : null) ?? arrival;

    /// <summary>Cluster servers in the chosen order (those outside the order at the end), or in the preview order.</summary>
    public static List<ClusterUpdateNodeDto> Ordered(IReadOnlyList<ClusterUpdateNodeDto> nodes, List<string>? order) => order is null
        ? [.. nodes]
        : [.. nodes.OrderBy(n => order.IndexOf(n.Node) is var i and >= 0 ? i : int.MaxValue)];

    /// <summary>Retained order: nothing (preview order) if it is identical to it.</summary>
    public static List<string>? KeptOrder(IReadOnlyList<ClusterUpdateNodeDto>? nodes, List<string> order) =>
        nodes is not null && order.SequenceEqual(nodes.Select(n => n.Node)) ? null : order;

    /// <summary>Drag and drop: the moved server takes the place of the target.</summary>
    public static List<string> Dropped(IReadOnlyList<string> order, string dragged, string target)
    {
        var moved = order.ToList();
        var to = moved.IndexOf(target);
        moved.Remove(dragged);
        moved.Insert(to, dragged);
        return moved;
    }

    /// <summary>Arrows: the server swaps places with its neighbour; nothing outside the bounds.</summary>
    public static List<string>? Moved(IReadOnlyList<string> order, string node, int delta)
    {
        var moved = order.ToList();
        var from = moved.IndexOf(node);
        var to = from + delta;
        if (from < 0 || to < 0 || to >= moved.Count)
            return null;
        (moved[from], moved[to]) = (moved[to], moved[from]);
        return moved;
    }
}
