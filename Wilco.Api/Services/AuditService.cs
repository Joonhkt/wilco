using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Middleware;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

public interface IAuditService
{
    /// <summary>
    ///     Records an action and gives it its operation no. (docs/numeros.md), returned (null without a code or if the write fails). Never
    ///     throws: a write failure is logged, the operation continues.
    /// </summary>
    Task<string?> LogAsync(AppUser user, string action, string entityType, string entityId, AuditContext? context = null);

    /// <summary>
    ///     To call before a sensitive action: tries a write of the audit (rolled back, nothing stays in it) and throws
    ///     <see cref="ApiErrorCodes.AuditUnavailable" /> (503) if it fails, so that the action is refused instead of leaving no trace. Single
    ///     points of passage: <see cref="AuditWritableFilter" /> (API), the MCP tools and the orders to Proxmox.
    /// </summary>
    Task EnsureWritableAsync(CancellationToken ct);

    /// <summary>Operation no. given to an action before its write (<see cref="DirectNumbers" />); null if it cannot be: the veto decides.</summary>
    Task<string?> ReserveNumberAsync(OperationCode code, DatacenterRecord datacenter, CancellationToken ct);

    /// <summary>
    ///     Adds the outcome of a Proxmox task, joined on reading to the entry that launched it (append-only audit). Throws when it cannot be written: the
    ///     task tracking tries again.
    /// </summary>
    Task CompleteTaskAsync(string upid, TaskState state, string? exitStatus);
}

/// <summary>Additional data of an audit entry.</summary>
public sealed record AuditContext
{
    public string? EntityName { get; init; }
    public DatacenterRecord? Datacenter { get; init; }
    public bool Success { get; init; } = true;
    public TimeSpan Duration { get; init; }
    public string? Details { get; init; }

    /// <summary>
    ///     Detail in neutral form (Messages key and values, <see cref="AuditDetail" />), then read in each person's language; takes precedence over
    ///     <see cref="Details" />, which keeps the French text written (search, old readers). Every new detail goes through here.
    /// </summary>
    public AuditDetail? Detail { get; init; }

    public string? Upid { get; init; }

    /// <summary>
    ///     UPID of a session (termproxy of a node's shell): noted so that the task is attributed to its author (not "outside the application"),
    ///     never tracked as a task nor resumed at restart (state "Ok" by default).
    /// </summary>
    public string? SessionUpid { get; init; }

    /// <summary>Operation code when the action alone does not tell it (tool of a job, Docker action); otherwise that of the catalog.</summary>
    public OperationCode? Code { get; init; }

    /// <summary>The detail already written, whether in neutral form or as text (empty: null).</summary>
    public AuditDetail? CurrentDetail => Detail ?? (string.IsNullOrEmpty(Details) ? null : AuditDetail.Verbatim(Details));

    /// <summary>
    ///     This context as failed: its detail followed by the reason (message of an exception, of Proxmox: kept as is in all languages).
    ///     Separated like a list of reasons (<c>Words.Failure</c>); without a detail, the reason alone.
    /// </summary>
    public AuditContext Failed(string? reason, TimeSpan? duration = null) => this with
    {
        Success = false,
        Duration = duration ?? Duration,
        Detail = AuditDetail.Failure(CurrentDetail, reason),
        Details = null
    };

    /// <summary>No. already given to this operation (end of a job, manual action): reused, no new no.</summary>
    public string? OperationNumber { get; init; }
}

internal sealed class AuditService(IAuditRepository repository, TimeProvider time, IHttpContextAccessor http, ILogger<AuditService> logger,
    AuditReadThrottle? readThrottle = null, AuditChainVault? chainVault = null) : IAuditService
{
    public async Task<string?> LogAsync(AppUser user, string action, string entityType, string entityId, AuditContext? context = null)
    {
        context ??= new AuditContext();
        // Reading of the Logs page already recorded for this source within the hour: no second line.
        if (readThrottle is not null && !readThrottle.ShouldWrite(user.Id, user.CorrelationId, action, entityType, entityId, context.Datacenter?.Id, context.Success))
            return null;
        var (origin, tokenId) = ReadRequest(user, action, context.Success);
        // A single reading of the time: the month of the no. is that of the timestamp, even at midnight on the last day of the month.
        var now = time.GetUtcNow();
        var (details, detailParts) = DetailOf(context, tokenId);
        var code = context.Code ?? OperationCodes.ForAudit(action, entityType, context.Datacenter?.Kind ?? EndpointKind.Pve);
        var number = string.IsNullOrEmpty(context.OperationNumber) ? OperationScope.Current : context.OperationNumber;
        if (number is null && OperationScope.Direct is { } direct)
            number = await direct.TakeAsync(context.Datacenter?.Number ?? 0, code);
        var record = new AuditRecord
        {
            Timestamp = now,
            UserId = user.Id,
            UserEmail = user.Email,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            EntityName = context.EntityName,
            DatacenterId = context.Datacenter?.Id,
            DatacenterName = context.Datacenter?.Name,
            Details = details,
            DetailParts = detailParts,
            Success = context.Success,
            DurationMs = (long)context.Duration.TotalMilliseconds,
            IpAddress = user.IpAddress,
            CorrelationId = user.CorrelationId,
            Upid = context.Upid ?? context.SessionUpid,
            TaskStatus = context.Upid is not null ? nameof(TaskState.Running) : context.SessionUpid is not null ? nameof(TaskState.Ok) : null,
            Code = code,
            DatacenterNumber = context.Datacenter?.Number ?? 0,
            LocalTime = OperationNumber.LocalOf(now, time.LocalTimeZone),
            // No. already given: that of the operation itself, otherwise that of the job it is a step of, otherwise the one reserved before the write.
            OperationNumber = number,
            Origin = user.AuditOrigin ?? origin
        };

        logger.LogInformation(
            "Audit {Action} {EntityType} {EntityId} ({EntityName}) sur {Datacenter} par {User} : {Success}",
            action, entityType, entityId, context.EntityName, context.Datacenter?.Name, user.Email, context.Success ? "OK" : "échec");

        try
        {
            // No cancellation: the entry must be written even if the client closed the request.
            return await repository.InsertAsync(record, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Ecriture de l'audit impossible pour {Action} {EntityId}", action, entityId);
            // Shown by the state of the application: a lost line must not go unnoticed.
            if (chainVault is not null)
                chainVault.LastFailure = now;
            return null;
        }
    }

    public async Task EnsureWritableAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        try
        {
            // An operation with a code: its number and the counter are tried too.
            await repository.ProbeAsync(new AuditRecord
            {
                Timestamp = now, UserId = AppUser.System.Id, UserEmail = AppUser.System.Email, Action = AuditActions.RightRevoke,
                EntityType = AuditEntityTypes.User, EntityId = "probe", Success = true,
                Code = OperationCodes.ForAudit(AuditActions.RightRevoke, AuditEntityTypes.User), LocalTime = OperationNumber.LocalOf(now, time.LocalTimeZone)
            }, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Audit impossible à écrire : action sensible refusée");
            throw new ApiException(ApiErrorCodes.AuditUnavailable, Messages.Error_Audit_Unavailable, StatusCodes.Status503ServiceUnavailable);
        }
    }

    public async Task<string?> ReserveNumberAsync(OperationCode code, DatacenterRecord datacenter, CancellationToken ct)
    {
        try
        {
            return await repository.ReserveNumberAsync(code, datacenter.Number, OperationNumber.LocalOf(time.GetUtcNow(), time.LocalTimeZone), ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Numéro d'opération {Code} impossible à réserver avant l'écriture", code);
            return null;
        }
    }

    /// <summary>
    ///     The written detail (French, for search) and its neutral form (key and values) when the caller gave it; the token no.
    ///     follows both.
    /// </summary>
    private static (string? Details, string? Parts) DetailOf(AuditContext context, string? tokenId)
    {
        // Nothing to translate (text kept as is): the written text is enough, without a neutral form.
        if (context.Detail is not { IsTranslatable: true } detail)
            return (WithToken(context.Detail?.ToString() ?? context.Details, tokenId), null);
        if (tokenId is not null)
            detail += AuditDetail.Verbatim(" (") + AuditDetail.Of(nameof(Messages.Audit_TokenMark), tokenId) + AuditDetail.Verbatim(")");
        return (detail.Render(Languages.French), detail.ToJson());
    }

    /// <summary>
    ///     Origin of the action: background processing without a request, MCP tool, API token, otherwise the screen. Taken from the request that
    ///     launches the action; a job keeps it with its requester (<see cref="AppUser.AuditOrigin" />), its steps run after the request keep it.
    /// </summary>
    internal static string OriginOf(HttpContext? context) =>
        context is null ? AuditOrigins.System
        : context.Request.Path.StartsWithSegments(Mcp.LaboMcpExtensions.Path, StringComparison.OrdinalIgnoreCase) ? AuditOrigins.Mcp
        : PersonalTokenAuthenticationHandler.IsTokenRequest(context) ? AuditOrigins.Token
        : AuditOrigins.Ui;

    /// <summary>
    ///     What the audit takes from the current request, read in one go: refusal or failure marked as recorded (the refusal audit middleware does not
    ///     record it a second time), origin, token no. Request finished while a job it launched writes its audit (context returned to the server,
    ///     IFeatureCollection disposed): read as background processing, the entry is written anyway and the job continues.
    /// </summary>
    private (string Origin, string? TokenId) ReadRequest(AppUser user, string action, bool success)
    {
        var context = http.HttpContext;
        try
        {
            if (action == AuditActions.AccessDenied)
                SecurityAuditMiddleware.MarkAudited(context);
            else if (!success)
                SecurityAuditMiddleware.MarkFailureAudited(context);
            return (OriginOf(context), TokenIdOf(context, user));
        }
        catch (ObjectDisposedException)
        {
            return (AuditOrigins.System, TokenOfLauncher(user));
        }
    }

    /// <summary>Token no. of the request; request finished (step of a job launched by an API/MCP key): the one the job keeps with its launcher.</summary>
    private static string? TokenIdOf(HttpContext? context, AppUser user) =>
        context is null ? TokenOfLauncher(user)
        : PersonalTokenAuthenticationHandler.IsTokenRequest(context)
          && context.User.FindFirst(ApiTokenService.TokenIdClaim)?.Value is { } tokenId
          && AppUser.ResolveId(context.User) == user.Id
            ? tokenId
            : null;

    private static string? TokenOfLauncher(AppUser user) => user.TokenId?.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    ///     Call by personal token: the token number follows the detail, to find what a token did (leak, revocation); nothing
    ///     for background processing nor for a person other than the caller.
    /// </summary>
    private static string? WithToken(string? details, string? tokenId)
    {
        if (tokenId is null)
            return details;
        var mark = AuditDetail.Of(nameof(Messages.Audit_TokenMark), tokenId).Render(Languages.French);
        return string.IsNullOrEmpty(details) ? mark : $"{details} ({mark})";
    }

    public async Task CompleteTaskAsync(string upid, TaskState state, string? exitStatus)
    {
        try
        {
            // Duration of the entry: that of the Proxmox task (from its start, read in the UPID, to its end seen by tracking), instead of that of the call.
            long? duration = Upid.TryParse(upid, out var parsed) ? (long)Math.Max(0, (time.GetUtcNow() - parsed.StartTime).TotalMilliseconds) : null;
            await repository.CompleteTaskAsync(upid, TaskExitRules.Succeeded(state, exitStatus), exitStatus ?? state.ToString(), duration, time.GetUtcNow(),
                CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Mise a jour de l'audit impossible pour la tache {Upid}", upid);
            throw;
        }
    }
}
