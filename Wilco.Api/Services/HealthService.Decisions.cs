using System.Globalization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Ignored alerts: a remembered decision (reason, duration, scope) removes an alert from the counters without deleting it, since each
///     check recomputes it. Decisions are applied at reading time (<see cref="HealthAlertRules.Apply" />); those that come to
///     an end (deadline, worsening) are terminated and traced at reading time or at the end of a check, only once.
/// </summary>
internal sealed partial class HealthService : IDisposable
{
    public async Task<IReadOnlyList<HealthDecisionDto>> GetDecisionsAsync(AppUser user, CancellationToken ct)
    {
        await InitializeAsync(ct);
        await ReconcileDecisionsAsync(ct);
        var visible = (await VisibleTargetsAsync(user, ct)).Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        // Same hidden checks as the items (State of wilco, Health column unticked): the title of a decision says the e-mail of a
        // person who left or the name of a connector.
        var hidden = await HiddenChecksAsync(user, ct);
        return (await decisions.GetRecentAsync((int)settings.GetInteger(HealthSettings.IgnoreHistory), ct))
            // "Everywhere" only to whoever sees at least one whole block (whole datacenter, PBS on "all"): never to an account restricted to a VM.
            .Where(d => d.Scope == HealthIgnoreScope.Check ? visible.Count > 0 : d.SectionId is { } id && visible.Contains(id))
            .Where(d => !hidden.Contains(d.Check))
            .Select(d => HealthAlertRules.SeenBy(d, SeesEverything()))
            .ToList();
    }

    public Task<HealthDecisionDto> IgnoreAsync(AppUser user, HealthIgnoreRequest request, bool everywhereAllowed, CancellationToken ct) =>
        IgnoreCoreAsync(user, request, everywhereAllowed, null, ct);

    public Task<HealthDecisionDto> PauseAsync(AppUser user, string key, TimeSpan duration, CancellationToken ct) =>
        IgnoreCoreAsync(user, new HealthIgnoreRequest { Key = key, Scope = HealthIgnoreScope.Alert, Reason = HealthIgnoreReason.Planned, Comment = Messages.Sante_Fix_Entry_Pause_Comment },
            false, duration, ct);

    /// <summary>"Ignore"; <paramref name="pause" />: duration of the pause in hours, without going through the durations offered by the dialog.</summary>
    private async Task<HealthDecisionDto> IgnoreCoreAsync(AppUser user, HealthIgnoreRequest request, bool everywhereAllowed, TimeSpan? pause, CancellationToken ct)
    {
        await InitializeAsync(ct);
        if (pause is null && HealthDecisionValidator.Validate(request, HealthSettings.IgnoreDurations(settings.GetInteger)) is { } error)
            throw ApiException.Validation(error);
        if (request.Scope == HealthIgnoreScope.Check && !everywhereAllowed)
            throw ApiException.Forbidden(Messages.HealthDecision_Error_CheckScope);

        var targets = await VisibleTargetsAsync(user, ct);
        var sections = CurrentSections();
        var found = targets.Where(t => sections.ContainsKey(t.Id))
            .SelectMany(t => sections[t.Id].Findings.Select(f => (Target: t, Finding: f)))
            .FirstOrDefault(x => string.Equals(x.Finding.Key, request.Key, StringComparison.Ordinal));
        if (found.Finding is not { Check: { } check } finding)
            throw ApiException.NotFound(Messages.HealthDecision_Error_NotFound);
        if (request.Scope == HealthIgnoreScope.Alert)
            EnsureMayDecide(found.Target);

        var now = Now();
        var everywhere = request.Scope == HealthIgnoreScope.Check;
        var decision = await DecideOnceAsync(open => open.Any(d => d.Scope == request.Scope && (request.Scope == HealthIgnoreScope.Check
            ? string.Equals(d.Check, check, StringComparison.Ordinal)
            : string.Equals(d.Key, finding.Key, StringComparison.Ordinal))), new HealthDecisionDto
        {
            Scope = request.Scope,
            Check = check,
            Key = everywhere ? null : finding.Key,
            SectionId = everywhere ? null : found.Target.Id,
            SectionName = everywhere ? null : found.Target.Name,
            Category = finding.Category,
            Title = finding.Title,
            // Everywhere: the highest current severity among the alerts of this type, otherwise the decision would be lifted at once.
            Severity = everywhere
                ? sections.Values.SelectMany(s => s.Findings).Where(f => f.Check == check).Max(f => f.Severity)
                : finding.Severity,
            Items = everywhere ? [] : finding.Items.Select(i => i.Label).Distinct(StringComparer.Ordinal).ToList(),
            Reason = request.Reason,
            Comment = TextRules.NullIfBlank(request.Comment),
            CreatedBy = user.Email,
            CreatedAt = now,
            // "Fixed": without a duration, the next check of its block closes it.
            ExpiresAt = pause is { } span ? now.Add(span)
                : request.Reason == HealthIgnoreReason.Resolved ? null
                : HealthAlertRules.ExpiresAt(now, request.Days)
        }, ct);
        // "Fixed": its block is checked again at once (in the background), without waiting for the scheduled check.
        if (decision.Reason == HealthIgnoreReason.Resolved)
            RefreshAfterChange(found.Target.Id);

        var details = AuditDetail.Of(nameof(Messages.HealthDecision_Audit_Ignore), ScopeLabel(decision.Scope),
            HealthAlertRules.ReasonLabel(decision.Reason), HealthAlertRules.DecisionUntil(decision), HealthAlertRules.SeverityLabel(decision.Severity));
        if (decision.Comment is { } comment)
            details += AuditDetail.Of(nameof(Messages.HealthDecision_Audit_Comment), comment);
        await audit.LogAsync(user, AuditActions.HealthIgnore, AuditEntityTypes.HealthAlert, AuditId(decision),
            new AuditContext { EntityName = decision.Title, Detail = details, Datacenter = await DatacenterOfAsync(found.Target, everywhere, ct) });
        logger.LogInformation("Santé : alerte {Key} ignorée par {User} ({Scope}, {Reason}, jusqu'au {Until})", AuditId(decision), user.Email, decision.Scope,
            decision.Reason, decision.ExpiresAt?.ToString("O", CultureInfo.InvariantCulture) ?? "nouvel ordre");
        await DecisionsChangedAsync();
        return decision;
    }

    /// <summary>
    ///     A decision is taken, lifted or ended: the counters change at once everywhere (page, home, Datacenters: <see cref="HealthStatusDto.Revision" />,
    ///     bell: signal). Decisions are read again from the database at each reading, nothing to invalidate on the API side.
    /// </summary>
    private async Task DecisionsChangedAsync()
    {
        Interlocked.Increment(ref _Revision);
        string[] ids;
        lock (_StateLock)
            ids = [.. _Sections.Keys];
        await hub.HealthUpdatedAsync(GetStatus(), ids);
        await hub.NotificationsChangedAsync();
    }

    public async Task<HealthDecisionDto> IgnorePraRiskAsync(AppUser user, PraIgnoreRequest request, CancellationToken ct)
    {
        await InitializeAsync(ct);
        var key = PraView.Key(request.DatacenterId, request.VmId);
        // Same rules as "Ignore" of Health: an accepted risk, mandatory reason, duration among those offered.
        if (HealthDecisionValidator.Validate(new HealthIgnoreRequest
                {
                    Key = key, Scope = HealthIgnoreScope.Alert, Reason = HealthIgnoreReason.AcceptedRisk, Comment = request.Comment, Days = request.Days
                }, HealthSettings.IgnoreDurations(settings.GetInteger)) is { } error)
            throw ApiException.Validation(error);
        var target = (await VisibleTargetsAsync(user, ct)).FirstOrDefault(t => t.Kind == HealthSectionKind.Datacenter && t.Id == request.DatacenterId)
                     ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Error_UnknownTarget, request.DatacenterId));
        EnsureMayDecide(target);
        // Always resolve the VM by its datacenter: its node changes after a migration.
        var guest = await inventory.FindGuestAsync(request.DatacenterId, request.VmId, ct);
        var now = Now();
        var decision = await DecideOnceAsync(open => open.Any(d => string.Equals(d.Key, key, StringComparison.Ordinal)), new HealthDecisionDto
        {
            Scope = HealthIgnoreScope.Alert,
            Check = PraView.Check,
            Key = key,
            SectionId = target.Id,
            SectionName = target.Name,
            Category = Messages.Sante_Category_Capacity,
            Title = string.Format(CultureInfo.CurrentCulture, Messages.Pra_Decision_Title, guest.DisplayName),
            Severity = HealthSeverity.Warning,
            Items = [guest.Guest.Name],
            Reason = HealthIgnoreReason.AcceptedRisk,
            Comment = request.Comment!.Trim(),
            CreatedBy = user.Email,
            CreatedAt = now,
            ExpiresAt = HealthAlertRules.ExpiresAt(now, request.Days)
        }, ct);

        var details = AuditDetail.Of(nameof(Messages.HealthDecision_Audit_Ignore), ScopeLabel(decision.Scope),
                          HealthAlertRules.ReasonLabel(decision.Reason), HealthAlertRules.Until(decision.ExpiresAt), HealthAlertRules.SeverityLabel(decision.Severity))
                      + AuditDetail.Of(nameof(Messages.HealthDecision_Audit_Comment), decision.Comment);
        await audit.LogAsync(user, AuditActions.HealthIgnore, AuditEntityTypes.HealthAlert, AuditId(decision),
            new AuditContext { EntityName = decision.Title, Detail = details, Datacenter = guest.Datacenter });
        logger.LogInformation("Capacité de PRA : VM {Key} acceptée comme risque connu par {User} (jusqu'au {Until})", key, user.Email,
            decision.ExpiresAt?.ToString("O", CultureInfo.InvariantCulture) ?? "nouvel ordre");
        await DecisionsChangedAsync();
        return decision;
    }

    public async Task<HealthDecisionDto> ReactivateAsync(AppUser user, long id, bool everywhereAllowed, CancellationToken ct)
    {
        await InitializeAsync(ct);
        var open = await ReconcileDecisionsAsync(ct);
        var targets = await VisibleTargetsAsync(user, ct);
        if (open.FirstOrDefault(d => d.Id == id) is not { } decision
            || (decision.Scope == HealthIgnoreScope.Alert && targets.All(t => t.Id != decision.SectionId)))
            throw ApiException.NotFound(Messages.HealthDecision_Error_UnknownDecision);
        if (decision.Scope == HealthIgnoreScope.Check && !everywhereAllowed)
            throw ApiException.Forbidden(Messages.HealthDecision_Error_CheckScope);
        var target = targets.FirstOrDefault(t => t.Id == decision.SectionId);
        if (target is not null)
            EnsureMayDecide(target);

        var now = Now();
        if (!await decisions.EndAsync(id, HealthDecisionEnd.Reactivated, user.Email, null, now, ct))
            throw ApiException.NotFound(Messages.HealthDecision_Error_UnknownDecision);

        await audit.LogAsync(user, AuditActions.HealthReactivate, AuditEntityTypes.HealthAlert, AuditId(decision),
            new AuditContext
            {
                EntityName = decision.Title, Detail = AuditDetail.Of(nameof(Messages.HealthDecision_Audit_Reactivated)),
                Datacenter = target is null ? null : await DatacenterOfAsync(target, false, ct)
            });
        logger.LogInformation("Santé : alerte {Key} réactivée par {User}", AuditId(decision), user.Email);
        await DecisionsChangedAsync();
        return decision with { EndedAt = now, EndedBy = user.Email, End = HealthDecisionEnd.Reactivated };
    }

    /// <summary>"Ignore" decisions in force, without closing anything; none if they are unreadable (everything counts).</summary>
    private async Task<IReadOnlyList<HealthDecisionDto>> OpenDecisionsAsync(CancellationToken ct)
    {
        try
        {
            return await decisions.GetOpenAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Santé : décisions « Ignorer » illisibles, toutes les alertes comptent dans l'historique");
            return [];
        }
    }

    /// <summary>
    ///     Decisions in force after having terminated (and traced) those that come to an end against the last result: deadline passed, alert that
    ///     worsens. Never an exception: database unavailable, no decision applied (everything counts, as before).
    /// </summary>
    private async Task<IReadOnlyList<HealthDecisionDto>> ReconcileDecisionsAsync(CancellationToken ct)
    {
        IReadOnlyList<HealthDecisionDto> open;
        try
        {
            // Read again from the database each time (small table, index on the decisions in force): never a stale decision in memory.
            open = await decisions.GetOpenAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Santé : décisions « Ignorer » illisibles, toutes les alertes comptent");
            return [];
        }

        if (open.Count == 0)
            return open;
        var outcome = HealthAlertRules.Apply([.. CurrentSections().Values], open, time.GetUtcNow());
        if (outcome.Closures.Count == 0)
            return open;

        var ended = new HashSet<long>();
        foreach (var closure in outcome.Closures)
        {
            ended.Add(closure.Decision.Id);
            try
            {
                var at = closure.End == HealthDecisionEnd.Expired && closure.Decision.ExpiresAt is { } expires ? expires : Now();
                if (!await decisions.EndAsync(closure.Decision.Id, closure.End, AppUser.System.Email, closure.Note, at, ct))
                    continue;
                await audit.LogAsync(AppUser.System, AuditActions.HealthReactivate, AuditEntityTypes.HealthAlert, AuditId(closure.Decision),
                    new AuditContext
                    {
                        EntityName = closure.Decision.Title,
                        Detail = AuditDetail.Of(nameof(Messages.HealthDecision_Audit_Ended), closure.Note)
                    });
                logger.LogInformation("Santé : décision sur {Key} terminée ({End} : {Note})", AuditId(closure.Decision), closure.End, closure.Note);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Santé : fin de la décision {Id} non enregistrée (réessayée à la prochaine lecture)", closure.Decision.Id);
            }
        }

        if (ended.Count > 0)
            await DecisionsChangedAsync();
        return open.Where(d => !ended.Contains(d.Id)).ToList();
    }

    /// <summary>
    ///     Records the decision if no decision in force already covers it (<paramref name="exists" />, otherwise 409). Check and
    ///     write one after the other: two simultaneous requests (double click, two tabs) record only one.
    /// </summary>
    private async Task<HealthDecisionDto> DecideOnceAsync(Func<IReadOnlyList<HealthDecisionDto>, bool> exists, HealthDecisionDto decision, CancellationToken ct)
    {
        await _DecideLock.WaitAsync(ct);
        try
        {
            if (exists(await ReconcileDecisionsAsync(ct)))
                throw ApiException.Conflict(Messages.HealthDecision_Error_AlreadyIgnored);
            return await decisions.AddAsync(decision, ct);
        }
        finally
        {
            _DecideLock.Release();
        }
    }

    private readonly SemaphoreSlim _DecideLock = new(1, 1);

    public void Dispose() => _DecideLock.Dispose();

    private Dictionary<string, HealthSectionDto> CurrentSections()
    {
        lock (_StateLock)
            return _Sections;
    }

    /// <summary>
    ///     Ignoring or reactivating an alert requires "Node maintenance" on its whole datacenter (on "all" for a PBS server), on
    ///     top of the route's set of roles.
    /// </summary>
    private void EnsureMayDecide(HealthTargetDto target)
    {
        var scope = access.Scope(Capabilities.NodesMaintenance);
        var allowed = target.Kind == HealthSectionKind.Pbs ? scope.IsEverything : scope.CoversDatacenter(target.Id);
        if (!allowed)
        {
            throw ApiException.Forbidden(string.Format(CultureInfo.CurrentCulture, Messages.HealthDecision_Error_Scope,
                FunctionCatalog.Find(Capabilities.NodesMaintenance)?.Label ?? Capabilities.NodesMaintenance, target.Name));
        }
    }

    private async Task<Data.DatacenterRecord?> DatacenterOfAsync(HealthTargetDto target, bool everywhere, CancellationToken ct) =>
        everywhere ? null : target.Kind == HealthSectionKind.Pbs ? await pbsServers.GetAsync(target.Id, ct) : await datacenters.GetAsync(target.Id, ct);

    /// <summary>Audit identifier: the alert key, "*/vérification" for a check type everywhere.</summary>
    private static string AuditId(HealthDecisionDto decision) => decision.Key ?? $"*/{decision.Check}";

    private static string ScopeLabel(HealthIgnoreScope scope) =>
        scope == HealthIgnoreScope.Check ? Messages.HealthDecision_Scope_Check : Messages.HealthDecision_Scope_Alert;
}
