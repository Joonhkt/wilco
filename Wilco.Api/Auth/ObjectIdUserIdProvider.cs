using Entities.Models;
using Microsoft.AspNetCore.SignalR;

namespace Wilco.Api.Auth;

/// <summary>
///     SignalR: the user is identified by their Entra oid, as in arming and audit. "View as": the person viewed, so that
///     their tasks, their jobs and their arming reach the connection, never those of the admin who is looking.
/// </summary>
internal sealed class ObjectIdUserIdProvider : IUserIdProvider
{
    public string? GetUserId(HubConnectionContext connection)
    {
        var items = connection.GetHttpContext()?.Items;
        if (items is not null && items.ContainsKey(WilcoClaimsTransformation.ViewAsItem)
                              && items.TryGetValue(WilcoClaimsTransformation.AccessItem, out var seen) && seen is EffectiveAccessDto access)
            return access.PrincipalId;
        return AppUser.ResolveId(connection.User);
    }
}
