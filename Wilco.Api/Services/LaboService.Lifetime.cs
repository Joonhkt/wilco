using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Lab: lifetime. Self-service extensions (a configured duration, a configured number of times, from the current expiry),
///     then a request to the administrators (email to the mail recipients, Odoo ticket, Teams), granted or refused by an admin; email reminders.
/// </summary>
internal sealed partial class LaboService
{
    public async Task<LaboEnvironmentDto> ExtendAsync(string id, int? days, AppUser user, EffectiveAccessDto access, CancellationToken ct, bool selfService = false)
    {
        var (env, vms, datacenter) = await LoadOwnedAsync(id, user, access, ct);
        var settings = await GetSettingsAsync(ct);
        if (LaboLifetime.ExtensionDays(days, settings.ExtensionDays) is not { } extensionDays)
            throw ApiException.Validation(F(Messages.Error_Labo_ExtensionDays,
                string.Join(", ", LaboLifetime.ExtensionChoices(settings.ExtensionDays))));
        // AI call (MCP): always the announced self-service, even with an admin token (without a limit, extensions would be unlimited).
        var admin = !selfService && IsAdmin(access);
        if (LaboLifetime.CheckExtension(env.State, env.Extensions, settings.MaxExtensions, admin) is { } refusal)
        {
            await AuditEnvironmentAsync(user, datacenter, env, AuditDetail.Of(nameof(Messages.AuditText_Labo_ExtensionRefused), refusal), success: false, action: AuditActions.LaboExtension);
            throw ApiException.InvalidState(refusal);
        }

        var expires = LaboLifetime.Extended(time.GetUtcNow(), env.ExpiresAt, extensionDays);
        // Never beyond the maximum duration of the profile (counted from creation), admin included, unless the "admin without cap" setting.
        if ((!admin || !appSettings.GetBoolean(Entities.Settings.LaboSettings.AdminExtensionUncapped)) && LaboRules.EffectiveQuota(await GetQuotasAsync(ct), LaboRoles(access)) is { } quota)
        {
            if (LaboLifetime.ExtendedWithinCap(time.GetUtcNow(), env.ExpiresAt, extensionDays, env.CreatedAt, quota.MaxDays) is not { } capped)
            {
                var atCap = F(Messages.Labo_Error_MaxDaysReached, quota.MaxDays);
                await AuditEnvironmentAsync(user, datacenter, env, AuditDetail.Of(nameof(Messages.AuditText_Labo_ExtensionRefused), atCap), success: false,
                    action: AuditActions.LaboExtension);
                throw ApiException.InvalidState(atCap);
            }

            extensionDays = Math.Max(1, (int)Math.Ceiling((capped - (env.ExpiresAt > time.GetUtcNow() ? env.ExpiresAt : time.GetUtcNow())).TotalDays));
            expires = capped;
        }
        // Conditional update: two simultaneous clicks do not count two extensions.
        if (!await ApplyExtensionAsync(env, expires, ct))
        {
            await AuditEnvironmentAsync(user, datacenter, env, AuditDetail.Of(nameof(Messages.AuditText_Labo_ExtensionChanged)),
                success: false, action: AuditActions.LaboExtension);
            throw ApiException.InvalidState(Messages.Error_Labo_Busy);
        }

        var notesLocked = await RefreshNotesAsync(env, vms, datacenter, expires, settings, user, ct);
        var over = env.Extensions >= settings.MaxExtensions;
        await AuditEnvironmentAsync(user, datacenter, env,
            AuditDetail.Of(nameof(Messages.AuditText_Labo_Extended), extensionDays, expires.ToLocalTime().ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
                env.Extensions + 1, settings.MaxExtensions, over ? AuditDetail.Of(nameof(Messages.AuditText_Labo_ExtendedOver)) : ""),
            action: AuditActions.LaboExtension);
        // Extension recorded, but datacenter not armed: the VM notes could not be written, the person must know it.
        return await GetEnvironmentAsync(id, user, access, ct) with { Warning = notesLocked ? Messages.Labo_Warning_ExtendedNotesNotWritten : null };
    }

    /// <summary>True when the maximum duration of the profile (from creation) leaves no more extension, like the check in <see cref="ExtendAsync"
    /// />.</summary>
    private async Task<bool> CapReachedAsync(LaboEnvironmentRow env, EffectiveAccessDto access, CancellationToken ct) =>
        (!IsAdmin(access) || !appSettings.GetBoolean(Entities.Settings.LaboSettings.AdminExtensionUncapped))
        && LaboRules.EffectiveQuota(await GetQuotasAsync(ct), LaboRoles(access)) is { } quota
        && LaboLifetime.ExtendedWithinCap(time.GetUtcNow(), env.ExpiresAt, 1, env.CreatedAt, quota.MaxDays) is null;

    public async Task<LaboExtensionRequestDto> RequestExtensionAsync(string id, LaboExtensionRequestCreate request, AppUser user, EffectiveAccessDto access,
        CancellationToken ct)
    {
        if (LaboValidator.ExtensionReason(request.Reason) is { } error)
            throw ApiException.Validation(error);
        var (env, vms, datacenter) = await LoadOwnedAsync(id, user, access, ct);
        var settings = await GetSettingsAsync(ct);
        var left = LaboLifetime.ExtensionsLeft(env.Extensions, settings.MaxExtensions);
        var refusal = env.State == LaboState.Deleting
            ? Messages.Error_Labo_Busy
            : !LaboLifetime.CanAskIt(left, await CapReachedAsync(env, access, ct))
                ? F(Messages.Labo_Error_ExtensionsLeft, left)
                : null;
        if (refusal is not null)
        {
            await AuditEnvironmentAsync(user, datacenter, env, AuditDetail.Of(nameof(Messages.AuditText_Labo_ItRequestRefused), refusal), success: false,
                action: AuditActions.LaboExtension);
            throw ApiException.InvalidState(refusal);
        }

        var reason = request.Reason.Trim();
        var requester = string.IsNullOrWhiteSpace(access.DisplayName) ? user.Email : access.DisplayName;
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = new LaboExtensionRequestRow
        {
            EnvironmentId = env.Id, EnvironmentName = env.Name, OwnerId = env.OwnerId, OwnerName = env.OwnerName, RequesterId = user.Id,
            RequesterName = requester, RequesterEmail = await OwnerEmailAsync(db, user, ct), Reason = reason, State = LaboExtensionState.Pending,
            CreatedAt = time.GetUtcNow()
        };
        db.LaboExtensionRequests.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            await AuditEnvironmentAsync(user, datacenter, env, AuditDetail.Of(nameof(Messages.AuditText_Labo_ItRequestRefused), AuditDetail.Of(nameof(Messages.Labo_Error_RequestPending))),
                success: false, action: AuditActions.LaboExtension);
            throw ApiException.Conflict(Messages.Labo_Error_RequestPending);
        }

        // Email to the mail recipients, Odoo ticket and Teams, depending on the configured integrations; never an exception for a channel that is down.
        // Written in each recipient's language.
        var deleteAt = LaboLifetime.DeleteAt(env.ExpiresAt, settings.GraceDays);
        string Subject() => F(Messages.Labo_Mail_Request_Subject, env.Name, env.OwnerName);
        NotificationText Compose() => new(Subject(), string.Join("\n\n",
            F(Messages.Labo_Mail_Request_Body, requester, env.Name, env.ModelName, vms.Count, env.MemoryMb / 1024.0),
            F(Messages.Labo_Mail_Request_Dates, env.ExpiresAt.ToLocalTime(), deleteAt.ToLocalTime(), env.Extensions),
            F(Messages.Labo_Mail_Request_Reason, reason),
            Messages.Labo_Mail_Request_Action));
        // Systems of the "Extension request" row of Settings › Notifications; unticked: the request stays in wilco only.
        var targets = await events.ChosenAsync(NotificationCatalog.LaboExtension, ct);
        var report = await notifications.NotifyItAsync(Compose, new NotificationPerson(requester, row.RequesterEmail), createTicket: true, Link(env.Id), user,
            targets);
        // Outgoing webhooks of the same row: the subject of the request, its link.
        await events.RaiseWebhooksAsync(new NotificationOccurrence(NotificationCatalog.LaboExtension, datacenter.Name, env.Id, null, new LocalText(Subject),
            Link(env.Id).Url));
        if (report.Ticket is { } ticket)
        {
            row.TicketReference = ticket.Reference;
            row.TicketUrl = ticket.ReferenceUrl;
            await db.SaveChangesAsync(CancellationToken.None);
        }

        await AuditEnvironmentAsync(user, datacenter, env,
            AuditDetail.Of(nameof(Messages.AuditText_Labo_ItRequest), reason, string.Join(", ", report.Results.Select(r => $"{r.Channel}={r.Status}")))
            + (row.TicketReference is { } reference ? AuditDetail.Of(nameof(Messages.Words_Semicolon)) + AuditDetail.Of(nameof(Messages.AuditText_Labo_ItTicket), reference) : null),
            action: AuditActions.LaboExtension);
        return ToDto(row, env, settings);
    }

    public async Task<IReadOnlyList<LaboExtensionRequestDto>> GetExtensionRequestsAsync(bool pendingOnly, CancellationToken ct)
    {
        var settings = await GetSettingsAsync(ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        // All the pending ones (oldest first), then the last decisions, up to the configured number (Settings).
        var rows = await db.LaboExtensionRequests.AsNoTracking().Where(r => r.State == LaboExtensionState.Pending).OrderBy(r => r.CreatedAt)
            .ToListAsync(ct);
        if (!pendingOnly)
        {
            var decided = (int)Math.Max(1, appSettings.GetInteger(Entities.Settings.LaboSettings.DecidedRequests));
            rows.AddRange(await db.LaboExtensionRequests.AsNoTracking().Where(r => r.State != LaboExtensionState.Pending)
                .OrderByDescending(r => r.DecidedAt ?? r.CreatedAt).Take(decided).ToListAsync(ct));
        }

        var ids = rows.Select(r => r.EnvironmentId).Distinct().ToList();
        var envs = await db.LaboEnvironments.AsNoTracking().Where(e => ids.Contains(e.Id)).ToDictionaryAsync(e => e.Id, ct);
        return rows.Select(r => ToDto(r, envs.GetValueOrDefault(r.EnvironmentId), settings)).ToList();
    }

    public async Task<int> CountPendingRequestsAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.LaboExtensionRequests.CountAsync(r => r.State == LaboExtensionState.Pending, ct);
    }

    public async Task<LaboExtensionRequestDto> DecideExtensionAsync(long id, bool grant, LaboExtensionDecision decision, AppUser user, CancellationToken ct)
    {
        if (LaboValidator.ExtensionResponse(decision.Response, refusal: !grant) is { } error)
            throw ApiException.Validation(error);
        var settings = await GetSettingsAsync(ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.LaboExtensionRequests.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct)
                  ?? throw ApiException.NotFound(Messages.Labo_Error_RequestNotFound);
        if (row.State != LaboExtensionState.Pending)
            throw await RefuseDecisionAsync(row, grant, Messages.Labo_Error_RequestDecided, user);
        // Admin setting: by default, one does not grant one's own request; refusing it remains allowed.
        if (grant && row.RequesterId == user.Id && !appSettings.GetBoolean(Entities.Settings.LaboSettings.SelfGrantExtension))
            throw await RefuseDecisionAsync(row, grant, Messages.Labo_Error_SelfGrant, user);
        var env = await db.LaboEnvironments.AsNoTracking().FirstOrDefaultAsync(e => e.Id == row.EnvironmentId, ct);
        if (grant && env is null)
            throw await RefuseDecisionAsync(row, grant, Messages.Labo_Error_RequestGone, user);

        // Decision recorded only if the request is still pending: two admins at the same moment (grant and refuse) never
        // both decide.
        var response = TextRules.NullIfBlank(decision.Response);
        var state = grant ? LaboExtensionState.Granted : LaboExtensionState.Refused;
        var decidedAt = time.GetUtcNow();
        var decided = await db.LaboExtensionRequests.Where(r => r.Id == id && r.State == LaboExtensionState.Pending).ExecuteUpdateAsync(set => set
            .SetProperty(r => r.State, state)
            .SetProperty(r => r.Response, response)
            .SetProperty(r => r.DecidedAt, (DateTimeOffset?)decidedAt)
            .SetProperty(r => r.DecidedBy, user.Email), ct);
        if (decided == 0)
            throw await RefuseDecisionAsync(row, grant, Messages.Labo_Error_RequestDecided, user);

        DateTimeOffset? expires = null;
        if (grant)
        {
            expires = LaboLifetime.Extended(time.GetUtcNow(), env!.ExpiresAt, settings.ExtensionDays);
            if (!await ApplyExtensionAsync(env, expires.Value, CancellationToken.None))
            {
                // Environment changed in the meantime: the request goes back to pending, nothing is granted.
                await db.LaboExtensionRequests.Where(r => r.Id == id).ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.State, LaboExtensionState.Pending)
                    .SetProperty(r => r.Response, (string?)null)
                    .SetProperty(r => r.DecidedAt, (DateTimeOffset?)null)
                    .SetProperty(r => r.DecidedBy, (string?)null), CancellationToken.None);
                throw await RefuseDecisionAsync(row, grant, Messages.Error_Labo_Busy, user);
            }

            var granted = await db.LaboVms.AsNoTracking().Where(v => v.EnvironmentId == env.Id).ToListAsync(CancellationToken.None);
            // Decision and extension written: the rest (VM notes, email, audit) no longer depends on the HTTP request nor on a datacenter
            // removed since; otherwise a granted extension would remain without an audit trace or an email to the requester.
            try
            {
                await RefreshNotesAsync(env, granted, await inventory.GetDatacenterAsync(env.DatacenterId, CancellationToken.None), expires.Value, settings, user,
                    CancellationToken.None);
            }
            catch (ApiException ex)
            {
                logger.LogWarning("Labo : notes des VM de {Environment} pas mises à jour après la prolongation : {Message}", env.Name, ex.Message);
            }
        }

        row.State = state;
        row.Response = response;
        row.DecidedAt = decidedAt;
        row.DecidedBy = user.Email;

        var after = env is null ? null : await db.LaboEnvironments.AsNoTracking().FirstOrDefaultAsync(e => e.Id == env.Id, CancellationToken.None);
        if (after is null && !grant)
        {
            // Environment deleted in the meantime (refusal only): the requester is notified anyway, without dates.
            await notifications.SendToUserAsync(row.RequesterEmail, () => new NotificationText(F(Messages.Labo_Mail_Refused_Subject, row.EnvironmentName),
                Paragraphs(F(Messages.Labo_Mail_Refused_Gone_Body, row.EnvironmentName, user.Email), response)), null, user, personId: row.RequesterId);
        }
        else if (after is not null)
        {
            // The requester is notified by email (without a known address: recorded as failed in the notification log).
            var deleteAt = LaboLifetime.DeleteAt(after.ExpiresAt, settings.GraceDays);
            await notifications.SendToUserAsync(row.RequesterEmail ?? after.OwnerEmail, () => new NotificationText(
                F(grant ? Messages.Labo_Mail_Granted_Subject : Messages.Labo_Mail_Refused_Subject, after.Name),
                Paragraphs(F(grant ? Messages.Labo_Mail_Granted_Body : Messages.Labo_Mail_Refused_Body, after.Name, user.Email, after.ExpiresAt.ToLocalTime(),
                    deleteAt.ToLocalTime()), response)), Link(after.Id), user, personId: row.RequesterId);
        }

        await audit.LogAsync(user, AuditActions.LaboExtension, AuditEntityTypes.LaboEnvironment, row.EnvironmentId, new AuditContext
        {
            EntityName = $"{row.EnvironmentName} ({row.OwnerName})",
            Detail = grant
                ? response is null
                    ? AuditDetail.Of(nameof(Messages.AuditText_Labo_ExtGranted), expires!.Value.ToLocalTime().ToString("dd/MM/yyyy", CultureInfo.InvariantCulture))
                    : AuditDetail.Of(nameof(Messages.AuditText_Labo_ExtGrantedWith), expires!.Value.ToLocalTime().ToString("dd/MM/yyyy", CultureInfo.InvariantCulture), response)
                : AuditDetail.Of(nameof(Messages.AuditText_Labo_ExtRefused), response)
        });
        return ToDto(row, after, settings);
    }

    /// <summary>Decision impossible (request already processed, environment deleted, extended in the meantime): traced as a failure, then refused
    /// (409).</summary>
    private async Task<ApiException> RefuseDecisionAsync(LaboExtensionRequestRow row, bool grant, string reason, AppUser user)
    {
        await audit.LogAsync(user, AuditActions.LaboExtension, AuditEntityTypes.LaboEnvironment, row.EnvironmentId, new AuditContext
        {
            EntityName = $"{row.EnvironmentName} ({row.OwnerName})", Success = false,
            Detail = AuditDetail.Of(grant ? nameof(Messages.AuditText_Labo_ExtNotGranted) : nameof(Messages.AuditText_Labo_ExtNotRefused), reason)
        });
        return ApiException.InvalidState(reason);
    }

    /// <summary>
    ///     At scheduler startup: notes written before a date fix are never rewritten by an extension;
    ///     each active environment (ready or expired) therefore puts the sentence of its VMs back to its real dates. Nothing is written if the
    ///     sentence is already
    ///     right; the write goes through the usual path (scheduler arming, veto).
    /// </summary>
    public async Task RefreshNotesAtStartAsync(CancellationToken ct)
    {
        var settings = await GetSettingsAsync(ct);
        if (settings.DatacenterId is null)
            return;
        await using var db = await contexts.CreateDbContextAsync(ct);
        var envs = await db.LaboEnvironments.AsNoTracking().Where(e => e.State == LaboState.Ready || e.State == LaboState.Expired).ToListAsync(ct);
        if (envs.Count == 0)
            return;
        var vms = await db.LaboVms.AsNoTracking().ToListAsync(ct);
        var sites = await SitesAsync(envs.Select(e => e.DatacenterId), ct);
        foreach (var env in envs)
        {
            if (sites[env.DatacenterId] is not { Datacenter: { } datacenter })
                continue;
            // The re-reading takes a long time (one VM after another): the first pass may have expired the environment in the meantime; the note is then only
            // written if the environment has stayed as read.
            var read = (env.State, env.ExpiresAt);
            async Task<bool> UnchangedAsync(CancellationToken token)
            {
                await using var fresh = await contexts.CreateDbContextAsync(token);
                return await fresh.LaboEnvironments.AsNoTracking().AnyAsync(e => e.Id == env.Id && e.State == read.State && e.ExpiresAt == read.ExpiresAt, token);
            }

            var envVms = vms.Where(v => v.EnvironmentId == env.Id).ToList();
            using var pass = arming.EnterJob(await OpenPassAsync(env, envVms, datacenter, ct));
            OperationScope.Direct = new DirectNumbers();
            await RefreshNotesAsync(env, envVms, datacenter, env.ExpiresAt, settings, SchedulerUser, ct, env.State == LaboState.Expired, UnchangedAsync);
        }
    }

    /// <summary>
    ///     Note of each VM (Proxmox description): the sentence "Expire le …, supprimé automatiquement le …" follows the new expiry.
    ///     Best effort: an unreachable VM does not make the extension fail (already recorded), the log says so. True if a write was
    ///     refused because the datacenter is not armed (the caller warns the person).
    /// </summary>
    private async Task<bool> RefreshNotesAsync(LaboEnvironmentRow env, IReadOnlyList<LaboVmRow> vms, DatacenterRecord datacenter, DateTimeOffset expires,
        LaboSettingsDto settings, AppUser user, CancellationToken ct, bool expired = false,
        Func<CancellationToken, Task<bool>>? unchanged = null)
    {
        var locked = false;
        foreach (var vm in vms)
        {
            try
            {
                var context = await inventory.FindGuestAsync(datacenter.Id, vm.VmId, ct);
                // Number taken by another VM since: its note is not ours.
                if (!string.Equals(context.Guest.Name, vm.Name, StringComparison.Ordinal))
                    continue;
                var raw = PveJson.TextMap(await clients.CreateReader(datacenter).GetAsync<JsonElement>($"{context.Path}/config", ct: ct));
                if (!raw.TryGetValue("description", out var note) || LaboLifetime.NoteWithDates(note, expires, settings.GraceDays, expired) is not { } updated)
                    continue;
                if (unchanged is not null && !await unchanged(ct))
                    break;
                await guests.ConfigureAsync(datacenter.Id, vm.VmId, new Dictionary<string, string?> { ["description"] = updated }, AuditActions.LaboConfigure,
                    $"labo {env.Name} : note, nouvelle expiration {expires.ToLocalTime():dd/MM/yyyy}", user, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                locked |= ex is ApiException { Code: ApiErrorCodes.DatacenterLocked };
                logger.LogWarning(ex, "Labo {Environment} : note de la VM {VmId} non mise à jour après la prolongation", env.Name, vm.VmId);
            }
        }

        return locked;
    }

    /// <summary>
    ///     One more extension: new expiry, counter, reminders reset, expired environment usable again. False if
    ///     the environment changed in the meantime (another extension at the same moment): nothing is written.
    /// </summary>
    private async Task<bool> ApplyExtensionAsync(LaboEnvironmentRow env, DateTimeOffset expires, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var updated = await db.LaboEnvironments
            .Where(e => e.Id == env.Id && e.Extensions == env.Extensions && e.ExpiresAt == env.ExpiresAt && e.State != LaboState.Deleting)
            .ExecuteUpdateAsync(set => set
                .SetProperty(e => e.ExpiresAt, expires)
                .SetProperty(e => e.Extensions, e => e.Extensions + 1)
                .SetProperty(e => e.State, e => e.State == LaboState.Expired ? LaboState.Ready : e.State)
                .SetProperty(e => e.ReminderSentAt, (DateTimeOffset?)null)
                .SetProperty(e => e.ExpiredNoticeAt, (DateTimeOffset?)null)
                .SetProperty(e => e.DeletionNoticeAt, (DateTimeOffset?)null), ct);
        return updated == 1;
    }

    /// <summary>
    ///     Reminders due (expiry approaching, expiry, day before deletion): email to the owner, and Teams message if the setting
    ///     asks for it; each only once (timestamp in the database, reset by an extension).
    /// </summary>
    private async Task SendRemindersAsync(DateTimeOffset now, LaboSettingsDto settings, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var envs = await db.LaboEnvironments.AsNoTracking().Where(e => e.State == LaboState.Ready || e.State == LaboState.Expired || e.State == LaboState.Failed)
            .ToListAsync(ct);
        var retry = TimeSpan.FromMinutes(Math.Max(1, appSettings.GetInteger(Entities.Settings.LaboSettings.ReminderRetryMinutes)));
        foreach (var env in envs)
        {
            var due = LaboLifetime.Due(now, settings,
                new LaboReminderState(env.State, env.CreatedAt, env.ExpiresAt, env.ReminderSentAt, env.ExpiredNoticeAt, env.DeletionNoticeAt));
            if (due == LaboReminder.None)
            {
                _ReminderRetries.TryRemove(env.Id, out _);
                continue;
            }

            // Reminder not delivered in the previous pass (channel down): retried after the configured delay, not on every pass.
            if (_ReminderRetries.TryGetValue(env.Id, out var failedAt) && now - failedAt < retry)
                continue;

            try
            {
                // Written in the owner's language for the email, in the default language for Teams.
                NotificationText Compose()
                {
                    var (subject, body) = Reminder(due, env, settings, time.GetUtcNow());
                    return new NotificationText(subject, body);
                }

                var mail = await notifications.SendToUserAsync(env.OwnerEmail, Compose, Link(env.Id), SchedulerUser, personId: env.OwnerId);
                var teams = settings.ReminderTeams ? await notifications.NotifyTeamsAsync(Compose, Link(env.Id), SchedulerUser) : null;
                if (!LaboLifetime.ReminderSettled(mail.Status, IntegrationValidator.Email(env.OwnerEmail) is null, teams?.Status))
                {
                    _ReminderRetries[env.Id] = now;
                    logger.LogWarning("Rappel du labo pour {Environment} ({Owner}) non remis ({Mail}{Teams}) : nouvel essai dans {Retry} min", env.Name,
                        env.OwnerName, mail.Error ?? mail.Status.ToString(), teams is null ? "" : $", Teams : {teams.Error ?? teams.Status.ToString()}",
                        retry.TotalMinutes);
                    continue;
                }

                _ReminderRetries.TryRemove(env.Id, out _);
                var at = time.GetUtcNow();
                await UpdateEnvironmentAsync(env.Id, e =>
                {
                    // Extended while the reminder was leaving: those of the new expiry are still to be sent.
                    if (e.ExpiresAt != env.ExpiresAt)
                        return;
                    // A more advanced reminder also counts for the previous ones (scheduler stopped for several days, for example).
                    e.ReminderSentAt ??= at;
                    if (due is LaboReminder.Expired or LaboReminder.BeforeDeletion)
                        e.ExpiredNoticeAt ??= at;
                    if (due == LaboReminder.BeforeDeletion)
                        e.DeletionNoticeAt ??= at;
                }, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Rappel du labo pour {Environment} ({Owner}) non envoyé : {Message}", env.Name, env.OwnerName, ex.Message);
            }
        }
    }

    /// <summary>Undelivered reminders (channel down), per environment: time of the attempt, to retry only after the configured delay.</summary>
    private readonly ConcurrentDictionary<string, DateTimeOffset> _ReminderRetries = new(StringComparer.Ordinal);

    internal static (string Subject, string Body) Reminder(LaboReminder due, LaboEnvironmentRow env, LaboSettingsDto settings, DateTimeOffset? now = null)
    {
        // Once expired, the date given is the one kept: the days of grace start at the notice of expiry, this one if it is the first.
        var deleteAt = LaboLifetime.DeleteAt(env.ExpiresAt, due == LaboReminder.BeforeExpiry ? null : env.ExpiredNoticeAt ?? now, settings.GraceDays).ToLocalTime();
        var left = LaboLifetime.ExtensionsLeft(env.Extensions, settings.MaxExtensions);
        var hint = left > 0 ? F(Words.Of(left, Messages.Labo_Mail_Hint_Extend_One, Messages.Labo_Mail_Hint_Extend_Many), left, settings.ExtensionDays) : Messages.Labo_Mail_Hint_Request;
        return due switch
        {
            LaboReminder.BeforeExpiry => (F(Messages.Labo_Mail_BeforeExpiry_Subject, env.Name, env.ExpiresAt.ToLocalTime()),
                string.Join("\n\n", F(Messages.Labo_Mail_BeforeExpiry_Body, env.Name, env.ModelName, env.ExpiresAt.ToLocalTime(), deleteAt), hint)),
            LaboReminder.Expired => (F(Messages.Labo_Mail_Expired_Subject, env.Name),
                string.Join("\n\n", F(env.State == LaboState.Failed ? Messages.Labo_Mail_Expired_FailedBody : Messages.Labo_Mail_Expired_Body, env.Name, env.ModelName, deleteAt), hint)),
            _ => (F(Messages.Labo_Mail_BeforeDeletion_Subject, env.Name),
                string.Join("\n\n", F(Messages.Labo_Mail_BeforeDeletion_Body, env.Name, env.ModelName, deleteAt), hint))
        };
    }

    /// <summary>Last extension request of each environment (pending, otherwise the most recent decision).</summary>
    private static async Task<Dictionary<string, LaboExtensionRequestDto>> LastRequestsAsync(WilcoDbContext db, IReadOnlyList<string> environmentIds,
        CancellationToken ct)
    {
        if (environmentIds.Count == 0)
            return [];
        var rows = await db.LaboExtensionRequests.AsNoTracking().Where(r => environmentIds.Contains(r.EnvironmentId)).ToListAsync(ct);
        return rows.GroupBy(r => r.EnvironmentId)
            .ToDictionary(g => g.Key, g => ToDto(g.OrderBy(r => r.State == LaboExtensionState.Pending ? 0 : 1).ThenByDescending(r => r.CreatedAt).First(), null, null));
    }

    private static LaboExtensionRequestDto ToDto(LaboExtensionRequestRow row, LaboEnvironmentRow? env, LaboSettingsDto? settings) => new()
    {
        Id = row.Id,
        EnvironmentId = row.EnvironmentId,
        EnvironmentName = row.EnvironmentName,
        OwnerName = row.OwnerName,
        RequesterId = row.RequesterId,
        RequesterName = row.RequesterName,
        RequesterHasMail = IntegrationValidator.Email(row.RequesterEmail) is null,
        Reason = row.Reason,
        State = row.State,
        Response = row.Response,
        CreatedAt = row.CreatedAt,
        DecidedAt = row.DecidedAt,
        DecidedBy = row.DecidedBy,
        TicketReference = row.TicketReference,
        TicketUrl = row.TicketUrl,
        EnvironmentExists = env is not null || settings is null,
        ExpiresAt = env?.ExpiresAt,
        DeleteAt = env is null || settings is null ? null : LaboLifetime.DeleteAt(env.ExpiresAt, settings.GraceDays),
        Extensions = env?.Extensions ?? 0,
        ExtensionDays = settings?.ExtensionDays ?? 0,
        ReminderDays = settings?.ReminderDays ?? 0
    };

    private static NotificationLink Link(string environmentId) =>
        new(AuditEntityTypes.LaboEnvironment, environmentId, $"/lab/environments/{environmentId}");

    /// <summary>Text of a decision: the main paragraph, then the administrators' answer if there is one.</summary>
    private static string Paragraphs(string main, string? response) =>
        response is null ? main : string.Join("\n\n", main, F(Messages.Labo_Mail_Response, response));
}
