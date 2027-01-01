using System.Collections.Immutable;
using System.Globalization;
using Entities.Models;
using Wilco.Connecteur.Tunnel;
using Wilco.Contrats.Modules;

namespace Wilco.Api.LinkedModules;

/// <summary>
///     The list of the modules and its rules. Nothing here waits, sends or writes. A refusal is a <see cref="ModuleRefusedException" />: the changes are made
///     on a copy (<see cref="Copy" />), so that it leaves nothing half done.
/// </summary>
internal sealed class Registry
{
    private readonly SortedDictionary<string, Module> _Modules = new(StringComparer.Ordinal);
    private readonly string? _OwnHost;

    /// <summary>As it was kept: already judged when it was written.</summary>
    /// <param name="modules">The whole list.</param>
    /// <param name="ownHost">Place of the host that runs wilco. Null or empty: not known, so any place may be this one.</param>
    public Registry(IEnumerable<Module> modules, string? ownHost)
    {
        foreach (var module in modules)
            _Modules.Add(module.Id, module);
        _OwnHost = string.IsNullOrWhiteSpace(ownHost) ? null : ownHost.Trim();
    }

    public IReadOnlyCollection<Module> All => _Modules.Values;

    public Registry Copy() => new(_Modules.Values, _OwnHost);

    public Module? Known(string id) => _Modules.GetValueOrDefault(id);

    public Module Find(string id) => Known(id) ?? throw new ModuleRefusedException(ModuleErrorCodes.Unknown);

    /// <summary>What was heard from a module.</summary>
    public void Note(string id, DateTimeOffset contact, string? error) => Put(Find(id) with { LastContact = contact, LastError = error });

    /// <summary>A name that a new module may take. <paramref name="but" />: the module that it replaces, whose name it keeps.</summary>
    public void CheckName(string name, string? but)
    {
        var isPlain = name.Length > 0 && name.Trim() == name && Plain(name, ModuleContract.LongestLabel) == name;
        if (!isPlain || All.Any(m => m.Id != but && string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new ModuleRefusedException(ModuleErrorCodes.BadName);
    }

    /// <summary>Module that is expected: its token was given, it has declared nothing and may do nothing.</summary>
    public void Invite(string id, string name, Origin origin, DateTimeOffset expires, string? replaces)
    {
        var old = replaces is null ? null : Linked(replaces);
        name = old?.Name ?? name;
        CheckName(name, replaces);
        if (!IsId(id) || _Modules.ContainsKey(id) || !IsNamed(origin.Picked) || !IsNamed(origin.DockerPlace))
            throw new ModuleRefusedException(ModuleErrorCodes.BadIdentifier);
        // One at a time takes the place of a module.
        foreach (var other in All.Where(m => replaces is not null && m.Invitation?.Replaces == replaces).ToList())
            _Modules.Remove(other.Id);
        Put(new Module(id, name, origin with { Server = Plain(origin.Server, ModuleContract.LongestLabel) }, new Invitation(expires, replaces, null), Declaration.Empty,
            Acceptance.Nothing, ImmutableDictionary<string, string>.Empty, old?.Floors ?? ImmutableDictionary<string, Floor>.Empty));
    }

    /// <summary>The certificate request of an invited module, with what it declares: both are accepted together, so both come together. Once.</summary>
    public void Propose(string id, string request, Declaration declaration)
    {
        if (Find(id).Invitation is not { Request: null } invitation)
            throw new ModuleRefusedException(ModuleErrorCodes.NotWaiting);
        SetDeclaration(id, declaration, invitation.Replaces);
        Put(Find(id) with { Invitation = invitation with { Request = request } });
    }

    /// <summary>
    ///     Links an invited module under the identifier of its certificate, with the functions that were chosen. The one that it replaces is gone; the kinds
    ///     that were raised for it stay.
    /// </summary>
    public void Link(string id, string certified, Acceptance acceptance)
    {
        CheckAcceptance(id, acceptance);
        if (!IsId(certified) || (certified != id && _Modules.ContainsKey(certified)))
            throw new ModuleRefusedException(ModuleErrorCodes.BadIdentifier);
        var module = Find(id);
        if (module.Invitation is not { } invitation)
            throw new ModuleRefusedException(ModuleErrorCodes.NotWaiting);
        var old = invitation.Replaces is { } replaces ? Remove(replaces) : null;
        Remove(id);
        Put(module with { Id = certified, Invitation = null, Floors = old?.Floors ?? ImmutableDictionary<string, Floor>.Empty });
        KeepAcceptance(certified, acceptance);
    }

    public Module Remove(string id)
    {
        var module = Find(id);
        _Modules.Remove(id);
        return module;
    }

    /// <summary>The invited modules whose token is over leave the list.</summary>
    public void ForgetExpired(DateTimeOffset now)
    {
        foreach (var module in All.Where(m => m.IsExpired(now)).ToList())
            _Modules.Remove(module.Id);
    }

    /// <summary>
    ///     Declaration of a linked module, in its hello. A proposal: refused as a whole at its first fault, the previous one then stays. Nothing is accepted
    ///     here.
    /// </summary>
    public void Declare(string id, Declaration declaration)
    {
        Linked(id);
        SetDeclaration(id, declaration, null);
    }

    /// <summary>Is this exactly what waits at this very moment, with no kind lowered? Asked before the signature, and again when it is kept.</summary>
    public void CheckAcceptance(string id, Acceptance acceptance)
    {
        var module = Find(id);
        // Without its request, there is nothing to accept yet.
        if (module.Invitation is { Request: null })
            throw new ModuleRefusedException(ModuleErrorCodes.NotWaiting);
        if (acceptance.Request != module.Invitation?.Request)
            throw new ModuleRefusedException(ModuleErrorCodes.DeclarationChanged);
        // Another module may have taken a place since the request.
        var replaces = module.Invitation?.Replaces;
        if (!module.IsLinked)
            CheckPlaces(module.Declared.Places, replaces);
        // The kinds of the module that it replaces hold for it too.
        var old = replaces is null ? null : Find(replaces);
        foreach (var (name, yes) in acceptance.Functions)
        {
            var declared = module.Declared.Functions.FirstOrDefault(f => f.Name == name && f.Version == yes.Version && Digests.OfFunction(f) == yes.Digest)
                           ?? throw new ModuleRefusedException(ModuleErrorCodes.DeclarationChanged);
            var least = module.FloorOf(declared);
            if (old is not null)
                least = least.With(old.FloorOf(declared));
            if (yes.ToFloor().With(least) != yes.ToFloor())
                throw new ModuleRefusedException(ModuleErrorCodes.KindLowered);
        }

        if (!acceptance.TestPlaces.All(place => IsTest(module.Declared, place)))
            throw new ModuleRefusedException(ModuleErrorCodes.DeclarationChanged);
    }

    /// <summary>For a linked module: new or changed functions, or another choice.</summary>
    public void Accept(string id, Acceptance acceptance)
    {
        Linked(id);
        CheckAcceptance(id, acceptance);
        KeepAcceptance(id, acceptance);
    }

    /// <summary>Takes functions out of what waits, by their digests. It opens nothing and takes nothing away.</summary>
    public void Refuse(string id, IReadOnlyDictionary<string, string> functions)
    {
        var module = Find(id);
        foreach (var (name, digest) in functions)
        {
            var declared = module.Declared.Functions.FirstOrDefault(f => f.Name == name && Digests.OfFunction(f) == digest)
                           ?? throw new ModuleRefusedException(ModuleErrorCodes.DeclarationChanged);
            if (module.StandingOf(declared) == ModuleStanding.Yes)
                throw new ModuleRefusedException(ModuleErrorCodes.NotWaiting);
        }

        var refused = new Dictionary<string, string>(module.Refused);
        foreach (var (name, digest) in functions)
            refused[name] = digest;
        Put(module with { Refused = refused });
    }

    /// <summary>Production unless the module says <c>test</c>, an administrator accepted it, and it is not the host that runs wilco.</summary>
    public Protection ProtectionOf(Module module, string place) =>
        _OwnHost is not null && _OwnHost != place && module.Accepted.TestPlaces.Contains(place, StringComparer.Ordinal) ? Protection.Test : Protection.Production;

    /// <summary>
    ///     The function that may be asked on this place, if it was accepted as it is now. For <see cref="ModuleContract.IsOfModule" />, the place is the identifier
    ///     of the module, and only it: another module with a place of this name would receive its secrets.
    /// </summary>
    public Target TargetOf(string place, string function)
    {
        var isOfModule = ModuleContract.IsOfModule(function);
        var module = All.FirstOrDefault(m => m.IsLinked && (isOfModule ? m.Id == place : m.Declared.Places.Any(p => p.Id == place))) ?? throw new ModuleRefusedException(ModuleErrorCodes.UnknownPlace);
        var declared = module.Declared.Functions.FirstOrDefault(f => f.Name == function) ?? throw new ModuleRefusedException(ModuleErrorCodes.UnknownFunction);
        if (module.StandingOf(declared) != ModuleStanding.Yes)
            throw new ModuleRefusedException(ModuleErrorCodes.NotAccepted);
        var floor = module.FloorOf(declared);
        return new Target(module.Id, module.Name, place, declared with { Kind = floor.Kind, Root = floor.Root },
            isOfModule ? Protection.Production : ProtectionOf(module, place));
    }

    /// <summary>A text of a module as wilco shows it: one line, nothing hidden, cut at <paramref name="most" /> characters.</summary>
    public static string Plain(string text, int most)
    {
        var runes = text.EnumerateRunes().Where(r => !IsHidden(r)).Take(most + 1).ToList();
        return string.Concat(runes.Count > most ? runes.Take(most - 1).Select(r => r.ToString()).Append("…") : runes.Select(r => r.ToString()));
    }

    // Characters that nobody sees and that change how the others are read.
    private static bool IsHidden(System.Text.Rune rune) =>
        System.Text.Rune.GetUnicodeCategory(rune) == UnicodeCategory.Control
        || rune.Value is >= 0x200B and <= 0x200F or >= 0x202A and <= 0x202E or >= 0x2060 and <= 0x206F or 0xFEFF;

    private static bool IsId(string id) => CertificatsTunnel.IdValide(id);

    private static bool IsNamed(string? name) => name is null || ModuleContract.IsName(name);

    private static bool IsTest(Declaration declaration, string place) => declaration.Places.Any(p => p.Id == place && p.Protection == Protection.Test);

    private void Put(Module module) => _Modules[module.Id] = module;

    private Module Linked(string id) => Find(id) is { IsLinked: true } module ? module : throw new ModuleRefusedException(ModuleErrorCodes.NotWaiting);

    // Only the linked modules hold their places.
    private void CheckPlaces(IReadOnlyList<Place> places, params ReadOnlySpan<string?> but)
    {
        foreach (var module in _Modules.Values)
        {
            if (module.IsLinked && !but.Contains(module.Id) && places.FirstOrDefault(p => module.Declared.Places.Any(q => q.Id == p.Id)) is { } taken)
                throw new ModuleRefusedException(ModuleErrorCodes.PlaceTaken, taken.Id);
        }
    }

    private void SetDeclaration(string id, Declaration declaration, string? replaces)
    {
        if (declaration.Fault() is { } fault)
            throw new ModuleRefusedException(ModuleErrorCodes.BadDeclaration, fault);
        CheckPlaces(declaration.Places, id, replaces);
        var module = Find(id);
        var names = declaration.Functions.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        // Gone is gone: declared again one day, it waits as a new one. The digest of a changed one stays, the module may go back to it.
        Put(module with
        {
            Accepted = module.Accepted with
            {
                Functions = module.Accepted.Functions.Where(f => names.Contains(f.Key)).ToDictionary(),
                TestPlaces = [.. module.Accepted.TestPlaces.Where(p => IsTest(declaration, p))]
            },
            Refused = module.Refused.Where(f => names.Contains(f.Key)).ToDictionary(),
            Declared = declaration with
            {
                Maker = Plain(declaration.Maker, ModuleContract.LongestLabel),
                Version = Plain(declaration.Version, ModuleContract.LongestLabel),
                Places = [.. declaration.Places.Select(p => p with { Label = Plain(p.Label, ModuleContract.LongestLabel) })]
            }
        });
    }

    private void KeepAcceptance(string id, Acceptance acceptance)
    {
        var module = Find(id);
        var floors = new Dictionary<string, Floor>(module.Floors);
        // Never lower than before: this was just checked.
        foreach (var (name, yes) in acceptance.Functions)
            floors[name] = yes.ToFloor();
        Put(module with
        {
            Accepted = acceptance with { TestPlaces = [.. acceptance.TestPlaces.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)] },
            Refused = module.Refused.Where(f => !acceptance.Functions.ContainsKey(f.Key)).ToDictionary(),
            Floors = floors
        });
    }
}
