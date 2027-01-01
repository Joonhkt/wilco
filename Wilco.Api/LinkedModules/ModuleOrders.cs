using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Contrats.Modules;

namespace Wilco.Api.LinkedModules;

/// <summary>
///     A change that a person asks for on a page, made by a module. Refused for want of a signature, it says what it would do
///     (<see cref="ModuleToSignDto" />): the page shows it, the passkey signs it, and the page sends the same request again with the proof
///     (<see cref="ApiHeaders.ModuleProof" />).
/// </summary>
internal sealed class ModuleOrders(ModuleService modules, IHttpContextAccessor http)
{
    private const string _Rules = "rules: ";

    /// <summary>These functions delete by rules, which their preview gives and their order repeats: the module refuses if they changed since.</summary>
    private static readonly string[] _ByRules = ["group.prune", "job.run"];

    /// <summary>The order for this place, that nobody signed yet.</summary>
    /// <param name="place">Place of the module.</param>
    /// <param name="function">What is asked of it.</param>
    /// <param name="arguments">An object whose properties are the arguments, under their own names.</param>
    public static ModuleCallRequest Of(string place, string function, object arguments) => new() { Place = place, Function = function, Arguments = Given(arguments) };

    /// <summary>Arguments of a call; one without a value is left out.</summary>
    public static IReadOnlyDictionary<string, JsonElement> Given(object arguments) => JsonSerializer.SerializeToElement(arguments).EnumerateObject()
        .Where(a => a.Value.ValueKind != JsonValueKind.Null).ToDictionary(a => a.Name, a => a.Value, StringComparer.Ordinal);

    /// <summary>Makes a change, see <see cref="ModuleService.OrderAsync" />, or says what there is to sign first (<see cref="IsToSign" />).</summary>
    public async Task<Answer> SendAsync(AppUser user, ModuleCallRequest order, CancellationToken ct)
    {
        (order, var steps) = await WithRulesAsync(user, order with { Proof = user.IsPerson ? ProofOfThePage() : null }, ct);
        try
        {
            return await modules.OrderAsync(user, order, ct);
        }
        catch (ApiException refused) when (refused.Code == ApiErrorCodes.PasskeySignatureRequired && user.IsPerson)
        {
            throw await ToSignAsync(user, order, steps, ct);
        }
    }

    /// <summary>
    ///     An order that a job sends later, by <see cref="SendReadyAsync" />: with the rules that its preview gives now and, where it is signed
    ///     (<paramref name="isSigned" />), with the proof of the page. Without this proof, says what there is to sign: no job was started.
    /// </summary>
    public async Task<ModuleCallRequest> ReadyAsync(AppUser user, ModuleCallRequest order, bool isSigned, CancellationToken ct)
    {
        (order, var steps) = await WithRulesAsync(user, order, ct);
        if (!isSigned)
            return order;
        return ProofOfThePage() is { } proof ? order with { Proof = proof } : throw await ToSignAsync(user, order, steps, ct);
    }

    /// <summary>Sends an order as <see cref="ReadyAsync" /> left it.</summary>
    public Task<Answer> SendReadyAsync(AppUser user, ModuleCallRequest order, CancellationToken ct) => modules.OrderAsync(user, order, ct);

    /// <summary>The steps of an order, without making it.</summary>
    public async Task<IReadOnlyList<string>> PreviewAsync(AppUser user, ModuleCallRequest order, CancellationToken ct) =>
        ModuleService.Done<IReadOnlyList<string>>(await modules.CallAsync(user, order with { DryRun = true, Proof = null }, ct));

    /// <summary>Nothing was asked of the module, the page is about to: this refusal goes back to it as it is, whatever is done of the others.</summary>
    public static bool IsToSign(Exception error) => error is ApiException { Code: ApiErrorCodes.PasskeySignatureRequired, Context: not null };

    /// <summary>Adds to an order that deletes by rules those that its preview gives; gives this preview too.</summary>
    private async Task<(ModuleCallRequest Order, IReadOnlyList<string>? Steps)> WithRulesAsync(AppUser user, ModuleCallRequest order, CancellationToken ct)
    {
        if (!_ByRules.Contains(order.Function))
            return (order, null);
        var steps = await PreviewAsync(user, order, ct);
        if (steps.FirstOrDefault(s => s.StartsWith(_Rules, StringComparison.Ordinal)) is not { } rules)
            return (order, steps);
        var arguments = new Dictionary<string, JsonElement>(order.Arguments, StringComparer.Ordinal) { ["rules"] = JsonSerializer.SerializeToElement(rules[_Rules.Length..]) };
        return (order with { Arguments = arguments }, steps);
    }

    private async Task<ApiException> ToSignAsync(AppUser user, ModuleCallRequest order, IReadOnlyList<string>? steps, CancellationToken ct)
    {
        steps ??= await PreviewAsync(user, order, ct);
        var toSign = new ModuleToSignDto { Challenge = await modules.ChallengeAsync(user, order, ct), Steps = steps };
        return new ApiException(ApiErrorCodes.PasskeySignatureRequired, Messages.Error_Module_Unsigned, StatusCodes.Status403Forbidden, context: JsonSerializer.Serialize(toSign));
    }

    // One that cannot be read is as none: the signature is asked again.
    private ModuleProofDto? ProofOfThePage()
    {
        if (http.ReadLive(c => c.Request.Headers[ApiHeaders.ModuleProof].ToString()) is not { Length: > 0 } header)
            return null;
        try
        {
            return JsonSerializer.Deserialize<ModuleProofDto>(header);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
