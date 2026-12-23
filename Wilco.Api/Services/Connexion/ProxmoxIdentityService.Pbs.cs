using Entities.Models;
using Wilco.Api.Auth;
using Wilco.Connecteur.Identite;

namespace Wilco.Api.Services.Connexion;

/// <summary>What the PBS identity pass (<see cref="PbsIdentityService" />) takes from the Proxmox pass.</summary>
internal sealed partial class ProxmoxIdentityService
{
    /// <summary>
    ///     Pass run after each background pass (rights changed, sign-in, timer): the PBS identities follow the same people,
    ///     at the same pace. Set up at startup by <see cref="PbsIdentityHook" />.
    /// </summary>
    internal Func<AppUser, CancellationToken, Task>? AfterPass { get; set; }

    /// <summary>People and rights, read as for Proxmox (Graph, local accounts, directory); an incomplete read throws.</summary>
    internal async Task<(List<ProxmoxPerson> People, List<AssignmentDto> Assignments)> LoadPeopleAsync(CancellationToken ct)
    {
        // The scope by object groups (Reach) only serves Proxmox profiles: PBS reads the groups itself (AccessRules.Grants).
        var (people, assignments, _) = await LoadAsync(ct);
        return (people, assignments);
    }

    private async Task AfterPassAsync(AppUser author)
    {
        if (AfterPass is not { } after)
            return;
        try
        {
            await after(author, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _Logger.LogWarning("Identités PBS : passage arrêté ({Error})", ex.Message);
        }
    }
}
