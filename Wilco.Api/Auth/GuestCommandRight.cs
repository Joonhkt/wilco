using Entities.Constants;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Auth;

/// <summary>
///     The right of a free command, asked too for what opens a VM without being a command (account, password, SSH keys and user-data of its cloud-init, folder of
///     its Docker stacks): "VM command" on this VM and, from a key, the "commands" right.
/// </summary>
internal static class GuestCommandRight
{
    /// <summary>The refusal to throw; null: the right is held. Without a request, nobody holds it.</summary>
    public static ApiException? GuestCommandRefusal(this IAccessContext access, HttpContext? request, GuestContext guest)
    {
        if (request is not null
            && !ApiTokenScopes.OpensCommands(PersonalTokenAuthenticationHandler.IsTokenRequest(request), ApiTokenScopeMap.Grants(request)))
            return ApiException.Forbidden(Messages.Error_ApiToken_Scope);
        if (request is not null && UserRoles.AnyOf(request.User, UserRoles.GuestCommand)
                                && access.Scope(Capabilities.VmCommand).CoversGuest(guest.Datacenter.Id, guest.Guest.VmId, guest.Guest.Pool))
            return null;
        return ApiException.Forbidden(F(Messages.Roles_Error_FunctionMissing, Messages.Function_VmCommand));
    }
}
