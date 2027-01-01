using System.Buffers.Text;
using System.Collections.Immutable;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Tunnel;
using Wilco.Contrats.Modules;

namespace Wilco.Api.LinkedModules;

/// <summary>
///     The modules of contract 3, for the core: their acceptance, their removal, and the one way to ask them something. <see cref="CallAsync" /> judges what is
///     asked, never who may ask: each caller checks its own right before.
/// </summary>
internal sealed class ModuleService(
    ModuleLinks links,
    ModulePasskeys passkeys,
    SignedChanges signatures,
    ISettingsService settings,
    ArmingProofs armings,
    ITokenArmingGrants keyGrants,
    IAuditService audit,
    OptionsTunnel tunnel,
    ClesCoeur keys,
    FirstLinksRefused firstLinks,
    ModulePlaces places,
    PlaceClasses classes)
{
    // Strict: what a module leaves out is not of the shape expected, unless its field has a default.
    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web) { RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true };

    // --- For the services of the core ---

    /// <summary>The places served by the linked modules of this product, by label. Empty: no module, the service goes on with its own client.</summary>
    public async Task<IReadOnlyList<Place>> PlacesAsync(string product, CancellationToken ct) =>
    [
        .. (await links.Hub.AllAsync(ct)).Where(v => v.Module.IsLinked && v.Module.Declared.Product == product).SelectMany(v => v.Module.Declared.Places)
            .OrderBy(p => p.Label, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Id, StringComparer.Ordinal)
    ];

    /// <summary>
    ///     What a read gives, for a service that has checked itself what <paramref name="user" /> may see. A change goes through <see cref="CallAsync" />, with
    ///     its proof.
    /// </summary>
    public async Task<T> ReadAsync<T>(AppUser user, string place, string function, IReadOnlyDictionary<string, JsonElement>? arguments, CancellationToken ct) =>
        Done<T>(await CallAsync(user, new ModuleCallRequest { Place = place, Function = function, Arguments = arguments ?? ImmutableDictionary<string, JsonElement>.Empty },
            ct));

    /// <summary>What an answer gave. A refusal of the module, or data of another shape than the one expected here, is an error.</summary>
    public static T Done<T>(Answer answer)
    {
        switch (answer)
        {
            case Answer.Done { Data: var data }:
                try
                {
                    return data.Deserialize<T>(_Json) ?? throw ModuleErrors.BadAnswer();
                }
                catch (JsonException)
                {
                    throw ModuleErrors.BadAnswer();
                }

            case Answer.Started { Task: var task }:
                throw ModuleErrors.BadAnswer(task);
            case Answer.Refused { Code: var code, Text: var text }:
                throw ModuleErrors.Failed(ModuleViews.CodeOf(code), text);
            case Answer.Failed { Code: var code, Text: var text }:
                throw ModuleErrors.Failed(code, text);
            default:
                throw new NotSupportedException();
        }
    }

    /// <summary>
    ///     Asks a module, and waits for its answer. A change is judged by the arming here, and audited in the words of the core, never with its arguments. It
    ///     goes on if the caller leaves.
    /// </summary>
    public async Task<Answer> CallAsync(AppUser user, ModuleCallRequest request, CancellationToken ct)
    {
        var isChange = false;
        try
        {
            var answer = await links.Hub.CallAsync(FollowedWishOf(user, request), question =>
            {
                isChange = !question.DryRun;
                return PermitAsync(user, question, request.Proof, ct);
            }, ct);
            if (isChange)
                await LogOrderAsync(user, request, answer, null);
            return answer;
        }
        catch (ModuleRefusedException refused)
        {
            if (isChange)
                await LogOrderAsync(user, request, null, refused);
            throw ModuleErrors.Of(refused);
        }
    }

    /// <summary>
    ///     <see cref="CallAsync" /> for what comes by a stream, judged and audited in the same way. The caller disposes it when the session of its person ends,
    ///     and asks <see cref="OutcomeAsync" /> once it was read to its end.
    /// </summary>
    public async Task<ModuleStream> OpenAsync(AppUser user, ModuleCallRequest request, CancellationToken ct)
    {
        var stream = await ModuleErrors.OfAsync(() => links.Hub.OpenAsync(FollowedWishOf(user, request), question => PermitAsync(user, question, request.Proof, ct), ct));
        if (stream.IsChange)
            await LogOrderAsync(user, request, new Answer.Started(""), null);
        return stream;
    }

    /// <summary>How it ended, once its stream has: one that was cut has an end too.</summary>
    public async Task<Answer> OutcomeAsync(AppUser user, ModuleCallRequest request, ModuleStream stream)
    {
        try
        {
            var answer = await stream.OutcomeAsync();
            if (stream.IsChange)
                await LogOrderAsync(user, request, answer, null);
            return answer;
        }
        catch (ModuleRefusedException refused)
        {
            if (stream.IsChange)
                await LogOrderAsync(user, request, null, refused);
            throw ModuleErrors.Of(refused);
        }
    }

    /// <summary>
    ///     <see cref="CallAsync" /> for a service that gives an order. One whose outcome nobody knows, the module neither, may have been done: nobody sends it
    ///     again, by this way or by the client of the core.
    /// </summary>
    public async Task<Answer> OrderAsync(AppUser user, ModuleCallRequest request, CancellationToken ct) => await CallAsync(user, request, ct) switch
    {
        Answer.Failed { Code: var code, Text: var text } when code is "outcome-unknown" or "bad-result" or "too-large" => throw ModuleErrors.OutcomeUnknown(code, text),
        Answer.Failed { Code: var code, Text: var text } => throw ModuleErrors.Failed(code, text),
        Answer.Refused { Code: var code, Text: var text } => throw ModuleErrors.Failed(ModuleViews.CodeOf(code), text),
        var done => done
    };

    /// <summary>Is it for this person to sign this order by a passkey? One that its module would not take is refused here.</summary>
    public Task<bool> IsSignedAsync(AppUser user, ModuleCallRequest request, CancellationToken ct) => ModuleErrors.OfAsync(async () =>
    {
        var wish = WishOf(user, request);
        var question = await JudgedAsync(new Question(await links.Hub.CheckAsync(wish, ct), wish.Arguments, wish.DryRun), ct);
        if (!user.IsPerson || question.Arming == ModuleArming.Free)
            return false;
        var proof = await links.Hub.ProofByAsync(question.Target, ct);
        return !IsUnproven(question, proof) && AsksPasskey(proof);
    });

    /// <summary>What a passkey signs so that this exact call may run once.</summary>
    public Task<PasskeyChallengeDto> ChallengeAsync(AppUser user, ModuleCallRequest request, CancellationToken ct) => ModuleErrors.OfAsync(async () =>
    {
        var wish = WishOf(user, request);
        var target = await links.Hub.CheckAsync(wish, ct);
        var sent = await passkeys.ChallengeAsync(target.Module, ChangeOf(target, wish.Arguments), user.Id, ct) ?? throw NotSigned();
        return new PasskeyChallengeDto { ChallengeId = sent.Id, Options = sent.Options, Simulated = passkeys.AreSimulated };
    });

    // --- For the page of the modules ---

    public async Task<ModulesDto> AllAsync(CancellationToken ct) => new()
    {
        Items = [.. (await Task.WhenAll((await links.Hub.AllAsync(ct)).Select(v => ShownAsync(v, ct)))).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)],
        Core = tunnel.Adresse,
        Authority = links.Enrolments.Ac.Empreinte,
        FirstLinksRefused = await firstLinks.NotLinkedAsync(ct)
    };

    public Task<ModuleDto> FindAsync(string id, CancellationToken ct) => ModuleErrors.OfAsync(async () => await ShownAsync(await links.Hub.FindAsync(id, ct), ct));

    public Task<ModuleDto> HealthAsync(string id, CancellationToken ct) => ModuleErrors.OfAsync(async () => await ShownAsync(await links.Hub.HealthAsync(id, ct), ct));

    /// <param name="user">Who adds it.</param>
    /// <param name="request">What was typed.</param>
    /// <param name="core">Address of the web, already judged.</param>
    /// <param name="ct">Cancellation.</param>
    public Task<ModuleInvitationDto> InviteAsync(AppUser user, ModuleAddRequest request, string core, CancellationToken ct) => ModuleErrors.OfAsync(async () =>
    {
        var name = request.Replaces is { } old ? (await links.Hub.FindAsync(old, ct)).Module.Name : request.Name;
        var (enrolment, token) = await links.InviteAsync(name, new Origin(request.Picked, request.Server ?? "", request.DockerPlace), request.Replaces, user.Email, ct);
        await LogAsync(user, AuditActions.Create, enrolment.Id, name, AuditDetail.Of(nameof(Messages.AuditText_Module_Added), name));
        return new ModuleInvitationDto { Id = enrolment.Id, Token = token, Expires = enrolment.Expire, Core = core, Authority = links.Enrolments.Ac.Empreinte };
    });

    /// <summary>Accepts the link if there is one to accept, and this choice of functions, decided together.</summary>
    public Task<ModuleDto> AcceptAsync(AppUser user, string id, ModuleAcceptanceRequest request, CancellationToken ct) => ModuleErrors.OfAsync(async () =>
    {
        var functions = new Dictionary<string, Yes>(StringComparer.Ordinal);
        foreach (var chosen in request.Functions)
            functions[chosen.Name] = new Yes(chosen.Version, ModuleViews.Chosen(chosen.Kind), chosen.Root, chosen.Digest);
        var acceptance = new Acceptance(request.Request, functions, request.TestPlaces);
        // A refusal uses up nothing of what was signed.
        await links.Hub.CheckAcceptanceAsync(id, acceptance, ct);
        var view = await links.Hub.FindAsync(id, ct);
        var module = view.Module;
        var isByCode = await IsByCodeAsync(view, ct);
        if (!isByCode)
            await EnsureDecidedAsync(user, view, acceptance.Change(module), ct);
        if (module.IsLinked)
        {
            await links.Hub.ChangeAsync(registry => registry.Accept(id, acceptance), CancellationToken.None);
        }
        else
        {
            id = await links.LinkAsync(id, AsShown(request.Code), acceptance, user.Email, CancellationToken.None);
            if (module.Invitation?.Replaces is { } old)
                await places.HandOverAsync(old, id, CancellationToken.None);
        }

        await LogAsync(user, AuditActions.Update, id, module.Name, AuditDetail.Of(isByCode ? nameof(Messages.AuditText_Module_AcceptedByCode) : nameof(Messages.AuditText_Module_Accepted),
            module.Name, functions.Count));
        return await ShownAsync(await links.Hub.FindAsync(id, CancellationToken.None), CancellationToken.None);
    });

    /// <summary>Takes functions out of what waits.</summary>
    public Task<ModuleDto> RefuseAsync(AppUser user, string id, ModuleRefuseRequest request, CancellationToken ct) => ModuleErrors.OfAsync(async () =>
    {
        var functions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var refused in request.Functions)
            functions[refused.Name] = refused.Digest;
        await links.Hub.ChangeAsync(registry => registry.Refuse(id, functions), ct);
        var module = await ShownAsync(await links.Hub.FindAsync(id, CancellationToken.None), CancellationToken.None);
        await LogAsync(user, AuditActions.Update, id, module.Name, AuditDetail.Of(nameof(Messages.AuditText_Module_FunctionsRefused), module.Name));
        return module;
    });

    /// <summary>Removes a module, or gives up an invitation, which is free.</summary>
    public Task<bool> RemoveAsync(AppUser user, string id, CancellationToken ct) => ModuleErrors.OfAsync(async () =>
    {
        var view = await classes.OfAsync(await links.Hub.FindAsync(id, ct), ct);
        if (view.Module.IsLinked && view.Protections.Values.Contains(Protection.Production))
            await EnsureDecidedAsync(user, view, $"module-remove {id}", ct);

        var removed = await links.RemoveAsync(id);
        await LogAsync(user, AuditActions.Delete, id, removed.Name,
            AuditDetail.Of(removed.IsLinked ? nameof(Messages.AuditText_Module_Removed) : nameof(Messages.AuditText_Module_Cancelled), removed.Name));
        return true;
    });

    /// <summary>A module accepted, or one of a production removed: signed where a passkey is asked, otherwise by a person armed on production.</summary>
    private async Task EnsureDecidedAsync(AppUser user, ModuleView view, string change, CancellationToken ct)
    {
        if (settings.GetBoolean(ZoneSettings.ProductionPasskey) || view.Proof == ProofBy.Passkey)
            signatures.Require(user, change);
        else if (!await armings.IsArmedAsync(user, ct))
            throw ApiException.Locked(Messages.Error_Module_Unarmed, view.Module.Name);
    }

    /// <summary>
    ///     Without a datacenter, nothing can be armed: a module is then linked by the code that it shows on its server, typed by hand. The pages never get this
    ///     code: copied from them, it would prove nothing.
    /// </summary>
    private async Task<bool> IsByCodeAsync(ModuleView view, CancellationToken ct) =>
        !view.Module.IsLinked && !settings.GetBoolean(ZoneSettings.ProductionPasskey) && !await classes.HasDatacenterAsync(ct);

    /// <summary>A code typed by hand, as the module shows it: capitals, in groups of four.</summary>
    private static string? AsShown(string? typed) => typed is null ? null
        : string.Join('-', typed.Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant).Chunk(4).Select(group => new string(group)));

    // --- For a module that has no certificate yet ---

    /// <summary>Its request, with its token. A token that is not waited for is refused without a reason.</summary>
    public async Task<ModuleEnrolmentDto> RequestAsync(AppUser user, ModuleEnrolmentRequest request, CancellationToken ct)
    {
        try
        {
            var requested = await ModuleErrors.OfAsync(() => links.RequestAsync(request.Token, request.Request, request.Declaration, ct))
                ?? throw ApiException.Forbidden(Messages.Error_Module_NotWaiting);
            return new ModuleEnrolmentDto { Ticket = requested.Answer.Retrait, Ca = requested.Answer.Ac };
        }
        catch (ApiException)
        {
            await LogAsync(user, AuditActions.Create, "modules", "", AuditDetail.Of(nameof(Messages.AuditText_Module_TokenRefused)), success: false);
            throw;
        }
    }

    public async Task<ModulePickUpDto> PickUpAsync(ModulePickUpRequest request, CancellationToken ct) =>
        PickedUp(await links.PickUpAsync(request.Ticket, request.Reach.ToDictionary(r => r.Key, r => r.Value == ModuleReach.Up), ct), tunnel.Adresse);

    /// <summary>What a module receives with its certificate, or its state meanwhile.</summary>
    internal ModulePickUpDto PickedUp(ReponseRetrait picked, string? address) => picked.Etat switch
    {
        ReponseRetrait.Pret => new ModulePickUpDto
        {
            State = "ready", Certificate = picked.Certificat, Ca = picked.Ac, Tunnel = address, CoreKeyId = keys.Kid,
            CoreKey = Base64Url.EncodeToString(keys.ClePublique)
        },
        ReponseRetrait.Attente => new ModulePickUpDto { State = "waiting" },
        _ => new ModulePickUpDto { State = "refused" }
    };

    /// <summary>Audit of what is done to the list. Never throws.</summary>
    internal Task LogAsync(AppUser user, string action, string id, string name, AuditDetail detail, bool success = true) =>
        audit.LogAsync(user, action, AuditEntityTypes.Security, id, new AuditContext { EntityName = name, Success = success, Detail = detail });

    private async Task<ModuleDto> ShownAsync(ModuleView view, CancellationToken ct)
    {
        var isWaiting = view.Module.Invitation?.Request is not null;
        var code = isWaiting && !await IsByCodeAsync(view, ct) ? links.Enrolments.Trouver(view.Module.Id)?.Code : null;
        var shown = ModuleViews.Of(await classes.OfAsync(view, ct), links.Enrolments.Trouver(view.Module.Id), code);
        var unused = await places.UnusedAsync(view, ct);
        return unused.Count == 0 ? shown : shown with { Places = [.. shown.Places.Select(p => p with { Unused = unused.Contains(p.Id) })] };
    }

    private static By ByOf(AppUser user) => new(user.Id, user.Email, null, user.TokenId?.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private static Wish WishOf(AppUser user, ModuleCallRequest request) => new(request.Place, request.Function, request.Arguments, ByOf(user), request.DryRun);

    // The outcome that comes when nobody waits for it any more is audited too.
    private Wish FollowedWishOf(AppUser user, ModuleCallRequest request) => WishOf(user, request) with
    {
        Late = answer =>
        {
            if (answer is not null && !request.DryRun)
                _ = LogOrderAsync(user, request, answer, null);
        }
    };

    private static Change ChangeOf(Target target, IReadOnlyDictionary<string, JsonElement> arguments) =>
        new(target.Function.Name, target.Function.Version, target.Place, Digests.OfArguments(arguments));

    /// <summary>
    ///     The arming of a change: see <see cref="ModuleArming" />. A module that wants the passkey gets what was signed, to check it again. Another one gets the
    ///     arming that the core judged here: by a passkey too, where one arms the productions of wilco. The run of a schedule was approved when it was saved.
    /// </summary>
    private async Task<Proof?> PermitAsync(AppUser user, Question question, ModuleProofDto? given, CancellationToken ct)
    {
        // Like the client of the core, at each order: a long job stops there, but for the steps that close or give back.
        if (user.TokenId is not null && !OperationScope.Closing && await keyGrants.RevokedAsync(user, ct))
            throw ApiException.Forbidden(Messages.Error_ApiToken_Revoked);
        if (!question.DryRun)
            await audit.EnsureWritableAsync(ct);
        question = await JudgedAsync(question, ct);
        if (question.Arming == ModuleArming.Free)
            return null;
        var target = question.Target;
        // Before the signature, which serves once.
        var proof = await links.Hub.ProofByAsync(target, ct);
        if (IsUnproven(question, proof))
            return null;
        var signed = given is null
            ? null
            : await passkeys.SignAsync(given.ChallengeId, given.Response, target.Module, ChangeOf(target, question.Arguments), user.Id, ct) ?? throw NotSigned();
        if (signed is null && AsksPasskey(proof))
            throw new ApiException(ApiErrorCodes.PasskeySignatureRequired, Messages.Error_Module_Unsigned, StatusCodes.Status403Forbidden);
        if (proof == ProofBy.Passkey)
            return signed;
        var by = ByOf(user);
        return signed is not null ? armings.Once(by, target.Place)
            : await armings.TakeAsync(user, by, question, ct)
                ?? throw ApiException.Locked(Messages.Error_Module_Unarmed, target.ModuleName);
    }

    // Under the protection that counts for the core.
    private async Task<Question> JudgedAsync(Question question, CancellationToken ct) =>
        question with { Target = question.Target with { Protection = await classes.OfAsync(question, ct) } };

    // Nothing is asked on a test place, root included, but by a module that checks the passkey itself.
    private static bool IsUnproven(Question question, ProofBy proof) => proof != ProofBy.Passkey && question.Target.Protection == Protection.Test;

    private bool AsksPasskey(ProofBy? proof) => proof == ProofBy.Passkey || (settings.GetBoolean(ZoneSettings.ProductionPasskey) && !armings.IsScheduledRun);

    /// <summary>What became of a change that may have left. A refusal before is not written: nothing was done.</summary>
    private async Task LogOrderAsync(AppUser user, ModuleCallRequest request, Answer? answer, ModuleRefusedException? refused)
    {
        var (place, function) = (request.Place, request.Function);
        var key = answer switch
        {
            Answer.Done => nameof(Messages.AuditText_Module_OrderDone),
            Answer.Started => nameof(Messages.AuditText_Module_OrderStarted),
            Answer.Refused => nameof(Messages.AuditText_Module_OrderRefused),
            Answer.Failed => nameof(Messages.AuditText_Module_OrderFailed),
            _ => null
        };
        var detail = key is not null ? AuditDetail.Of(key, function, place)
            : refused?.Number is { } number ? AuditDetail.Of(nameof(Messages.AuditText_Module_OrderUnknown), function, place, number)
            : null;
        if (detail is null)
            return;
        await audit.LogAsync(user, AuditActions.Update, AuditEntityTypes.Integration, place,
            new AuditContext { EntityName = place, Success = answer is Answer.Done or Answer.Started, Detail = detail });
    }

    private static ApiException NotSigned() => ApiException.Forbidden(Messages.Error_Module_Signature);
}
