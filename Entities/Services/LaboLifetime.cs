using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Email reminder due to the owner of an environment.</summary>
public enum LaboReminder
{
    None,

    /// <summary>The expiry is approaching (<see cref="LaboSettingsDto.ReminderDays" /> days before).</summary>
    BeforeExpiry,

    /// <summary>Expired: VMs powered off, deletion on the stated date.</summary>
    Expired,

    /// <summary>Day before the automatic deletion.</summary>
    BeforeDeletion
}

/// <summary>What the reminders look at in an environment: its state, its dates and the reminders already sent.</summary>
public sealed record LaboReminderState(
    LaboState State,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? ReminderSentAt,
    DateTimeOffset? ExpiredNoticeAt,
    DateTimeOffset? DeletionNoticeAt);

/// <summary>
///     Lifetime of an environment (pure core): initial duration, automatic deletion date, self-service extensions (of a
///     configured duration, a configured number of times, from the current expiry), then request to the administrators; email reminders due.
/// </summary>
public static class LaboLifetime
{
    /// <summary>Date of the automatic deletion: expiry + grace period.</summary>
    public static DateTimeOffset DeleteAt(DateTimeOffset expiresAt, int graceDays) => expiresAt.AddDays(Math.Max(0, graceDays));

    /// <summary>
    ///     Expiry kept when the environment really expires (<paramref name="now" />), so that the grace period is always given in full: its date may be
    ///     long past (wilco stopped meanwhile, older database put back).
    /// </summary>
    public static DateTimeOffset ExpiredAt(DateTimeOffset expiresAt, DateTimeOffset now) => now > expiresAt ? now.ToUniversalTime() : expiresAt;

    /// <summary>
    ///     The same once expired: counted from the notice of expiry when it left later (datacenter silent, channel down), so that its owner always has
    ///     the whole grace period.
    /// </summary>
    public static DateTimeOffset DeleteAt(DateTimeOffset expiresAt, DateTimeOffset? expiredNoticeAt, int graceDays) =>
        DeleteAt(expiredNoticeAt is { } notice && notice > expiresAt ? notice : expiresAt, graceDays);

    /// <summary>
    ///     The dates of the environment page: "expires on 26/10, deleted on 02/11"; once expired,
    ///     "expired since 26/10, deleted on 02/11" ("until" would say the opposite).
    /// </summary>
    public static string DatesPhrase(LaboState state, string expires, string deletes) =>
        string.Format(CultureInfo.CurrentCulture, state == LaboState.Expired ? Messages.Labo_Life_DatesExpired : Messages.Labo_Life_Dates, expires, deletes);

    /// <summary>Connecting to a VM (password, RDP) or starting it: an expired environment has its VMs powered off, it must be extended first.</summary>
    public static bool AllowsConnection(LaboState state) => state != LaboState.Expired;

    /// <summary>The date sentence in the note of a lab VM ("Expire le 25/10/2026, supprimé automatiquement le 01/11/2026 sauf prolongation.").</summary>
    public static string NoteDates(DateTimeOffset expiresAt, int graceDays, bool expired = false) => string.Create(CultureInfo.InvariantCulture,
        $"{(expired ? "Expiré depuis le" : "Expire le")} {expiresAt.ToLocalTime():dd/MM/yyyy}, supprimé automatiquement le {DeleteAt(expiresAt, graceDays).ToLocalTime():dd/MM/yyyy} sauf prolongation.");

    /// <summary>
    ///     The note with the real dates after an extension: only the date sentence changes, the rest of the note (perhaps written by
    ///     hand) stays. <paramref name="expired" />: the environment has expired, the sentence says "Expiré depuis le … ". Null if the note does
    ///     not have this sentence, or if it is already up to date: nothing to write.
    /// </summary>
    public static string? NoteWithDates(string? note, DateTimeOffset expiresAt, int graceDays, bool expired = false)
    {
        if (string.IsNullOrEmpty(note) || !_NoteDates.IsMatch(note))
            return null;
        var updated = _NoteDates.Replace(note, NoteDates(expiresAt, graceDays, expired).Replace("$", "$$", StringComparison.Ordinal), 1);
        return updated == note ? null : updated;
    }

    private static readonly Regex _NoteDates = new(@"(?:Expire le|Expiré depuis le) \d{2}/\d{2}/\d{4}, supprimé automatiquement le \d{2}/\d{2}/\d{4} sauf prolongation\.", RegexOptions.CultureInvariant);

    /// <summary>Longest initial duration: the lifetime of the lab, capped by the quota of the profile.</summary>
    public static int MaxInitialDays(LaboSettingsDto settings, LaboQuotaDto quota)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(quota);
        return Math.Max(1, Math.Min(settings.LifetimeDays, quota.MaxDays));
    }

    /// <summary>Message if the requested duration exceeds the allowed initial duration, otherwise null.</summary>
    public static string? CheckInitialDays(LaboSettingsDto settings, LaboQuotaDto quota, int days)
    {
        var max = MaxInitialDays(settings, quota);
        return days < 1 || days > max ? string.Format(CultureInfo.CurrentCulture, Messages.Labo_Error_Lifetime, max) : null;
    }

    /// <summary>Self-service extensions still possible.</summary>
    public static int ExtensionsLeft(int extensions, int maxExtensions) => Math.Max(0, maxExtensions - extensions);

    /// <summary>
    ///     The request to the administrators is open when self-service is used up (no more extension) or when the maximum duration of the profile
    ///     is reached (a remaining extension is of no use anymore, the cap blocks it).
    /// </summary>
    public static bool CanAskIt(int extensionsLeft, bool capReached) => extensionsLeft <= 0 || capReached;

    /// <summary>
    ///     New expiry: one extension counted from the current expiry (from now if it has already passed: an
    ///     expired environment starts again for a full extension).
    /// </summary>
    public static DateTimeOffset Extended(DateTimeOffset now, DateTimeOffset expiresAt, int extensionDays) =>
        (expiresAt > now ? expiresAt : now).AddDays(extensionDays);

    /// <summary>
    ///     Self-service extension capped by the maximum duration of the profile (docs/labo.md, "Maximum duration": 60 days for an infra
    ///     admin), counted since creation: "+30 d" stops at the cap. Null: the cap is already reached (request to the administrators).
    /// </summary>
    public static DateTimeOffset? ExtendedWithinCap(DateTimeOffset now, DateTimeOffset expiresAt, int extensionDays, DateTimeOffset createdAt, int maxDays)
    {
        var cap = createdAt.AddDays(Math.Max(1, maxDays));
        var start = expiresAt > now ? expiresAt : now;
        if (start >= cap)
            return null;
        var wanted = start.AddDays(extensionDays);
        return wanted > cap ? cap : wanted;
    }

    /// <summary>
    ///     Date that the API will really set for an extension: capped since creation if <paramref name="maxDays" /> is
    ///     given (self-service), otherwise the full extension (admin). Null: the cap is already reached. Only source of the screens and of MCP.
    /// </summary>
    public static DateTimeOffset? Promised(DateTimeOffset now, DateTimeOffset expiresAt, int extensionDays, DateTimeOffset createdAt, int? maxDays) =>
        maxDays is { } max ? ExtendedWithinCap(now, expiresAt, extensionDays, createdAt, max) : Extended(now, expiresAt, extensionDays);

    /// <summary>True if the cap shortens the requested extension (or prevents it): the screen says "cap of N days since creation".</summary>
    public static bool CapBites(DateTimeOffset now, DateTimeOffset expiresAt, int extensionDays, DateTimeOffset createdAt, int? maxDays) =>
        maxDays is not null && Promised(now, expiresAt, extensionDays, createdAt, maxDays) != Extended(now, expiresAt, extensionDays);

    /// <summary>
    ///     Durations offered by "Extend": +1 d, +3 d, +7 d, then the configured duration, without ever exceeding it. Each choice
    ///     counts as one extension, as before.
    /// </summary>
    public static IReadOnlyList<int> ExtensionChoices(int extensionDays) =>
        extensionDays < 1 ? [] : [.. _ShortExtensions.Where(days => days < extensionDays), extensionDays];

    /// <summary>Duration requested for an extension: the configured one if nothing is chosen; null if it is not offered.</summary>
    public static int? ExtensionDays(int? requested, int extensionDays) =>
        requested is not { } days ? extensionDays : ExtensionChoices(extensionDays).Contains(days) ? days : null;

    private static readonly int[] _ShortExtensions = [1, 3, 7];

    /// <summary>
    ///     Refusal with its reason for a self-service extension, otherwise null. An admin extends beyond the maximum (they are one of the administrators); an
    ///     environment being deleted cannot be extended.
    /// </summary>
    public static string? CheckExtension(LaboState state, int extensions, int maxExtensions, bool admin)
    {
        if (state == LaboState.Deleting)
            return Messages.Error_Labo_Busy;
        return admin || extensions < maxExtensions
            ? null
            : string.Format(CultureInfo.CurrentCulture, Messages.Labo_Error_ExtensionsUsed, maxExtensions);
    }

    /// <summary>
    ///     Is a sent reminder settled (to be marked as sent)? Yes if it is delivered by at least one channel, or if a new attempt would change
    ///     nothing (no known email address, channels not configured). No if a configured channel is down (mail server, Teams): the
    ///     reminder is retried later instead of being lost.
    /// </summary>
    /// <param name="mail">Result of the mail to the owner.</param>
    /// <param name="ownerAddressKnown">The owner has a valid email address.</param>
    /// <param name="teams">Result of the Teams message, null if it is not requested.</param>
    public static bool ReminderSettled(NotificationStatus mail, bool ownerAddressKnown, NotificationStatus? teams)
    {
        if (mail == NotificationStatus.Sent || teams == NotificationStatus.Sent)
            return true;
        return !((mail == NotificationStatus.Failed && ownerAddressKnown) || teams == NotificationStatus.Failed);
    }

    /// <summary>
    ///     Reminder due now, the most advanced first (day before deletion, expiry, then approaching expiry); each one a
    ///     single time. The approach reminder is not sent to an environment created for fewer days than the reminder delay, and the one of
    ///     the day before only exists with a grace period of at least 2 days (otherwise the expiry mail already announces the deletion).
    /// </summary>
    public static LaboReminder Due(DateTimeOffset now, LaboSettingsDto settings, LaboReminderState env)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(env);
        if (env.State is not (LaboState.Ready or LaboState.Expired or LaboState.Failed))
            return LaboReminder.None;

        // A failed environment never becomes "expired": past its date, its owner is told of the deletion in the same way.
        if (env.State == LaboState.Failed && now < env.ExpiresAt)
            return LaboReminder.None;

        if (env.State != LaboState.Ready)
        {
            // Without a notice of expiry, nothing is about to be deleted: it leaves first.
            if (env.ExpiredNoticeAt is null)
                return env.DeletionNoticeAt is null ? LaboReminder.Expired : LaboReminder.None;
            var deleteAt = DeleteAt(env.ExpiresAt, env.ExpiredNoticeAt, settings.GraceDays);
            if (settings.GraceDays >= 2 && env.DeletionNoticeAt is null && now >= deleteAt.AddDays(-1) && now < deleteAt)
                return LaboReminder.BeforeDeletion;
            return LaboReminder.None;
        }

        var remindAt = env.ExpiresAt.AddDays(-settings.ReminderDays);
        return settings.ReminderDays > 0 && env.ReminderSentAt is null && now >= remindAt && now < env.ExpiresAt && remindAt > env.CreatedAt
            ? LaboReminder.BeforeExpiry
            : LaboReminder.None;
    }
}
