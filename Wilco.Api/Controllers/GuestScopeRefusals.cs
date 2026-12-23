using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Localization;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     VMs of a group action refused by the scope (<see cref="IInfraScope.SplitAsync" />): their audit trace and the response when
///     none is allowed, the same for all group actions (VMs, moves, updates).
/// </summary>
internal static class GuestScopeRefusals
{
    /// <summary>
    ///     Each refused VM (out of scope, or missing function) leaves a trace, like a single access refusal; beyond the limit
    ///     of a group action ("operations.actions-groupees.max-vm"), a single line counting the refusals (the log is not flooded).
    /// </summary>
    public static async Task TraceAsync(this IAuditService audit, AppUser user, HttpRequest request, string function, IReadOnlyList<BulkPowerItemResult> refused)
    {
        var label = FunctionCatalog.Find(function)?.Label ?? function;
        var max = request.HttpContext.RequestServices.GetService<ISettingsService>() is { } settings
            ? settings.GetInteger(OperationsSettings.BulkMaxTargets)
            : long.MaxValue;
        if (refused.Count > max)
        {
            await audit.LogAsync(user, AuditActions.AccessDenied, AuditEntityTypes.Security, $"{request.Method} {request.Path}",
                new AuditContext { Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_GuestsRefused), label, refused.Count) });
            return;
        }

        foreach (var item in refused)
        {
            await audit.LogAsync(user, AuditActions.AccessDenied, AuditEntityTypes.Security, $"{request.Method} {request.Path}",
                new AuditContext { EntityName = item.Name, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_GuestRefused), label, item.VmId, item.DatacenterId, item.Error?.Message) });
        }
    }

    /// <summary>
    ///     No VM of the node allowed (I/O load, RAM reduction): invisible VMs count as absent, never their number (security);
    ///     only the refusal of a visible VM or of a silent datacenter is named, otherwise the node is not found.
    /// </summary>
    public static ApiException NodeDenied(IReadOnlyList<BulkPowerItemResult> refused)
    {
        var shown = refused.Where(r => r.Error?.Code != ApiErrorCodes.NotFound).ToList();
        return shown.Count > 0 ? Denied(shown) : ApiException.NotFound(Messages.NewVm_Error_NodeNotFound);
    }

    /// <summary>
    ///     No VM allowed: same response as for a single VM (403 if one is visible without the function, otherwise the refusal of the first: 404 if
    ///     it is not visible, 503 if its datacenter does not respond).
    /// </summary>
    public static ApiException Denied(IReadOnlyList<BulkPowerItemResult> refused)
    {
        var denied = refused.Select(r => r.Error).FirstOrDefault(e => e?.Code == ApiErrorCodes.Forbidden) ?? refused[0].Error!;
        return new ApiException(denied.Code, denied.Message, denied.Code switch
        {
            ApiErrorCodes.Forbidden => StatusCodes.Status403Forbidden,
            ApiErrorCodes.NotFound => StatusCodes.Status404NotFound,
            _ => StatusCodes.Status503ServiceUnavailable
        }, denied.TechnicalDetails, denied.Context);
    }
}
