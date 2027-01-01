using System.Collections.Immutable;
using Entities.Models;
using Wilco.Contrats.Modules;

namespace Wilco.Api.LinkedModules;

/// <summary>One function that an administrator said yes to, exactly as it was shown.</summary>
/// <param name="Version">Version that was shown.</param>
/// <param name="Kind">Chosen by the administrator: the declared one, or a higher one.</param>
/// <param name="Root">Opens root: as declared, or said by the administrator.</param>
/// <param name="Digest"><see cref="Digests.OfFunction" />.</param>
public sealed record Yes(int Version, Kind Kind, bool Root, string Digest)
{
    internal Floor ToFloor() => new(Kind, Root);
}

/// <summary>The least that a function counts as.</summary>
public sealed record Floor(Kind Kind, bool Root)
{
    internal Floor With(Floor other) => new(Kind > other.Kind ? Kind : other.Kind, Root || other.Root);
}

/// <summary>What an administrator accepts with one passkey touch. It takes the place of the previous one as a whole.</summary>
/// <param name="Request">Fingerprint of the certificate request, when the link is accepted too.</param>
/// <param name="Functions">By name.</param>
/// <param name="TestPlaces">The places that count as test.</param>
public sealed record Acceptance(string? Request, IReadOnlyDictionary<string, Yes> Functions, IReadOnlyList<string> TestPlaces)
{
    public static readonly Acceptance Nothing = new(null, ImmutableDictionary<string, Yes>.Empty, []);

    /// <summary>
    ///     What the passkey signs: this certificate request if the module is not linked yet, this module, the one that it replaces, these exact functions
    ///     with the version and the kind of each, what opens root, and these test places. Nothing else is accepted.
    /// </summary>
    public string Change(Module module) => $"module-accept {module.Id} " + Digests.Of([
        "wilco-acceptance-v1", module.Id, Request ?? "", module.Invitation?.Replaces ?? "", Functions.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
        .. Functions.OrderBy(f => f.Key, StringComparer.Ordinal).SelectMany(f => (string[])
            [f.Key, f.Value.Version.ToString(System.Globalization.CultureInfo.InvariantCulture), Digests.Name(f.Value.Kind), Digests.Name(f.Value.Root), f.Value.Digest]),
        .. TestPlaces.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
    ]);
}

/// <summary>What the administrator said when adding it. For the page: the core decides nothing on it.</summary>
/// <param name="Picked">Product picked on the page; null: not made by wilco.</param>
/// <param name="Server">Where it runs, as text.</param>
/// <param name="DockerPlace">Place of the Docker module that installs it.</param>
public sealed record Origin(string? Picked, string Server, string? DockerPlace);

/// <summary>A module that is not linked yet.</summary>
/// <param name="Expires">Its token ends then, and the module leaves the list.</param>
/// <param name="Replaces">The module that it takes the place of.</param>
/// <param name="Request">Fingerprint of the certificate request, received with the declaration, once.</param>
public sealed record Invitation(DateTimeOffset Expires, string? Replaces, string? Request);

/// <summary>A module that the core knows.</summary>
/// <param name="Id">Of its certificate: a container installed again gets another one. Before the link: of its enrolment.</param>
/// <param name="Name">Chosen by the administrator, never by the module.</param>
/// <param name="Origin">Said when adding it.</param>
/// <param name="Invitation">Null once linked.</param>
/// <param name="Declared">What it says of itself now.</param>
/// <param name="Accepted">What an administrator accepted.</param>
/// <param name="Refused">Digests of the functions that nobody wants: they do not wait any more, until they change.</param>
/// <param name="Floors">Strictest choice ever accepted for each name. Never lowered, even if the function goes and comes back.</param>
/// <param name="LastContact">Null: never seen.</param>
/// <param name="LastError">Why its last hello was refused.</param>
public sealed record Module(
    string Id, string Name, Origin Origin, Invitation? Invitation, Declaration Declared, Acceptance Accepted, IReadOnlyDictionary<string, string> Refused,
    IReadOnlyDictionary<string, Floor> Floors, DateTimeOffset? LastContact = null, string? LastError = null)
{
    public bool IsLinked => Invitation is null;

    internal bool IsExpired(DateTimeOffset now) => Invitation is { } invitation && invitation.Expires <= now;

    /// <summary>What this function counts as, whatever the module says now.</summary>
    internal Floor FloorOf(Function function)
    {
        var declared = new Floor(function.Kind, function.Root);
        return Floors.TryGetValue(function.Name, out var floor) ? floor.With(declared) : declared;
    }

    internal ModuleStanding StandingOf(Function function)
    {
        var digest = Digests.OfFunction(function);
        var isKnown = Accepted.Functions.TryGetValue(function.Name, out var yes);
        if (isKnown && yes!.Digest == digest)
            return ModuleStanding.Yes;
        if (Refused.GetValueOrDefault(function.Name) == digest)
            return ModuleStanding.Refused;
        return isKnown ? ModuleStanding.Changed : ModuleStanding.New;
    }

    /// <summary>Offered ticked to the administrator: accepted already, or anything new that can be undone. Never one that was refused.</summary>
    internal bool IsTicked(Function function) =>
        StandingOf(function) is var standing && (standing == ModuleStanding.Yes || (standing != ModuleStanding.Refused && FloorOf(function).Kind != Kind.Danger));

    /// <summary>Functions, then places declared <c>test</c>, that wait for a yes.</summary>
    internal (IReadOnlyList<string> Functions, IReadOnlyList<string> TestPlaces) Waiting() =>
    (
        [.. Declared.Functions.Where(f => StandingOf(f) is ModuleStanding.New or ModuleStanding.Changed).Select(f => f.Name)],
        [.. Declared.Places.Where(p => p.Protection == Protection.Test && !Accepted.TestPlaces.Contains(p.Id, StringComparer.Ordinal)).Select(p => p.Id)]
    );
}

/// <summary>The one function, on the one place, that an order is for.</summary>
/// <param name="Module">Identifier of the module.</param>
/// <param name="ModuleName">Its name, for the texts.</param>
/// <param name="Place">Identifier of the place.</param>
/// <param name="Function">As it counts: <see cref="Floor" />.</param>
/// <param name="Protection">What is applied.</param>
public sealed record Target(string Module, string ModuleName, string Place, Function Function, Protection Protection)
{
    internal bool IsSame(Target other) =>
        (Module, Place, Protection, Function.Kind, Function.Root) == (other.Module, other.Place, other.Protection, other.Function.Kind, other.Function.Root)
        && Digests.OfFunction(Function) == Digests.OfFunction(other.Function);
}

/// <summary>Refusal of the core, by its code (<see cref="ModuleErrorCodes" />). Nothing was changed nor sent, unless the code says otherwise.</summary>
internal sealed class ModuleRefusedException(string code, string? about = null) : Exception(about is null ? code : $"{code}: {about}")
{
    public string Code { get; } = code;

    /// <summary>The place that is taken, the fault of a declaration or of an argument, the module that is not reachable.</summary>
    public string? About { get; } = about;

    /// <summary>Last contact of a module that is not reachable; null: never.</summary>
    public DateTimeOffset? Since { get; init; }

    /// <summary>Number of an order that left.</summary>
    public string? Number { get; init; }
}
