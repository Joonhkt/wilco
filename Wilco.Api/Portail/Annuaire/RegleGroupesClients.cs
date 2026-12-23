using Entities.Models;
using Entities.Validation;
using Wilco.Contrats;

namespace Wilco.Api.Portail.Annuaire;

/// <summary>Link of a group of the client directory, as kept in the database (without the display names).</summary>
public sealed record LienGroupe(string Groupe, PortalRole Role, PortalScopeType Type, string Code);

/// <summary>Person of the chosen group already in another group linked to another scope (state ⑥: the portal will ask them which one to open).</summary>
public sealed record PersonnePartagee(string Personne, string Groupe);

/// <summary>Pure rules of the client directory groups: check of a link, access pushed to the portal, carry-over of the old setting.</summary>
public static class RegleGroupesClients
{
    public const int NomMax = 256;

    /// <summary>
    ///     wilco functions that a portal role opens on a client: consultation = view, exploitation = view and act. Linking, changing or
    ///     removing a portal group is capped by them (one only gives what one has).
    /// </summary>
    public static IReadOnlyList<string> Fonctions(PortalRole role) =>
        role == PortalRole.Exploitation ? [Entities.Constants.Capabilities.ClientsView, Entities.Constants.Capabilities.ClientsOperate] : [Entities.Constants.Capabilities.ClientsView];

    /// <summary>
    ///     Reason for a refusal (key of Messages), null if the link is allowed: group identifier, role and type known, client or partner
    ///     existing, bounded name. An already linked group is modified (PUT), it is not linked twice.
    /// </summary>
    public static string? Refus(ClientDirectoryLinkRequest demande, IReadOnlySet<string> clients, IReadOnlySet<string> partenaires, bool creation, bool dejaRelie)
    {
        if (!ClientDirectoryGroupRules.IsGroupId(demande.GroupId))
            return nameof(Entities.Resources.Messages.Error_ClientGroup_Id);
        if (!Enum.IsDefined(demande.Role) || !Enum.IsDefined(demande.ScopeType))
            return nameof(Entities.Resources.Messages.Error_ClientGroup_Role);
        var existe = demande.ScopeType == PortalScopeType.Client ? clients.Contains(demande.ScopeCode) : partenaires.Contains(demande.ScopeCode);
        if (!existe)
            return nameof(Entities.Resources.Messages.Error_ClientGroup_Scope);
        if (demande.GroupName is { Length: > NomMax })
            return nameof(Entities.Resources.Messages.Error_ClientGroup_Name);
        if (creation && dejaRelie)
            return nameof(Entities.Resources.Messages.Error_ClientGroup_AlreadyLinked);
        return !creation && !dejaRelie ? nameof(Entities.Resources.Messages.Error_ClientGroup_NotFound) : null;
    }

    /// <summary>
    ///     Access pushed to the portal: a client link gives that client (if it still exists); a partner link gives each of its current
    ///     clients (a client removed from the partner leaves the portal at the next push), with the partner code. <paramref name="permis" />:
    ///     does the link hold for this client (current rights of whoever linked it); a refused client does not go out, the others remain.
    /// </summary>
    public static IReadOnlyList<AccesAnnuaire> Acces(IEnumerable<LienGroupe> liens, IReadOnlySet<string> clients, IReadOnlyDictionary<string, IReadOnlyList<string>> clientsParPartenaire,
        Func<LienGroupe, string, bool>? permis = null)
    {
        permis ??= static (_, _) => true;
        var acces = new List<AccesAnnuaire>();
        foreach (var lien in liens.OrderBy(l => l.Groupe, StringComparer.Ordinal))
        {
            var role = lien.Role == PortalRole.Exploitation ? RolePortail.Exploitation : RolePortail.Consultation;
            if (lien.Type == PortalScopeType.Client)
            {
                if (clients.Contains(lien.Code) && permis(lien, lien.Code))
                    acces.Add(new AccesAnnuaire(lien.Groupe, lien.Code, role));
            }
            else if (clientsParPartenaire.TryGetValue(lien.Code, out var siens))
            {
                acces.AddRange(siens.Where(c => clients.Contains(c) && permis(lien, c)).Order(StringComparer.Ordinal).Select(c => new AccesAnnuaire(lien.Groupe, c, role, lien.Code)));
            }
        }

        return acces;
    }

    /// <summary>
    ///     Pushed links: those of Permissions › Linked groups, plus the "client-&lt;nom&gt;" group held by wilco for each client (its portal
    ///     account); a same group also linked by hand keeps the link held by wilco (a single client, never a partner).
    /// </summary>
    public static IReadOnlyList<LienGroupe> Liens(IEnumerable<LienGroupe> manuels, IEnumerable<LienGroupe> geres)
    {
        var tenus = geres.ToList();
        var ids = tenus.Select(l => l.Groupe).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. manuels.Where(l => !ids.Contains(l.Groupe)), .. tenus];
    }

    /// <summary>
    ///     One-time carry-over of the old setting: a line with a partner becomes a partner link, without a partner a client link; one
    ///     link per group, the first one kept (the others are returned for the log).
    /// </summary>
    public static (IReadOnlyList<LienGroupe> Liens, IReadOnlyList<AccesAnnuaire> Ecartes) Reprise(IReadOnlyList<AccesAnnuaire> anciens)
    {
        var liens = new Dictionary<string, LienGroupe>(StringComparer.OrdinalIgnoreCase);
        var ecartes = new List<AccesAnnuaire>();
        foreach (var a in anciens)
        {
            var lien = a.Partenaire is { } p
                ? new LienGroupe(a.Groupe, Role(a.Role), PortalScopeType.Partner, p)
                : new LienGroupe(a.Groupe, Role(a.Role), PortalScopeType.Client, a.Client);
            if (liens.TryGetValue(a.Groupe, out var deja))
            {
                // Partner: the old format had one line per client of the partner, same link.
                if (deja != lien)
                    ecartes.Add(a);
                continue;
            }

            liens[a.Groupe] = lien;
        }

        return ([.. liens.Values], ecartes);
    }

    /// <summary>
    ///     State ⑥: people of the chosen group (identifier → name) already in another group linked to another scope; this is not a refusal.
    /// </summary>
    public static IReadOnlyList<PersonnePartagee> Partagees(IReadOnlyDictionary<string, string> membres, PortalScopeType type, string code,
        IEnumerable<(string Nom, PortalScopeType Type, string Code, IReadOnlySet<string> Membres)> autres)
    {
        var partagees = new List<PersonnePartagee>();
        foreach (var autre in autres.Where(a => a.Type != type || !string.Equals(a.Code, code, StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var (id, nom) in membres.Where(m => autre.Membres.Contains(m.Key)).OrderBy(m => m.Value, StringComparer.CurrentCulture))
            {
                if (partagees.All(p => p.Personne != nom))
                    partagees.Add(new PersonnePartagee(nom, autre.Nom));
            }
        }

        return partagees;
    }

    private static PortalRole Role(RolePortail role) => role == RolePortail.Exploitation ? PortalRole.Exploitation : PortalRole.Consultation;
}
