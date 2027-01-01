using System.Collections.Immutable;
using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Connecteur.Zone;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Services;

/// <summary>
///     Write lock of production datacenters, read by the veto (<c>ProxmoxClientFactory.CreateWriter</c>): who can write, on
///     which datacenter, until when, and for which execution flow.
/// </summary>
public interface IArmingService
{
    /// <summary>True if this write is allowed now: test datacenter, personal arming, tool approval or hold of the current job.</summary>
    bool IsArmed(string userId, DatacenterRecord datacenter);

    /// <summary>State shown to the person (their own personal arming only).</summary>
    ArmingStatusDto Status(string userId, DatacenterRecord datacenter);

    /// <summary>Arms the person on this datacenter for the configured duration (the code, if required, is verified beforehand by the caller).</summary>
    ArmingStatusDto Arm(string userId, DatacenterRecord datacenter);

    /// <summary>
    ///     Arms the person for the gestures of the lab only (<see cref="EnterLabo" />), for the configured duration: whoever uses the lab does not
    ///     arm the other machines of its datacenter.
    /// </summary>
    ArmingStatusDto ArmLabo(string userId, DatacenterRecord datacenter);

    /// <summary>State shown in the lab: arming of the lab, or that of the whole datacenter.</summary>
    ArmingStatusDto LaboStatus(string userId, DatacenterRecord datacenter);

    /// <summary>The writes that follow, in this execution flow, are gestures of the lab: its arming covers them. Dispose restores the previous flow.</summary>
    IDisposable EnterLabo();

    /// <summary>Disarms the person: personal arming, holds of their jobs, tool approvals and signed scopes on this datacenter.</summary>
    ArmingStatusDto Disarm(string userId, DatacenterRecord datacenter);

    /// <summary>Pushes back the end of a personal arming still in progress (never arms): a long job of the person does not break halfway.</summary>
    void KeepArmed(string userId, DatacenterRecord datacenter);

    /// <summary>
    ///     The job keeps the person's arming for its own writes only (<see cref="EnterJob" />), up to the maximum duration of a job,
    ///     if the person is armed now, or under a tool approval, or if a parent job of the flow already holds it (its end is taken over).
    ///     Nothing otherwise. A disarm (except under a schedule's own arming), a <see cref="Forget" /> or <see cref="ReleaseJob" /> removes it.
    /// </summary>
    void HoldForJob(string jobId, string userId, DatacenterRecord datacenter);

    /// <summary>
    ///     Run of a schedule, which has an arming of its own, given when it was saved: held up to the maximum duration of a job. It never arms the person,
    ///     and their disarm leaves it.
    /// </summary>
    void HoldForScheduledJob(string jobId, string userId, DatacenterRecord datacenter);

    /// <summary>The current flow is the run of a schedule under its own arming (<see cref="HoldForScheduledJob" />), a job it started included.</summary>
    bool IsScheduledRun => false;

    /// <summary>Job resumed by its person after an API restart: hold set again until <paramref name="until" /> if that is in the future.</summary>
    void HoldForResumedJob(string jobId, string userId, DatacenterRecord datacenter, DateTimeOffset until);

    /// <summary>End of this job's hold for this person on this datacenter; null without a current hold.</summary>
    DateTimeOffset? JobArmedUntil(string jobId, string userId, DatacenterRecord datacenter);

    /// <summary>No. of the current job when its hold is the only thing allowing the write (for the veto audit); null otherwise.</summary>
    string? ArmedByJobOnly(string userId, DatacenterRecord datacenter);

    /// <summary>The writes that follow, in this execution flow, are made for this job; Dispose restores the previous flow.</summary>
    IDisposable EnterJob(string jobId);

    /// <summary>Job finished: its holds and derived scopes are dropped.</summary>
    void ReleaseJob(string jobId);

    /// <summary>
    ///     "Production arming by passkey" mode: binds the job to a signed scope that allows the action of its no.: that of a parent job
    ///     of the flow first, otherwise a scope of the person (<see cref="RegistrePortees.LierAuJob" />). Null if bound or outside this mode, otherwise
    ///     the refusal code.
    /// </summary>
    string? BindJobScope(string jobId, string userId, DatacenterRecord datacenter, string? operationNumber, DateTimeOffset until) => null;

    /// <summary>Removes the personal arming only; job holds remain.</summary>
    void DropPersonal(string userId, DatacenterRecord datacenter);

    /// <summary>
    ///     Approval of an MCP tool action: arms this person on this datacenter in this flow only, until <paramref name="until" />; a
    ///     disarm or a <see cref="Forget" /> cuts it. Dispose restores the previous flow.
    /// </summary>
    IDisposable EnterToolGrant(string userId, DatacenterRecord datacenter, DateTimeOffset until);

    /// <summary>Forgets everything that arms this datacenter (deleted, or switched to production) and its pending codes.</summary>
    void Forget(string datacenterId);

    /// <summary>Code to type back to arm this datacenter (replaces the person's previous one); none if nothing requires it.</summary>
    ArmingChallengeDto Challenge(string userId, DatacenterRecord datacenter);

    /// <summary>
    ///     One code for several datacenters of the same action: kept for each one that requires a code, usable once for each.
    ///     <paramref name="purpose" />: the precise request stated in the mail (mandate: key, actions, group, duration); the code is valid only for it.
    /// </summary>
    ArmingChallengeDto Challenge(string userId, IReadOnlyList<DatacenterRecord> datacenters, string? purpose = null);

    /// <summary>
    ///     Verifies the typed code (single use, configured attempts and lifetime); refusal by <see cref="ApiErrorCodes.ArmingCodeRequired" />,
    ///     <see cref="ApiErrorCodes.ArmingCodeWrong" /> or <see cref="ApiErrorCodes.ArmingCodeExpired" />. Nothing when no code is required.
    /// </summary>
    void VerifyCode(string userId, DatacenterRecord datacenter, ArmRequest? request, string? purpose = null);
}

/// <summary>
///     Arming kept in memory only (an API restart locks everything again). All tables are behind a single lock, and
///     the clock is always read before taking it: a decision never mixes a state read before and a state written after.
/// </summary>
internal sealed class ArmingService(TimeProvider time, ISettingsService settings, RegistrePortees? portees = null) : IArmingService
{
    private static readonly AsyncLocal<JobFrame?> _Flow = new();
    private static readonly TimeSpan _RetiredKept = TimeSpan.FromHours(1);

    private readonly AsyncLocal<ImmutableList<ToolGrant>?> _FlowGrants = new();
    private readonly AsyncLocal<bool> _FlowLabo = new();
    private readonly Lock _Gate = new();
    private readonly Dictionary<Who, DateTimeOffset> _Personal = [];
    private readonly Dictionary<Who, DateTimeOffset> _Labo = [];
    private readonly Dictionary<(string JobId, Who Who), JobHold> _Holds = [];
    private readonly Dictionary<Who, PendingCode> _Codes = [];
    private readonly Dictionary<(Who Who, string Id), (Retired Why, DateTimeOffset At)> _Retired = [];
    private readonly HashSet<ToolGrant> _LiveGrants = [];

    /// <summary>Job of the current execution flow (issuer of orders); null outside a job.</summary>
    internal static string? CurrentJobId => _Flow.Value?.JobId;

    /// <summary>Person and datacenter disarmed at their request (revocation of the kept proofs).</summary>
    public event Action<string, string>? Disarmed;

    private TimeSpan PersonalSpan => TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(SecuritySettings.ArmingMinutes)));

    private TimeSpan JobSpan => TimeSpan.FromHours(Math.Max(1, settings.GetInteger(SecuritySettings.JobArmingMaxHours)));

    private static bool Open(DatacenterRecord datacenter) => datacenter.Protection == DatacenterProtection.Test;

    private bool PasskeyMode(DatacenterRecord datacenter) => !Open(datacenter) && settings.GetBoolean(ZoneSettings.ProductionPasskey);

    private bool CodeAsked(DatacenterRecord datacenter) => !Open(datacenter) && settings.GetBoolean(SecuritySettings.ArmingCodeRequired);

    // ------------------------------------------------------------------ Lecture (veto)

    public bool IsArmed(string userId, DatacenterRecord datacenter) =>
        Open(datacenter) || Origin(new Who(userId, datacenter.Id), time.GetUtcNow()) != Source.None;

    public string? ArmedByJobOnly(string userId, DatacenterRecord datacenter) =>
        !Open(datacenter) && Origin(new Who(userId, datacenter.Id), time.GetUtcNow()) == Source.Job ? CurrentJobId : null;

    private Source Origin(Who who, DateTimeOffset now)
    {
        var grants = _FlowGrants.Value;
        var frame = _Flow.Value;
        var labo = _FlowLabo.Value;
        lock (_Gate)
            return OriginLocked(who, now, grants, frame, labo);
    }

    // Called under _Gate.
    private Source OriginLocked(Who who, DateTimeOffset now, ImmutableList<ToolGrant>? grants, JobFrame? frame, bool labo)
    {
        if (_Personal.TryGetValue(who, out var until) && now < until)
            return Source.Person;
        if (labo && _Labo.TryGetValue(who, out var laboUntil) && now < laboUntil)
            return Source.Person;
        if (grants is not null && grants.Any(g => g.Covers(who, now)))
            return Source.ToolGrant;
        return frame is not null && HoldEnd(frame.JobId, who, now) is not null ? Source.Job : Source.None;
    }

    public ArmingStatusDto Status(string userId, DatacenterRecord datacenter) => Status(userId, datacenter, _Personal);

    public ArmingStatusDto LaboStatus(string userId, DatacenterRecord datacenter)
    {
        var whole = Status(userId, datacenter);
        var own = Status(userId, datacenter, _Labo);
        return whole.IsArmed && (!own.IsArmed || whole.ArmedUntil >= own.ArmedUntil) ? whole : own;
    }

    private ArmingStatusDto Status(string userId, DatacenterRecord datacenter, Dictionary<Who, DateTimeOffset> armed)
    {
        if (Open(datacenter))
            return new ArmingStatusDto { IsArmed = true, ArmedByDefault = true };

        var now = time.GetUtcNow();
        var who = new Who(userId, datacenter.Id);
        DateTimeOffset? until = null;
        lock (_Gate)
        {
            if (armed.TryGetValue(who, out var end))
            {
                if (now < end)
                    until = end;
                else
                    armed.Remove(who);
            }
        }

        return new ArmingStatusDto { IsArmed = until is not null, ArmedUntil = until, Passkey = PasskeyMode(datacenter) };
    }

    // ------------------------------------------------------------------ Armement personnel

    public ArmingStatusDto Arm(string userId, DatacenterRecord datacenter) => Arm(userId, datacenter, _Personal);

    public ArmingStatusDto ArmLabo(string userId, DatacenterRecord datacenter) => Arm(userId, datacenter, _Labo);

    public IDisposable EnterLabo()
    {
        var before = _FlowLabo.Value;
        _FlowLabo.Value = true;
        return new OnDispose(() => _FlowLabo.Value = before);
    }

    private ArmingStatusDto Arm(string userId, DatacenterRecord datacenter, Dictionary<Who, DateTimeOffset> armed)
    {
        if (Open(datacenter))
            return Status(userId, datacenter);

        var until = time.GetUtcNow() + PersonalSpan;
        lock (_Gate)
            armed[new Who(userId, datacenter.Id)] = until;
        return new ArmingStatusDto { IsArmed = true, ArmedUntil = until, Passkey = PasskeyMode(datacenter) };
    }

    public ArmingStatusDto Disarm(string userId, DatacenterRecord datacenter)
    {
        var who = new Who(userId, datacenter.Id);
        lock (_Gate)
        {
            _Personal.Remove(who);
            _Labo.Remove(who);
            foreach (var (key, hold) in _Holds.Where(h => h.Key.Who == who).ToList())
                if (!hold.IsScheduled)
                    _Holds.Remove(key);
            RevokeGrants(g => g.Who == who);
        }

        portees?.Annuler(userId, datacenter.Id);
        Disarmed?.Invoke(userId, datacenter.Id);
        return Status(userId, datacenter);
    }

    public void KeepArmed(string userId, DatacenterRecord datacenter)
    {
        if (Open(datacenter))
            return;

        var now = time.GetUtcNow();
        var span = PersonalSpan;
        var who = new Who(userId, datacenter.Id);
        lock (_Gate)
            if (_Personal.TryGetValue(who, out var until) && now < until)
                _Personal[who] = now + span;
    }

    public void DropPersonal(string userId, DatacenterRecord datacenter)
    {
        lock (_Gate)
        {
            _Personal.Remove(new Who(userId, datacenter.Id));
            _Labo.Remove(new Who(userId, datacenter.Id));
        }
    }

    public void Forget(string datacenterId)
    {
        lock (_Gate)
        {
            foreach (var who in _Personal.Keys.Where(w => w.DatacenterId == datacenterId).ToList())
                _Personal.Remove(who);
            foreach (var who in _Labo.Keys.Where(w => w.DatacenterId == datacenterId).ToList())
                _Labo.Remove(who);
            foreach (var key in _Holds.Keys.Where(k => k.Who.DatacenterId == datacenterId).ToList())
                _Holds.Remove(key);
            foreach (var who in _Codes.Keys.Where(w => w.DatacenterId == datacenterId).ToList())
                _Codes.Remove(who);
            RevokeGrants(g => g.Who.DatacenterId == datacenterId);
        }
    }

    // ------------------------------------------------------------------ Job holds

    public IDisposable EnterJob(string jobId)
    {
        var before = _Flow.Value;
        _Flow.Value = new JobFrame(jobId, before);
        return new OnDispose(() => _Flow.Value = before);
    }

    public void HoldForJob(string jobId, string userId, DatacenterRecord datacenter)
    {
        if (Open(datacenter))
            return;

        var now = time.GetUtcNow();
        var fullTerm = now + JobSpan;
        var who = new Who(userId, datacenter.Id);
        var grants = _FlowGrants.Value;
        var frame = _Flow.Value;
        var labo = _FlowLabo.Value;
        lock (_Gate)
        {
            // Hold already set for this job (expired or not): its end is still counted from its launch.
            if (_Holds.ContainsKey((jobId, who)))
                return;
            // Origin read under the same lock as the write: a disarm cannot slip in between the two.
            var source = OriginLocked(who, now, grants, frame, labo);
            DateTimeOffset? end = source is Source.Person or Source.ToolGrant ? fullTerm : null;
            var isScheduled = false;
            for (var parent = frame; parent is not null; parent = parent.Parent)
                if (parent.JobId != jobId && HoldOf(parent.JobId, who, now) is { } inherited)
                {
                    isScheduled |= inherited.IsScheduled;
                    if (end is null || inherited.Until > end)
                        end = inherited.Until;
                }

            if (end is { } until)
                Hold(jobId, who, until, isScheduled);
        }
    }

    public void HoldForScheduledJob(string jobId, string userId, DatacenterRecord datacenter)
    {
        // On a test datacenter too: the run is known as one of a schedule.
        var until = time.GetUtcNow() + JobSpan;
        lock (_Gate)
            Hold(jobId, new Who(userId, datacenter.Id), until, true);
    }

    public bool IsScheduledRun
    {
        get
        {
            var now = time.GetUtcNow();
            var frame = _Flow.Value;
            lock (_Gate)
                for (var job = frame; job is not null; job = job.Parent)
                    if (_Holds.Any(h => h.Key.JobId == job.JobId && h.Value.IsScheduled && now < h.Value.Until))
                        return true;
            return false;
        }
    }

    public void HoldForResumedJob(string jobId, string userId, DatacenterRecord datacenter, DateTimeOffset until)
    {
        if (Open(datacenter) || until <= time.GetUtcNow())
            return;

        lock (_Gate)
            Hold(jobId, new Who(userId, datacenter.Id), until, false);
    }

    public DateTimeOffset? JobArmedUntil(string jobId, string userId, DatacenterRecord datacenter)
    {
        var now = time.GetUtcNow();
        lock (_Gate)
            return HoldEnd(jobId, new Who(userId, datacenter.Id), now);
    }

    public void ReleaseJob(string jobId)
    {
        lock (_Gate)
            foreach (var key in _Holds.Keys.Where(k => k.JobId == jobId).ToList())
                _Holds.Remove(key);
        portees?.AnnulerJob(jobId);
    }

    public string? BindJobScope(string jobId, string userId, DatacenterRecord datacenter, string? operationNumber, DateTimeOffset until)
    {
        if (portees is null || !PasskeyMode(datacenter))
            return null;
        if (operationNumber is null)
            return CodesVeto.NonArme;

        // Scope of a parent job of the flow first: nothing is counted, its proof and launch follow; otherwise a scope of the person.
        for (var parent = _Flow.Value; parent is not null; parent = parent.Parent)
            if (parent.JobId != jobId && portees.LierAuJobParent(parent.JobId, userId, datacenter.Id, operationNumber, jobId) is null)
                return null;
        return portees.LierAuJob(userId, datacenter.Id, operationNumber, jobId, until);
    }

    // Called under _Gate.
    private JobHold? HoldOf(string jobId, Who who, DateTimeOffset now) => _Holds.TryGetValue((jobId, who), out var hold) && now < hold.Until ? hold : null;

    // Called under _Gate.
    private DateTimeOffset? HoldEnd(string jobId, Who who, DateTimeOffset now) => HoldOf(jobId, who, now)?.Until;

    private void Hold(string jobId, Who who, DateTimeOffset until, bool isScheduled)
    {
        // The runs of schedules are never released one by one: the ended ones go here.
        var now = time.GetUtcNow();
        foreach (var ended in _Holds.Where(h => h.Value.Until <= now).Select(h => h.Key).ToList())
            _Holds.Remove(ended);
        if (!_Holds.TryGetValue((jobId, who), out var current) || current.Until < until)
            _Holds[(jobId, who)] = new JobHold(until, isScheduled || current?.IsScheduled == true);
    }

    /// <summary>Arming kept by a job; <c>IsScheduled</c>: that of a schedule, not of the person.</summary>
    private sealed record JobHold(DateTimeOffset Until, bool IsScheduled);

    // ------------------------------------------------------------------ Accords d'outil

    public IDisposable EnterToolGrant(string userId, DatacenterRecord datacenter, DateTimeOffset until)
    {
        var now = time.GetUtcNow();
        var grant = new ToolGrant(new Who(userId, datacenter.Id), until);
        lock (_Gate)
        {
            _LiveGrants.RemoveWhere(g => !g.Covers(g.Who, now));
            _LiveGrants.Add(grant);
        }

        _FlowGrants.Value = (_FlowGrants.Value ?? []).Add(grant);
        // End of the tool: the approval leaves this flow only, whatever the order in which nested approvals end. The job launched by the tool
        // (captured flow) keeps it to set its hold at its first step (HoldForJob), within the limit of its end; disarming or forgetting cuts it everywhere.
        return new OnDispose(() => _FlowGrants.Value = _FlowGrants.Value?.Remove(grant));
    }

    // Called under _Gate.
    private void RevokeGrants(Func<ToolGrant, bool> which)
    {
        foreach (var grant in _LiveGrants.Where(which))
            grant.Revoked = true;
    }

    // ------------------------------------------------------------------ Code to copy back

    public ArmingChallengeDto Challenge(string userId, DatacenterRecord datacenter) => Challenge(userId, [datacenter]);

    public ArmingChallengeDto Challenge(string userId, IReadOnlyList<DatacenterRecord> datacenters, string? purpose = null)
    {
        var asking = datacenters.Where(CodeAsked).Select(d => d.Id).Distinct(StringComparer.Ordinal).ToList();
        if (asking.Count == 0)
            return new ArmingChallengeDto { Required = false };

        var lifetime = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(SecuritySettings.ArmingCodeSeconds)));
        var now = time.GetUtcNow();
        var pending = new PendingCode(Guid.NewGuid().ToString("N"), ArmingCode.Generate(), now + lifetime, 0, purpose);
        lock (_Gate)
            foreach (var datacenterId in asking)
            {
                var who = new Who(userId, datacenterId);
                if (_Codes.TryGetValue(who, out var previous))
                    Retire(who, previous.Id, Retired.Replaced, now);
                _Codes[who] = pending;
            }
        return new ArmingChallengeDto { Required = true, ChallengeId = pending.Id, Code = pending.Code, ExpiresAt = pending.ExpiresAt };
    }

    public void VerifyCode(string userId, DatacenterRecord datacenter, ArmRequest? request, string? purpose = null)
    {
        if (!CodeAsked(datacenter))
            return;

        var now = time.GetUtcNow();
        var allowed = (int)Math.Clamp(settings.GetInteger(SecuritySettings.ArmingCodeAttempts), 1, 100);
        var who = new Who(userId, datacenter.Id);
        var (verdict, left) = Judge(who, request, now, allowed, purpose);
        if (verdict == Verdict.Accepted)
            return;
        // Code removed or from another request: the reason is stated (code "required", the screen draws a new one).
        throw verdict switch
        {
            Verdict.NoCode => ApiException.ArmingCode(ApiErrorCodes.ArmingCodeRequired, Messages.Error_Arming_CodeRequired),
            Verdict.Mismatch => ApiException.Forbidden(Messages.Error_Arming_CodeMismatch),
            Verdict.Unknown => ApiException.ArmingCode(ApiErrorCodes.ArmingCodeRequired, Messages.Error_Arming_CodeUnknown),
            Verdict.WasUsed => ApiException.ArmingCode(ApiErrorCodes.ArmingCodeRequired, Messages.Error_Arming_CodeUsed),
            Verdict.WasExhausted => ApiException.ArmingCode(ApiErrorCodes.ArmingCodeRequired, Messages.Error_Arming_CodeExhausted),
            Verdict.WasExpired => ApiException.ArmingCode(ApiErrorCodes.ArmingCodeRequired, Messages.Error_Arming_CodeOutdated),
            Verdict.WasReplaced => ApiException.ArmingCode(ApiErrorCodes.ArmingCodeRequired, Messages.Error_Arming_CodeReplaced),
            Verdict.Expired => ApiException.ArmingCode(ApiErrorCodes.ArmingCodeExpired, Messages.Error_Arming_CodeExpired),
            Verdict.Exhausted => ApiException.ArmingCode(ApiErrorCodes.ArmingCodeExpired, Messages.Error_Arming_CodeTooMany),
            _ => ApiException.ArmingCode(ApiErrorCodes.ArmingCodeWrong,
                string.Format(CultureInfo.CurrentCulture, Messages.Error_Arming_CodeWrong, left))
        };
    }

    private (Verdict Verdict, int Left) Judge(Who who, ArmRequest? request, DateTimeOffset now, int allowed, string? purpose)
    {
        lock (_Gate)
        {
            if (request?.ChallengeId is not { Length: > 0 } id)
                return (Verdict.NoCode, 0);
            if (!_Codes.TryGetValue(who, out var pending) || pending.Id != id)
                return _Retired.TryGetValue((who, id), out var retired)
                    ? (retired.Why switch
                    {
                        Retired.Used => Verdict.WasUsed,
                        Retired.Exhausted => Verdict.WasExhausted,
                        Retired.Expired => Verdict.WasExpired,
                        _ => Verdict.WasReplaced
                    }, 0)
                    : (Verdict.Unknown, 0);
            // Code drawn for another request: refused before any comparison, without counting an error (no hint about the code).
            if (!string.Equals(pending.Purpose, purpose, StringComparison.Ordinal))
                return (Verdict.Mismatch, 0);
            if (now >= pending.ExpiresAt)
            {
                Forget(who, pending, Retired.Expired, now);
                return (Verdict.Expired, 0);
            }

            if (string.Equals(ArmingCode.Normalize(request.Code), pending.Code, StringComparison.Ordinal))
            {
                Forget(who, pending, Retired.Used, now);
                return (Verdict.Accepted, 0);
            }

            var failures = pending.Failures + 1;
            if (failures >= allowed)
            {
                Forget(who, pending, Retired.Exhausted, now);
                return (Verdict.Exhausted, 0);
            }

            _Codes[who] = pending with { Failures = failures };
            return (Verdict.Wrong, allowed - failures);
        }
    }

    // Called under _Gate: the code leaves the pending state, its reason is kept for an hour to tell whoever still types it.
    private void Forget(Who who, PendingCode pending, Retired why, DateTimeOffset now)
    {
        _Codes.Remove(who);
        Retire(who, pending.Id, why, now);
    }

    // Called under _Gate.
    private void Retire(Who who, string id, Retired why, DateTimeOffset now)
    {
        foreach (var old in _Retired.Where(r => r.Value.At < now - _RetiredKept).Select(r => r.Key).ToList())
            _Retired.Remove(old);
        _Retired[(who, id)] = (why, now);
    }

    // ------------------------------------------------------------------ Types internes

    private readonly record struct Who(string UserId, string DatacenterId);

    private sealed record JobFrame(string JobId, JobFrame? Parent);

    private sealed record PendingCode(string Id, string Code, DateTimeOffset ExpiresAt, int Failures, string? Purpose);

    private enum Retired
    {
        Used,
        Exhausted,
        Expired,
        Replaced
    }

    private enum Source
    {
        None,
        Person,
        ToolGrant,
        Job
    }

    private enum Verdict
    {
        Accepted,
        NoCode,
        Expired,
        Exhausted,
        Wrong,
        Mismatch,
        Unknown,
        WasUsed,
        WasExhausted,
        WasExpired,
        WasReplaced
    }

    /// <summary>Live tool approval: reference identity, cut by a disarm or by the datacenter being forgotten.</summary>
    private sealed class ToolGrant(Who who, DateTimeOffset until)
    {
        public Who Who { get; } = who;

        public bool Revoked { get; set; }

        public bool Covers(Who target, DateTimeOffset now) => !Revoked && Who == target && now < until;
    }

    private sealed class OnDispose(Action undo) : IDisposable
    {
        private Action? _Undo = undo;

        public void Dispose() => Interlocked.Exchange(ref _Undo, null)?.Invoke();
    }
}

/// <summary>Arming code verification, refusal recorded in the audit, by the services that arm (datacenters, PBS, Lab, mandates).</summary>
internal static class ArmingCodeCheck
{
    /// <summary>
    ///     Verifies the typed code; a refusal is written to the audit (<see cref="AuditActions.Arm" /> failed, reason only, never the
    ///     code) then returned as is.
    /// </summary>
    public static async Task VerifyCodeAuditedAsync(this IArmingService arming, IAuditService audit, AppUser user, DatacenterRecord datacenter,
        ArmRequest? request, string entityType, string? detailsPrefix = null, string? purpose = null)
    {
        try
        {
            arming.VerifyCode(user.Id, datacenter, request, purpose);
        }
        catch (ApiException refusal)
        {
            await audit.LogAsync(user, AuditActions.Arm, entityType, datacenter.Id, new AuditContext
            {
                EntityName = datacenter.Name, Datacenter = datacenter, Success = false, Details = detailsPrefix + refusal.Message
            });
            throw;
        }
    }
}
