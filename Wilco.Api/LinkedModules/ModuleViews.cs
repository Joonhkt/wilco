using System.Text.Json;
using Entities.Models;
using Wilco.Api.Tunnel;
using Wilco.Contrats.Modules;

namespace Wilco.Api.LinkedModules;

/// <summary>A module as the pages read it.</summary>
internal static class ModuleViews
{
    /// <param name="view">The module.</param>
    /// <param name="enrolment">Its certificate.</param>
    /// <param name="code">To compare with the one that it shows, null where that one is typed by hand.</param>
    public static ModuleDto Of(ModuleView view, EnrolementConnecteur? enrolment, string? code)
    {
        var (module, declared) = (view.Module, view.Module.Declared);
        var (functions, testPlaces) = module.Waiting();
        return new ModuleDto
        {
            Id = module.Id, Name = module.Name, Product = declared.Product, Maker = declared.Maker, Version = declared.Version, Picked = module.Origin.Picked,
            Server = module.Origin.Server.Length == 0 ? null : module.Origin.Server, DockerPlace = module.Origin.DockerPlace,
            // The planner knows no module yet.
            Schedules = 0,
            ConnectedSince = view.ConnectedSince, CertificateEnd = enrolment?.FinCertificat, State = view.State, LastContact = view.LastContact,
            LastError = module.LastError, Proof = view.Proof?.ToString().ToLowerInvariant(),
            Passkeys = view.Passkeys is { } passkeys ? new ModulePasskeysDto(passkeys.Fixed, Shown(passkeys.Trusted), Shown(passkeys.Waiting)) : null,
            Invitation = module.Invitation is { } invitation
                ? new ModuleInvitationStateDto
                {
                    Expires = invitation.Expires, Replaces = invitation.Replaces, Request = invitation.Request,
                    Code = code,
                    Reach = view.Reach.ToDictionary(r => r.Key, r => r.Value ? ModuleReach.Up : ModuleReach.Down)
                }
                : null,
            Waiting = functions.Count + testPlaces.Count,
            Places =
            [
                .. declared.Places.Select(place => new ModulePlaceDto
                {
                    Id = place.Id, Label = place.Label, DeclaredTest = place.Protection == Protection.Test,
                    Protection = view.Protections[place.Id] == Protection.Test ? ModuleProtection.Test : ModuleProtection.Production,
                    Health = view.Health.GetValueOrDefault(place.Id) switch
                    {
                        Health.Up { Version: var version } => new ModuleHealthDto.Up(version),
                        Health.Down { Why: var why } => new ModuleHealthDto.Down(why),
                        Health.NeedsSecret { Missing: var missing } => new ModuleHealthDto.NeedsSecret(missing),
                        _ => new ModuleHealthDto.Unknown()
                    }
                })
            ],
            Functions =
            [
                .. declared.Functions.Select(function => new ModuleFunctionDto
                {
                    Name = function.Name, Version = function.Version, Kind = Shown(module.FloorOf(function).Kind), DeclaredKind = Shown(function.Kind),
                    Root = module.FloorOf(function).Root, Seconds = function.Seconds, Parameters = [.. function.Parameters.Select(ModuleJson.Element)],
                    Result = Digests.Name(function.Result), Standing = module.StandingOf(function), Ticked = module.IsTicked(function),
                    Digest = Digests.OfFunction(function)
                })
            ]
        };
    }

    public static ModuleAnswerDto Of(Answer answer) => answer switch
    {
        Answer.Done { Data: var data } => new ModuleAnswerDto.Done(data),
        Answer.Started { Task: var task } => new ModuleAnswerDto.Started(task),
        Answer.Refused { Code: var code, Text: var text } => new ModuleAnswerDto.Refused(CodeOf(code), text),
        Answer.Failed { Code: var code, Text: var text } => new ModuleAnswerDto.Failed(code, text),
        _ => throw new NotSupportedException()
    };

    /// <summary>Code of a refusal, as the module wrote it.</summary>
    public static string CodeOf(Refusal code) => JsonNamingPolicy.KebabCaseLower.ConvertName(code.ToString());

    public static Kind Chosen(ModuleKind kind) => kind switch
    {
        ModuleKind.Read => Kind.Read,
        ModuleKind.Change => Kind.Change,
        _ => Kind.Danger
    };

    private static List<ModulePasskeyDto> Shown(IReadOnlyList<ShownPasskey> passkeys) =>
        [.. passkeys.Select(p => new ModulePasskeyDto(p.Person, p.Name, p.Admin, p.Fingerprint))];

    private static ModuleKind Shown(Kind kind) => kind switch
    {
        Kind.Read => ModuleKind.Read,
        Kind.Change => ModuleKind.Change,
        _ => ModuleKind.Danger
    };
}
