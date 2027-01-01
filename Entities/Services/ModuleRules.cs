using System.Text.Json;
using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Colour and shape of a state: each has its own shape, never the colour alone.</summary>
public enum ModuleTone
{
    Good,
    Waiting,
    Warning,
    Bad
}

/// <summary>What the list offers on a module, one at most.</summary>
public enum ModuleGesture
{
    None,
    Accept,
    Cancel,
    See,
    Recheck,
    Restart
}

public sealed record ModuleStatus(ModuleTone Tone, string Label, string? Detail = null, ModuleGesture Gesture = ModuleGesture.None);

public sealed record ModuleKindText(ModuleKind Kind, string Icon, string Label, string Note);

/// <summary>A function on the acceptance screen: ticked or not, its kind only raised.</summary>
public sealed class ModuleChoice(ModuleFunctionDto function)
{
    public ModuleFunctionDto Function { get; } = function;
    public bool Ticked { get; set; } = function.Ticked;
    public ModuleKind Kind { get; set; } = function.Kind;
}

/// <summary>What the pages say of a module. A module that is off and a service that is down are two things.</summary>
public static class ModuleRules
{
    /// <summary>Accepted, and it takes the word of the core for a change in production.</summary>
    public static bool WithoutPasskey(ModuleDto module) => module is { Proof: "core", State: ModuleState.Reachable or ModuleState.Unreachable };

    /// <summary>State of a module, in the words of the list.</summary>
    public static ModuleStatus Status(ModuleDto module) => module.State switch
    {
        ModuleState.Invited => new(ModuleTone.Waiting, T("en attente du module"),
            module.Invitation is { } invitation ? T("jusqu'à {0}", DisplayFormat.Time(invitation.Expires)) : null, ModuleGesture.Cancel),
        ModuleState.AwaitsLink or ModuleState.AwaitsAcceptance => new(ModuleTone.Waiting, T("à accepter"), Gesture: ModuleGesture.Accept),
        ModuleState.Unreachable => Link(module) with { Gesture = module.DockerPlace is null ? ModuleGesture.None : ModuleGesture.Restart },
        _ => Reachable(module)
    };

    private static ModuleStatus Reachable(ModuleDto module)
    {
        var down = module.Places.Where(p => p.Health is ModuleHealthDto.Down).Select(p => p.Label).ToList();
        if (down.Count > 0)
        {
            var linked = T("le module, lui, est relié");
            return new(ModuleTone.Warning, T("service en panne"), module.Places.Count > 1 ? $"{ObjectList.Values(down)} · {linked}" : linked, ModuleGesture.Recheck);
        }

        var secret = module.Places.Where(p => p.Health is ModuleHealthDto.NeedsSecret).Select(p => p.Label).ToList();
        if (secret.Count > 0)
            return new(ModuleTone.Waiting, T("secret attendu"), ObjectList.Values(secret), ModuleGesture.See);
        return Waiting(module) is { } waiting
            ? new(ModuleTone.Good, T("relié"), waiting, ModuleGesture.See)
            : new(ModuleTone.Good, T("relié"));
    }

    /// <summary>The module alone, whatever its service does.</summary>
    public static ModuleStatus Link(ModuleDto module) => module.State switch
    {
        ModuleState.Unreachable => new(ModuleTone.Bad, T("injoignable"),
            module.LastContact is { } last ? T("depuis {0}", DisplayFormat.TimeOrDate(last)) : T("jamais relié")),
        ModuleState.Reachable or ModuleState.AwaitsAcceptance => new(ModuleTone.Good, T("relié"),
            module.ConnectedSince is { } since ? T("depuis le {0}", DisplayFormat.DayAt(since)) : null),
        _ => Status(module)
    };

    /// <summary>The service of a place, whatever the module does.</summary>
    public static ModuleStatus Service(ModulePlaceDto place) => place.Health switch
    {
        ModuleHealthDto.Up up => new(ModuleTone.Good, T("{0} répond", place.Label), up.Version is { Length: > 0 } version ? T("version {0}", version) : null),
        ModuleHealthDto.Down down => new(ModuleTone.Warning, T("{0} en panne", place.Label), down.Why is { Length: > 0 } why ? Quote(why) : null),
        ModuleHealthDto.NeedsSecret secret => new(ModuleTone.Waiting, T("{0} attend un secret", place.Label), ObjectList.Values(secret.Missing)),
        _ => new(ModuleTone.Waiting, T("{0} : état inconnu", place.Label))
    };

    /// <summary>Functions, or else test places, that wait for a yes; null: nothing waits.</summary>
    public static string? Waiting(ModuleDto module)
    {
        var functions = WaitingFunctions(module);
        if (functions.Count > 0)
            return functions.All(f => f.Standing == ModuleStanding.New)
                ? Words.N(functions.Count, T("nouvelle fonction"), T("nouvelles fonctions"))
                : Words.N(functions.Count, T("fonction à accepter"), T("fonctions à accepter"));
        return module.Waiting > 0 ? Words.N(module.Waiting, T("protection à accepter"), T("protections à accepter")) : null;
    }

    public static IReadOnlyList<ModuleFunctionDto> WaitingFunctions(ModuleDto module) =>
        [.. module.Functions.Where(f => f.Standing is ModuleStanding.New or ModuleStanding.Changed)];

    public static IReadOnlyList<ModuleFunctionDto> Accepted(ModuleDto module) => [.. module.Functions.Where(f => f.Standing == ModuleStanding.Yes)];

    /// <summary>From the least to the most dangerous.</summary>
    public static IReadOnlyList<ModuleKindText> Kinds =>
    [
        new(ModuleKind.Read, "bi-eye", T("Lire"), T("ne change rien")),
        new(ModuleKind.Change, "bi-pencil", T("Modifier"), T("armement en production")),
        new(ModuleKind.Danger, "bi-exclamation-octagon", T("Dangereux"), T("ne se défait pas"))
    ];

    /// <summary>Kinds that may be chosen: what is applied, or higher.</summary>
    public static IReadOnlyList<SelectOption<ModuleKind>> KindsFrom(ModuleKind least) =>
        [.. Kinds.Where(k => k.Kind >= least).Select(k => new SelectOption<ModuleKind>(k.Kind, k.Label))];

    public static string Protection(ModuleProtection protection) => protection == ModuleProtection.Test ? T("Test") : T("Production");

    /// <summary>Text of a module: a quote, as plain text.</summary>
    public static string Quote(string text) => T("« {0} »", text);

    /// <summary>The whole choice: what is left out is no longer accepted.</summary>
    /// <param name="module">The module.</param>
    /// <param name="choices">Its functions.</param>
    /// <param name="testPlaces">Places ticked as test.</param>
    /// <param name="typed">Code typed by hand, where the page has none to compare (<see cref="IsCodeTyped" />).</param>
    public static ModuleAcceptanceRequest Acceptance(ModuleDto module, IEnumerable<ModuleChoice> choices, IEnumerable<string> testPlaces, string? typed = null)
    {
        var link = module.State == ModuleState.AwaitsLink ? module.Invitation : null;
        return new ModuleAcceptanceRequest
        {
            Request = link?.Request,
            Code = link is null ? null : link.Code ?? typed,
            Functions =
            [
                .. choices.Where(c => c.Ticked).Select(c => new ModuleChoiceDto
                {
                    Name = c.Function.Name, Version = c.Function.Version, Kind = c.Kind, Root = c.Function.Root, Digest = c.Function.Digest
                })
            ],
            TestPlaces = [.. testPlaces.Where(id => module.Places.Any(p => p.Id == id && p.DeclaredTest))]
        };
    }

    /// <summary>
    ///     Functions that were shown and left unticked, still as they were shown: the person said no, they are not new. One that the module added or changed
    ///     meanwhile is not among them. Null: none.
    /// </summary>
    /// <param name="choices">What was shown.</param>
    /// <param name="accepted">The module once accepted.</param>
    public static ModuleRefuseRequest? LeftOut(IEnumerable<ModuleChoice> choices, ModuleDto accepted)
    {
        var waiting = WaitingFunctions(accepted).Select(f => (f.Name, f.Digest)).ToHashSet();
        var left = choices.Where(c => !c.Ticked && waiting.Contains((c.Function.Name, c.Function.Digest)))
            .Select(c => new ModuleRefusedDto { Name = c.Function.Name, Digest = c.Function.Digest }).ToList();
        return left.Count == 0 ? null : new ModuleRefuseRequest { Functions = left };
    }

    /// <summary>Without a datacenter, nothing can be armed: the code that the module shows on its server is typed by hand.</summary>
    public static bool IsCodeTyped(ModuleDto module) => module is { State: ModuleState.AwaitsLink, Invitation: { Request: not null, Code: null } };

    /// <summary>One more function, all that was accepted kept.</summary>
    public static ModuleAcceptanceRequest AcceptOneMore(ModuleDto module, ModuleFunctionDto function) =>
        Acceptance(module, module.Functions.Select(f => new ModuleChoice(f) { Ticked = f.Standing == ModuleStanding.Yes || f.Name == function.Name }), TestPlaces(module));

    /// <summary>Places accepted as test.</summary>
    public static IReadOnlyList<string> TestPlaces(ModuleDto module) =>
        [.. module.Places.Where(p => p is { DeclaredTest: true, Protection: ModuleProtection.Test }).Select(p => p.Id)];

    /// <summary>What was shown, in one value: another one must be shown again before a yes.</summary>
    public static string Shown(ModuleDto module) => string.Join('\n',
        [module.Id, module.State.ToString(), module.Invitation?.Request ?? "", module.Invitation?.Code ?? "",
            .. module.Functions.Select(f => $"{f.Name} {f.Kind} {f.Root} {f.Digest}"), .. module.Places.Select(p => $"{p.Id} {p.DeclaredTest}")]);

    /// <summary>First read of a place: accepted, without root nor an argument to give; null: none.</summary>
    public static ModuleFunctionDto? FirstRead(ModuleDto module) => Accepted(module).FirstOrDefault(f =>
        f is { Kind: ModuleKind.Read, Root: false, Result: "values" or "table" or "text" }
        && f.Parameters.All(p => p.ValueKind == JsonValueKind.Object && p.TryGetProperty("optional", out var optional) && optional.ValueKind == JsonValueKind.True));

    /// <summary>Answer of a read: how much, and how long it took.</summary>
    public static string ReadLine(JsonElement data, TimeSpan took)
    {
        var seconds = took.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.CurrentCulture);
        return data.ValueKind == JsonValueKind.Array
            ? T("{0} en {1} s", Words.N(data.GetArrayLength(), T("ligne lue"), T("lignes lues")), seconds)
            : T("lu en {0} s", seconds);
    }

    /// <summary>What a module answered instead of doing it: the sentence of its code, if there is one, and its own words; null: it is done, or started.</summary>
    public static string? Refusal(ModuleAnswerDto answer) => answer switch
    {
        ModuleAnswerDto.Refused { Code: var code, Text: var text } when ModuleReasons.Sentence(code) is { } sentence => $"{sentence} {Quote(text)}",
        ModuleAnswerDto.Failed { Code: var code, Text: var text } when ModuleReasons.Sentence(code) is { } sentence => $"{sentence} {Quote(text)}",
        ModuleAnswerDto.Refused refused => T("Le module refuse : {0}", Quote(refused.Text)),
        ModuleAnswerDto.Failed failed => T("Le module n'y arrive pas : {0}", Quote(failed.Text)),
        _ => null
    };

    public static IReadOnlyList<CsvColumn<ModuleDto>> Columns =>
    [
        new(T("Module"), m => m.Name),
        new(T("Famille"), m => ModuleProducts.Of(m).Family),
        new(T("État"), m => Status(m) is var s && s.Detail is { } detail ? $"{s.Label}, {detail}" : s.Label),
        new(T("Sur le serveur"), m => m.Server),
        new(T("Gère"), m => string.Join(", ", m.Places.Select(p => p.Label))),
        new(T("Version"), m => m.Version)
    ];
}
