using System.Buffers.Text;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Tunnel;
using Wilco.Contrats.Modules;

namespace Wilco.Api.LinkedModules;

/// <summary>
///     Enrolment, acceptance and removal of the modules. <see cref="Enrolments" /> says whose certificate opens a tunnel, <see cref="Hub" /> what may be asked
///     through it. Both must know a module: one that only one of them knows can do nothing.
/// </summary>
/// <param name="enrolments">Those of the modules, in a file of their own.</param>
/// <param name="hub">The modules and their tunnels.</param>
internal sealed class ModuleLinks(ServiceEnrolement enrolments, ModuleHub hub)
{
    // Longest declaration read, in base64.
    private const int _LongestDeclaration = 1024 * 1024;

    public ServiceEnrolement Enrolments => enrolments;

    public ModuleHub Hub => hub;

    /// <summary>Token for a new module, or for the one that takes the place of <paramref name="replaces" />.</summary>
    public async Task<(EnrolementConnecteur Enrolment, string Token)> InviteAsync(string name, Origin origin, string? replaces, string by, CancellationToken ct)
    {
        var invited = enrolments.Invite(name, by);
        await OrRevokeAsync(invited.Enrolment.Id,
            () => hub.ChangeAsync(registry => registry.Invite(invited.Enrolment.Id, name, origin, invited.Enrolment.Expire, replaces), ct));
        return invited;
    }

    /// <summary>
    ///     Request of a module, with the exact bytes of its declaration: the code to compare covers them. Null: not a token that waits, without a reason.
    /// </summary>
    public async Task<(string Id, ReponseDemande Answer)?> RequestAsync(string? token, string? request, string? declaration, CancellationToken ct)
    {
        var bytes = declaration is { Length: <= _LongestDeclaration } && Base64Url.IsValid(declaration) && !declaration.Contains('=', StringComparison.Ordinal)
            ? Base64Url.DecodeFromChars(declaration)
            : null;
        if (bytes is null || ModuleJson.Read<Declaration>(bytes) is not { } declared)
            throw new ModuleRefusedException(ModuleErrorCodes.BadDeclaration, "not readable");
        if (enrolments.RequestModule(token, request, (key, authority) => Digests.LinkCode(key, authority, bytes)) is not { } requested)
            return null;
        await OrRevokeAsync(requested.Id, () => hub.ChangeAsync(registry => registry.Propose(requested.Id, TextRules.Sha256Hex(request!), declared), ct));
        return requested;
    }

    /// <summary>Certificate, once a person accepted. <paramref name="reach" />: what the module reaches meanwhile, shown only.</summary>
    public async Task<ReponseRetrait> PickUpAsync(string? ticket, IReadOnlyDictionary<string, bool> reach, CancellationToken ct)
    {
        if (enrolments.Awaiting(ticket) is { } id)
            await hub.ToldReachAsync(id, reach, ct);
        return enrolments.Retirer(ticket);
    }

    /// <summary>
    ///     Links an invited module with the functions that were chosen, after its signature. <paramref name="code" />: the one that the person compared. Gives
    ///     its new identifier.
    /// </summary>
    public async Task<string> LinkAsync(string id, string? code, Acceptance acceptance, string by, CancellationToken ct)
    {
        await hub.CheckAcceptanceAsync(id, acceptance, ct);
        var replaces = ((await hub.FindAsync(id, ct)).Module.Invitation ?? throw new ModuleRefusedException(ModuleErrorCodes.NotWaiting)).Replaces;
        var linked = enrolments.LinkModule(id, code, by) ?? throw new ModuleRefusedException(ModuleErrorCodes.NotWaiting);
        await OrRevokeAsync(linked.Id, () => hub.LinkAsync(id, linked.Id, acceptance, ct));
        // Not known to the modules any more: it could not come back meanwhile.
        if (replaces is not null)
            enrolments.Revoquer(replaces);
        return linked.Id;
    }

    /// <summary>Removes a module, or gives up an invitation. Its certificate first: whatever fails next, it is not admitted any more.</summary>
    public async Task<Module> RemoveAsync(string id)
    {
        try
        {
            enrolments.Revoquer(id);
        }
        catch
        {
            // Its file is not written: it leaves the list all the same, and the error is told.
            await hub.RemoveAsync(id, CancellationToken.None);
            throw;
        }

        return await hub.RemoveAsync(id, CancellationToken.None);
    }

    // What the modules refuse leaves no certificate behind.
    private async Task OrRevokeAsync(string id, Func<Task> change)
    {
        try
        {
            await change();
        }
        catch
        {
            enrolments.Revoquer(id);
            throw;
        }
    }
}
