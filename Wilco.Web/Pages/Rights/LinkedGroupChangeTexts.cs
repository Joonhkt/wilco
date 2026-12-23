using Entities.Models;
using Entities.Services;
using static Entities.Localization.Text;

namespace Wilco.Pages.Rights;

/// <summary>
///     What a linked group changes for a person, in plain words: shared by "Link a group" and the "What it changes" window of a changed role
///     or scope (effective rights computed by the API, like "Test an account").
/// </summary>
internal static class LinkedGroupChangeTexts
{
    /// <summary>What the person loses (a role, otherwise a place), otherwise what they gain.</summary>
    public static string Status(LinkedGroupChangePersonDto person, Func<string, string> roleName, IReadOnlyList<DatacenterRef> datacenters)
    {
        var items = Words.List([.. person.Roles.Select(roleName), .. person.Places.Select(p => PlaceLabel(p, datacenters))]);
        return person.Kind switch
        {
            RightsChangeKind.Blocked => items.Length > 0 ? T("perd {0}", items) : T("n'avait aucun droit"),
            RightsChangeKind.AlreadyBlocked => T("déjà bloquée"),
            RightsChangeKind.Unblocked => T("n'est plus bloquée"),
            RightsChangeKind.Loses => T("perd {0}", items),
            RightsChangeKind.LosesSome => T("perd une partie de ses droits"),
            RightsChangeKind.Gains => T("obtient {0}", items),
            RightsChangeKind.GainsSome => T("obtient d'autres droits"),
            _ => T("rien ne change")
        };
    }

    private static string PlaceLabel(AccessPlace place, IReadOnlyList<DatacenterRef> datacenters) => place.ScopeType switch
    {
        ScopeType.Labo => T("Labo"),
        ScopeType.Datacenter => datacenters.FirstOrDefault(d => d.Id == place.ScopeId)?.Name ?? place.Label,
        _ => place.Label
    };
}
