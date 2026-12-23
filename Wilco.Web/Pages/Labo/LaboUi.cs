using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using static Entities.Localization.Text;

namespace Wilco.Pages.Labo;

/// <summary>Labels and badges common to the lab pages.</summary>
internal static class LaboUi
{
    /// <summary>"the VM" for a single one, "the 3 VMs" otherwise (tooltips and confirmations).</summary>
    public static string TheVms(int count) => count == 1 ? T("la VM") : T("les {0} VM", count);

    public static string Memory(long mb) => DisplayFormat.GbFromMb(mb) + "\u00A0" + T("Go");

    public static (string Css, string Label) State(LaboEnvironmentDto env)
    {
        var running = env.Vms.Count(v => GuestStatuses.IsRunning(v.Status));
        return env.State switch
        {
            LaboState.Creating => ("badge-info", Messages.Labo_Ui_State_Creating),
            LaboState.Failed => ("badge-danger", Messages.Labo_Ui_State_Failed),
            LaboState.Expired => ("badge-warning", Messages.Labo_Ui_State_Expired),
            LaboState.Deleting => ("badge-secondary", Messages.Labo_Ui_State_Deleting),
            _ when env.Vms.Count > 0 && running == env.Vms.Count => ("badge-success", Messages.Labo_Ui_State_Running),
            _ when running == 0 => ("badge-secondary", Messages.Labo_Ui_State_Stopped),
            _ => ("badge-warning", string.Format(CultureInfo.CurrentCulture, Messages.Labo_Ui_State_Partial, running, env.Vms.Count))
        };
    }

    public static string Expiry(LaboEnvironmentDto env, DateTimeOffset now) =>
        env.State == LaboState.Expired
            ? string.Format(CultureInfo.CurrentCulture, Messages.Labo_Ui_Expired, env.DeleteAt.ToLocalTime())
            : LaboRules.DaysLeft(now, env.ExpiresAt) switch
            {
                0 => Messages.Labo_Ui_ExpiresToday,
                1 => Messages.Labo_Ui_ExpiresTomorrow,
                var d => string.Format(CultureInfo.CurrentCulture, Messages.Labo_Ui_ExpiresIn, d)
            };

    /// <summary>Card badge: "expires in 3 d", "expires today" on the last day, "expired".</summary>
    public static string ExpiryBadge(LaboEnvironmentDto env, DateTimeOffset now) =>
        env.State == LaboState.Expired ? T("expiré") : LaboRules.DaysLeft(now, env.ExpiresAt) is 0 ? Messages.Labo_Ui_ExpiresToday : T("expire dans {0} j", LaboRules.DaysLeft(now, env.ExpiresAt));

    /// <summary>
    ///     Large figure of "Lifetime": "12 days", "1 day", "expires today" on the last day (never "0 days", like the badge
    ///     and the tooltip), "expired".
    /// </summary>
    public static string DaysLeftText(LaboEnvironmentDto env, DateTimeOffset now) =>
        env.State == LaboState.Expired ? T("expiré") : LaboRules.DaysLeft(now, env.ExpiresAt) is var left && left == 0 ? Messages.Labo_Ui_ExpiresToday : Days(left);

    /// <summary>"automatic deletion on 12/11/2026".</summary>
    public static string DeleteAt(DateTimeOffset deleteAt) => string.Format(CultureInfo.CurrentCulture, Messages.Labo_Ui_DeleteAt, deleteAt.ToLocalTime());

    public static bool ExpiresSoon(LaboEnvironmentDto env, LaboSettingsDto settings, DateTimeOffset now) =>
        env.State == LaboState.Expired || LaboRules.DaysLeft(now, env.ExpiresAt) <= settings.ReminderDays;

    /// <summary>
    ///     Date the API will set for "Extend by <paramref name="days" />", capped by <paramref name="capDays" /> (null:
    ///     admin, no ceiling); null: ceiling already reached. Same calculation as <c>LaboService.ExtendAsync</c>.
    /// </summary>
    public static DateTimeOffset? Promised(LaboEnvironmentDto env, int days, int? capDays, DateTimeOffset now) =>
        LaboLifetime.Promised(now, env.ExpiresAt, days, env.CreatedAt, capDays);

    /// <summary>Why "Extend" is no longer offered (maximum duration of the profile, counted from creation, reached); null otherwise.</summary>
    public static string? CapReachedReason(LaboEnvironmentDto env, int? capDays, DateTimeOffset now) =>
        capDays is { } cap && Promised(env, 1, cap, now) is null ? T("Durée maximale du profil atteinte ({0} jours depuis la création).", cap) : null;

    /// <summary>"Ceiling of 30 days since creation." when the ceiling shortens the extension, otherwise an empty string.</summary>
    public static string CapNote(LaboEnvironmentDto env, int days, int? capDays, DateTimeOffset now) =>
        LaboLifetime.CapBites(now, env.ExpiresAt, days, env.CreatedAt, capDays) ? T("Plafond de {0} jours depuis la création.", capDays ?? 0) : "";

    /// <summary>True if the environment has a Linux VM (SSH) but neither my keys nor the team's will be set on it: "no key" on the card.</summary>
    public static bool HasNoKey(LaboEnvironmentDto env, AccueilLaboDto accueil) =>
        env.Vms.Any(v => v.SshUser is not null) && accueil.MyKeys.Count + accueil.TeamKeys.Count == 0;

    /// <summary>An admin without a ceiling (setting "admin without duration ceiling") sees it stated in the "Extend" window; otherwise empty.</summary>
    public static string AdminCapNote(bool isAdmin, int? capDays) =>
        isAdmin && capDays is null ? T("Pas de plafond de durée pour un administrateur.") : "";

    /// <summary>Sentence of the "Extend" confirmation: the actual new expiry, the deletion, the ceiling if it shortens it.</summary>
    public static string ExtendNote(LaboEnvironmentDto env, int days, int? capDays, int graceDays, DateTimeOffset now)
    {
        if (Promised(env, days, capDays, now) is not { } expires)
            return string.Format(CultureInfo.CurrentCulture, Messages.Labo_Error_MaxDaysReached, capDays ?? 0);
        var text = T("Nouvelle expiration : {0:dd/MM/yyyy} (suppression automatique le {1:dd/MM/yyyy}).", expires.ToLocalTime(),
            LaboLifetime.DeleteAt(expires, graceDays).ToLocalTime());
        return CapNote(env, days, capDays, now) is { Length: > 0 } cap ? text + " " + cap : text;
    }

    /// <summary>"1 extension left", "self-service extensions used".</summary>
    public static string ExtensionsLeft(LaboEnvironmentDto env, LaboSettingsDto settings) =>
        settings.MaxExtensions == 0
            ? Messages.Labo_Ui_ExtensionsNone
            : env.ExtensionsLeft switch
            {
                0 => Messages.Labo_Ui_ExtensionsUsed,
                1 => Messages.Labo_Ui_ExtensionsOne,
                var n => string.Format(CultureInfo.CurrentCulture, Messages.Labo_Ui_ExtensionsMany, n)
            };

    /// <summary>"1 day", "30 days".</summary>
    public static string Days(int days) => days == 1 ? Messages.Labo_Ui_Day : string.Format(CultureInfo.CurrentCulture, Messages.Labo_Ui_Days, days);

    /// <summary>What an environment created now for <paramref name="days" /> days will become: automatic deletion, possible extensions.</summary>
    public static string Lifetime(LaboSettingsDto settings, DateTimeOffset now, int days)
    {
        var expires = now.AddDays(days);
        var deleteAt = LaboLifetime.DeleteAt(expires, settings.GraceDays);
        return settings.MaxExtensions > 0
            ? string.Format(CultureInfo.CurrentCulture, Messages.Labo_Ui_Lifetime, deleteAt.ToLocalTime(), expires.ToLocalTime(), Days(settings.GraceDays),
                settings.MaxExtensions, Days(settings.ExtensionDays))
            : string.Format(CultureInfo.CurrentCulture, Messages.Labo_Ui_LifetimeNoExtension, deleteAt.ToLocalTime(), expires.ToLocalTime(),
                Days(settings.GraceDays));
    }

    public static (string Css, string Label) Request(LaboExtensionState state) => state switch
    {
        LaboExtensionState.Pending => ("badge-info", Messages.Labo_Ui_Request_Pending),
        LaboExtensionState.Granted => ("badge-success", Messages.Labo_Ui_Request_Granted),
        _ => ("badge-danger", Messages.Labo_Ui_Request_Refused)
    };

    /// <summary>Badge of a VM: green when running; fixed gray otherwise (stopped, paused, absent or unknown): never the one of a creation.</summary>
    public static string StatusDot(string status) => status == GuestStatuses.Running ? "status-running" : "status-stopped";

    /// <summary>Translated label of a VM status (title and accessible name of the badge).</summary>
    public static string StatusLabel(string status) => status switch
    {
        GuestStatuses.Running => T("en marche"),
        GuestStatuses.Stopped or GuestStatuses.Paused or GuestStatuses.Suspended => T("arrêtée"),
        LaboRules.AbsentVmStatus => T("absente"),
        _ => T("inconnue")
    };

    /// <summary>Icon of an access recipient: person, group, everyone.</summary>
    public static string PrincipalIcon(LaboPrincipalType type) => type switch
    {
        LaboPrincipalType.Everyone => "bi-globe2",
        LaboPrincipalType.Group => "bi-people",
        _ => "bi-person"
    };
}
