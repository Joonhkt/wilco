using Entities.Models;
using Entities.Services;

namespace Wilco.Connecteur.Identite;

/// <summary>
///     What wilco wants on a PBS server (pure core, tested): for each person, their PBS rights (<see cref="PbsIdentityRules.Acl" />)
///     from their expanded wilco rights (custom roles and object groups included), written in the "profil" field
///     of the wish; without write right on this server, no profile, hence no account. The technical account is always wanted.
/// </summary>
internal static class PbsWishBuilder
{
    public static IReadOnlyList<ProxmoxIdentityWish> Build(IEnumerable<ProxmoxPerson> people, IReadOnlyCollection<AssignmentDto> assignments,
        Func<IReadOnlyCollection<AssignmentDto>, IReadOnlyList<AccessGrant>> grantsOf, string serverId, IReadOnlyCollection<PbsLink> links)
    {
        ArgumentNullException.ThrowIfNull(people);
        ArgumentNullException.ThrowIfNull(assignments);
        ArgumentNullException.ThrowIfNull(grantsOf);
        var wishes = new List<ProxmoxIdentityWish>();
        foreach (var person in people)
        {
            var own = assignments.Where(a =>
                (a.PrincipalType == PrincipalType.Group && person.GroupIds.Contains(a.PrincipalId, StringComparer.Ordinal))
                || (a.PrincipalType == PrincipalType.User && person.DirectPrincipalId is not null && a.PrincipalId == person.DirectPrincipalId)).ToList();
            var acl = PbsIdentityRules.Acl(grantsOf(own), serverId, links);
            wishes.Add(new ProxmoxIdentityWish(person.Kind, person.ExternalId, person.Login, PbsIdentityRules.Format(acl), person.Active, person.DirectPrincipalId));
        }

        wishes.Add(SystemWish());
        return wishes;
    }

    /// <summary>The technical account of the system orders: the whole server, like the former server token.</summary>
    public static ProxmoxIdentityWish SystemWish() =>
        new(ProxmoxPersonKind.Assumed, ProxmoxIdentityRules.AssumedExternalId("wilco-systeme"), "wilco-systeme", PbsIdentityRules.Format(PbsIdentityRules.SystemAcl), true);
}
