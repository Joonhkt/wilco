using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Dashboard readings that cover an entire datacenter (N+1 capacity, node maintenance, history of a node): the API
///     only opens them to those who see this datacenter in full, and logs the refusal for the others. An operator of a single pool
///     therefore makes no call there (no "Access denied" in the audit on every display); their widget shows the same refusal, read without a call.
/// </summary>
public static class DashboardReads
{
    /// <summary>
    ///     Does the person read this datacenter in full ("See the infrastructure" on everything or on it), as the API checks it? Unreadable
    ///     rights (null): yes, the API decides.
    /// </summary>
    public static bool ReadsWholeDatacenter(IReadOnlyList<AccessGrant>? grants, string datacenterId) =>
        grants is null || AccessScope.Of(grants, Capabilities.Infrastructure).CoversDatacenter(datacenterId);

    /// <summary>Response of a reading not made, outside the rights: the message the API would have given, without a call or a logged refusal.</summary>
    public static ApiResponse<T> NotRead<T>(string datacenterName) =>
        ApiResponse<T>.Fail(ApiErrorCodes.Forbidden, string.Format(CultureInfo.CurrentCulture, Messages.Roles_Error_FunctionDenied,
            FunctionCatalog.Find(Capabilities.Infrastructure)?.Label ?? Capabilities.Infrastructure,
            string.Format(CultureInfo.CurrentCulture, Messages.Roles_Scope_Datacenter, datacenterName)));
}
