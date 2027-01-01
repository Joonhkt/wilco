using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Contrats.Modules;

namespace Wilco.Api.LinkedModules;

/// <summary>What a service of the core is about to do with a record.</summary>
internal enum RecordUse
{
    Read,
    Change,

    /// <summary>A change worth root on its server.</summary>
    Root,

    /// <summary>The steps of a schedule, asked when it is saved, then before the first one.</summary>
    Schedule
}

/// <summary>
///     By its module, or by the client of the core? Asked once at the entry of each service. What then goes wrong with the module (off, gone, function not
///     accepted, outcome unknown) is told as it is: the same request never leaves by the other way.
/// </summary>
internal sealed class RecordKeepers(ModulePlaces places, PlaceClasses classes, ModuleLinks links, ISettingsService settings, IArmingService arming,
    ILogger<RecordKeepers> logger)
{
    /// <summary>
    ///     The place that keeps this record; null: the client of the core goes on. What a person asks, even in a job, never goes back to that client. An API key
    ///     or a job does where a passkey is asked, since it has none: written in the log. The run of an approved schedule goes by the module that takes the word
    ///     of the core; one that asks for the passkey itself takes no schedule.
    /// </summary>
    public async Task<string?> OfAsync(AppUser user, string kind, string record, RecordUse use, CancellationToken ct)
    {
        if (await places.OfAsync(kind, record, ct) is not { } place)
            return null;
        if (use == RecordUse.Read || !await AsksPasskeyAsync(place, ct))
            return place;
        if (use == RecordUse.Schedule)
            return user.TokenId is null && !await IsSignedByPasskeyAsync(place, ct) ? place : throw ApiException.InvalidState(Messages.Error_Module_NoSchedule);
        if (arming.IsScheduledRun && !await IsSignedByPasskeyAsync(place, ct))
            return place;
        // The module refuses root to a key, and nobody else is asked.
        if (user.IsPerson || (use == RecordUse.Root && user.TokenId is not null))
            return place;
        logger.LogWarning("{Kind} {Record}: changed by the direct client of the core: its module asks for a passkey that a job or a key cannot give", kind, record);
        return null;
    }

    /// <summary>A schedule on this datacenter and this object: refused if the module that keeps one of them asks for a passkey at each order.</summary>
    public async Task EnsureSchedulableAsync(AppUser user, string datacenterId, PlanTargetKind target, string? targetId, CancellationToken ct)
    {
        await OfAsync(user, "pve", datacenterId, RecordUse.Schedule, ct);
        if (target == PlanTargetKind.Pbs && targetId is not null)
            await OfAsync(user, "pbs", targetId, RecordUse.Schedule, ct);
        if (target == PlanTargetKind.Docker && targetId is not null)
            await OfAsync(user, "docker", $"{datacenterId}/{targetId}", RecordUse.Schedule, ct);
    }

    /// <summary>
    ///     One signature covers one order: what a person asks that takes several of them (<paramref name="orders" />) is refused before the first, never half done.
    /// </summary>
    public async Task EnsureSignableAsync(AppUser user, string kind, string record, int orders, CancellationToken ct)
    {
        if (orders >= 2 && user.IsPerson && await places.OfAsync(kind, record, ct) is { } place && await AsksPasskeyAsync(place, ct)
            && await classes.OfAsync(place, ct) == Protection.Production)
            throw ApiException.InvalidState(Messages.Error_Module_SeveralSignatures);
    }

    // Known only while the module is there, unless a passkey arms the productions of wilco.
    private async Task<bool> AsksPasskeyAsync(string place, CancellationToken ct) =>
        settings.GetBoolean(ZoneSettings.ProductionPasskey) || await IsSignedByPasskeyAsync(place, ct);

    /// <summary>The module of this place checks a passkey itself.</summary>
    private async Task<bool> IsSignedByPasskeyAsync(string place, CancellationToken ct) =>
        (await links.Hub.AllAsync(ct)).Any(v => v.Module.IsLinked && v.Proof == ProofBy.Passkey && v.Protections.ContainsKey(place));
}
