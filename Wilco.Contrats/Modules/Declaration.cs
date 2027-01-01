using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Wilco.Contrats.Modules;

/// <summary>Contract 3: what a module declares, receives and answers. The core knows no path, no format and no name of a service.</summary>
public static class ModuleContract
{
    /// <summary>In the hello and in each order. The contract of the connectors has its own number.</summary>
    public const int Number = 3;

    public const int MostFunctions = 128;
    public const int MostParameters = 16;
    public const int MostPlaces = 64;

    /// <summary>In bytes, as every length of the contract.</summary>
    public const int LongestLabel = 80;

    public const int LongestName = 64;

    /// <summary>Longest text of a parameter, whatever the module declares.</summary>
    public const int LongestText = 512 * 1024;

    public const int LongestSeconds = 120;

    /// <summary>The core takes a signed scope back: never declared.</summary>
    public const string Revoke = "scope.revoke";

    /// <summary>The core tells every active passkey: never declared. After the first list of a module, a new one waits until somebody trusts it on its server.</summary>
    public const string AnnouncePasskeys = "passkey.announce";

    /// <summary>The core takes a passkey away: never declared. The last one of an administrator stays.</summary>
    public const string RemovePasskey = "passkey.remove";

    /// <summary>The certificate or the host key shown at an address, before a person adds it.</summary>
    public const string ProbePlace = "place.probe";

    public const string AddPlace = "place.add";

    /// <summary>Changes a place of the module; the arguments that it leaves empty are taken away.</summary>
    public const string ChangePlace = "place.change";

    public const string RemovePlace = "place.remove";

    /// <summary>Lowercase words joined by <c>.</c> or <c>-</c>: the only form of a name of function, parameter or place.</summary>
    public static bool IsName(string? text) =>
        text is { Length: > 0 and <= LongestName } && text.Split('.', '-').All(word => word.Length > 0 && word.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c)));

    /// <summary>Functions about the module itself, for the servers given from wilco: their place is its identifier. Never for an API key.</summary>
    public static bool IsOfModule(string function) => function is ProbePlace or AddPlace or ChangePlace or RemovePlace;

    internal static bool IsReserved(string name) => name is Revoke or AnnouncePasskeys or RemovePasskey;

    internal static int Bytes(string text) => Encoding.UTF8.GetByteCount(text);

    internal static bool IsLabel(string? text) => !string.IsNullOrWhiteSpace(text) && Bytes(text) <= LongestLabel && !text.Any(char.IsControl);
}

/// <summary>From the least to the most dangerous.</summary>
[JsonConverter(typeof(NameConverter<Kind>))]
public enum Kind
{
    Read,

    /// <summary>Armed. A read that returns contents (files, environment, keys) or a terminal is a change.</summary>
    Change,

    /// <summary>Armed, and cannot be undone.</summary>
    Danger
}

[JsonConverter(typeof(NameConverter<Protection>))]
public enum Protection
{
    Test,
    Production
}

/// <summary>Shape of a result.</summary>
[JsonConverter(typeof(NameConverter<Shape>))]
public enum Shape
{
    Values,
    Table,
    Text,

    /// <summary>Lines.</summary>
    Log,

    /// <summary>Both ways: always armed.</summary>
    Terminal,

    /// <summary>Offered as a download.</summary>
    File
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(Text), "text")]
[JsonDerivedType(typeof(Number), "number")]
[JsonDerivedType(typeof(YesNo), "yes-no")]
[JsonDerivedType(typeof(Choice), "choice")]
[JsonDerivedType(typeof(Secret), "secret")]
public abstract record Accepts
{
    // Max: In bytes.
    public sealed record Text(int Max) : Accepts;

    public sealed record Number(long Min, long Max) : Accepts;

    public sealed record YesNo : Accepts;

    public sealed record Choice(IReadOnlyList<string> Values) : Accepts;

    /// <summary>Never kept nor shown by the core: sent once, in the order.</summary>
    public sealed record Secret(int Max) : Accepts;
}

public sealed record Parameter(string Name, Accepts Accepts, bool Optional = false);

// Version: Goes up when the parameters, the result or the effect change.
// Seconds: Longest time before an answer: a longer work answers <c>started</c>.
// Root: Opens root: a command, a console, a script, a password. Only with the passkey of a person, never for an API key.
// Keys: False: never for an API key. Absent: as true.
public sealed record Function(
    string Name, int Version, Kind Kind, int Seconds, IReadOnlyList<Parameter> Parameters, Shape Result, bool Root = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Keys = null)
{
    /// <summary>Judges the arguments: nothing missing, nothing more, each within its limits. The fault names the parameter, never its value; null: sound.</summary>
    public string? FaultOf(IReadOnlyDictionary<string, JsonElement> arguments)
    {
        if (arguments.Keys.FirstOrDefault(name => Parameters.All(p => p.Name != name)) is { } unknown)
            return $"unknown argument {ModuleJson.Quoted(unknown)}";
        var bad = Parameters.FirstOrDefault(p => !(arguments.TryGetValue(p.Name, out var value) ? Fits(p.Accepts, value) || IsTakenAway(p, value) : p.Optional));
        return bad is null ? null : $"argument {bad.Name}: missing or out of its limits";
    }

    // What is given empty to a place that changes is taken away, whatever its type.
    private bool IsTakenAway(Parameter parameter, JsonElement value) =>
        Name == ModuleContract.ChangePlace && parameter.Optional && ModuleJson.TextOf(value) is { Length: 0 };

    private static bool Fits(Accepts accepts, JsonElement value) => accepts switch
    {
        Accepts.Text { Max: var max } => FitsText(value, max),
        Accepts.Secret { Max: var max } => FitsText(value, max),
        // Written in one way only, as in its digest: neither 1.0 nor -0.
        Accepts.Number { Min: var min, Max: var max } => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)
            && number >= min && number <= max && value.GetRawText() == ModuleJson.Text(number),
        Accepts.YesNo => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        Accepts.Choice { Values: var values } => ModuleJson.TextOf(value) is { } text && values.Contains(text, StringComparer.Ordinal),
        _ => false
    };

    private static bool FitsText(JsonElement value, int max) =>
        ModuleJson.TextOf(value) is { } text && ModuleContract.Bytes(text) <= max && !text.Contains('\0', StringComparison.Ordinal);
}

/// <summary>A server that the module reaches. The core never knows its address.</summary>
public sealed record Place(string Id, string Label, Protection Protection);

/// <summary>First message of a module.</summary>
// Contracts: Every contract that it speaks.
public sealed record Hello(IReadOnlyList<int> Contracts, Declaration Declaration);

/// <summary>All that a module says of itself. The person who links it compares a code that covers these very bytes.</summary>
// Product: Gives an icon and a family, never a right.
public sealed record Declaration(string Product, string Maker, string Version, IReadOnlyList<Place> Places, IReadOnlyList<Function> Functions)
{
    public static readonly Declaration Empty = new("", "", "", [], []);

    /// <summary>The first fault refuses the whole declaration; null: sound.</summary>
    public string? Fault()
    {
        if (!ModuleContract.IsName(Product))
            return $"product {ModuleJson.Quoted(Product)}: bad name";
        if (!ModuleContract.IsLabel(Maker) || !ModuleContract.IsLabel(Version))
            return $"product {Product}: bad maker or version";
        if (Places.Count > ModuleContract.MostPlaces || Functions.Count > ModuleContract.MostFunctions)
            return "too many places or functions";
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var place in Places)
        {
            if (!ModuleContract.IsName(place?.Id) || !seen.Add(place!.Id))
                return $"place {ModuleJson.Quoted(place?.Id)}: bad or repeated identifier";
            if (!ModuleContract.IsLabel(place.Label))
                return $"place {place.Id}: bad label";
        }

        seen.Clear();
        foreach (var function in Functions)
        {
            var why = function is null || !ModuleContract.IsName(function.Name) || ModuleContract.IsReserved(function.Name) || !seen.Add(function.Name)
                ? "bad or repeated name"
                : FaultOf(function);
            if (why is not null)
                return $"function {ModuleJson.Quoted(function?.Name)}: {why}";
        }

        return null;
    }

    private static string? FaultOf(Function function)
    {
        if (function.Version < 1 || function.Seconds is < 1 or > ModuleContract.LongestSeconds)
            return "bad version or duration";
        if (function is { Result: Shape.Terminal, Kind: Kind.Read })
            return "a terminal is never a read";
        if (function is { Root: true, Kind: Kind.Read })
            return "what opens root is never a read";
        if (function.Parameters.Count > ModuleContract.MostParameters)
            return "too many parameters";
        var names = new HashSet<string>(StringComparer.Ordinal);
        return function.Parameters.All(p => p is not null && ModuleContract.IsName(p.Name) && names.Add(p.Name) && IsSound(p.Accepts)) ? null : "bad parameter";
    }

    private static bool IsSound(Accepts accepts) => accepts switch
    {
        Accepts.Text { Max: var max } => max is >= 1 and <= ModuleContract.LongestText,
        Accepts.Secret { Max: var max } => max is >= 1 and <= ModuleContract.LongestText,
        Accepts.Number { Min: var min, Max: var max } => min <= max,
        Accepts.YesNo => true,
        Accepts.Choice { Values: var values } => values.Count > 0 && values.All(v => v is not null && ModuleContract.Bytes(v) <= ModuleContract.LongestLabel),
        _ => false
    };
}

/// <summary>State of the service of one place.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "state")]
[JsonDerivedType(typeof(Up), "up")]
[JsonDerivedType(typeof(Down), "down")]
[JsonDerivedType(typeof(NeedsSecret), "needs-secret")]
public abstract record Health
{
    public sealed record Up(string? Version = null) : Health;

    /// <summary>The module answers, its service does not. Plain text, without a secret.</summary>
    public sealed record Down(string Why) : Health;

    /// <summary>Names of the secrets to set on the module, never a value.</summary>
    public sealed record NeedsSecret(IReadOnlyList<string> Missing) : Health;
}

/// <summary>The proof that a module asks on a production, set on its own server: it refuses the other one. The core reads it, and never chooses it.</summary>
[JsonConverter(typeof(NameConverter<ProofBy>))]
public enum ProofBy
{
    /// <summary>The arming that the core judged: <see cref="Modules.Proof.Armed" />.</summary>
    Core,

    /// <summary>The passkey of a person: <see cref="Modules.Proof.Signed" />.</summary>
    Passkey
}

/// <summary>Answer to a question about the health: one state for each place, and the proof that the module asks.</summary>
// Passkeys: Absent: this module says nothing of them.
public sealed record AllHealth(
    IReadOnlyDictionary<string, Health> Places, ProofBy Proof,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ShownPasskeys? Passkeys = null);

/// <summary>Whom a module trusts, to compare with the list of the core.</summary>
// Fixed: The list is a file of the administrator, which no order changes.
// Waiting: Announced by the core, and worth nothing until somebody trusts them on the server of the module.
public sealed record ShownPasskeys(bool Fixed, IReadOnlyList<ShownPasskey> Trusted, IReadOnlyList<ShownPasskey> Waiting);

// Fingerprint: <see cref="Digests.OfPasskey" />.
public sealed record ShownPasskey(string Id, string Person, string Name, bool Admin, string Fingerprint);
