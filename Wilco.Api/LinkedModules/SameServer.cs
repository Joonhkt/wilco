using Entities.Models;

namespace Wilco.Api.LinkedModules;

internal enum Sameness
{
    /// <summary>Nothing says so, nor the contrary: a person compares.</summary>
    Unproven,
    Same,
    Other
}

/// <summary>What tells a PBS from another; null: not read.</summary>
/// <param name="Certificate">Fingerprint of the one that it serves.</param>
/// <param name="Stores">Names of its datastores.</param>
internal sealed record PbsSigns(string? Certificate, IReadOnlySet<string>? Stores);

/// <summary>
///     Is what wilco reads on a server what a module reads at a place, at the same moment? Only signs that no two servers share prove it; two accounts may see
///     more or less of one server, so only lists without anything in common prove the contrary.
/// </summary>
internal static class SameServer
{
    /// <summary>For signs that no two servers share, such as the containers of a Docker host.</summary>
    public static Sameness Of(IReadOnlySet<string>? here, IReadOnlySet<string>? there) =>
        here is not { Count: > 0 } || there is not { Count: > 0 } ? Sameness.Unproven
        : here.SetEquals(there) ? Sameness.Same
        : here.Overlaps(there) ? Sameness.Unproven : Sameness.Other;

    /// <summary>Two PBS often name their datastores alike: the certificate must be the same too.</summary>
    public static Sameness OfPbs(PbsSigns here, PbsSigns there)
    {
        var isRead = here.Certificate is not null && there.Certificate is not null;
        if (isRead && !string.Equals(here.Certificate, there.Certificate, StringComparison.OrdinalIgnoreCase))
            return Sameness.Other;
        return Of(here.Stores, there.Stores) is var stores && stores == Sameness.Same && !isRead ? Sameness.Unproven : stores;
    }

    /// <summary>Sites and where they go; the same names that go elsewhere may be another proxy.</summary>
    public static Sameness OfSites(IReadOnlyList<ReverseProxySiteDto>? here, IReadOnlyList<ReverseProxySiteDto>? there) =>
        Of(Names(here), Names(there)) is var names && names == Sameness.Same && Of(Ways(here), Ways(there)) != Sameness.Same ? Sameness.Unproven : names;

    private static HashSet<string>? Names(IReadOnlyList<ReverseProxySiteDto>? sites) => sites?.SelectMany(s => s.OtherHosts.Prepend(s.Host)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static HashSet<string>? Ways(IReadOnlyList<ReverseProxySiteDto>? sites) =>
        sites?.Select(s => $"{s.Host} {string.Join(' ', s.Targets.Order(StringComparer.Ordinal))}").ToHashSet(StringComparer.OrdinalIgnoreCase);
}
