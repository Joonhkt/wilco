namespace Wilco.Api.Auth;

/// <summary>
///     What was used to compute the request's rights: identity, roles and groups of the token (before adding the roles taken from the database).
///     A long-running process tied to the request (VNC console) recomputes them with it, to see whether a right has been withdrawn meanwhile.
/// </summary>
/// <param name="PrincipalId">Identifier of the person ("user:…" for an account of the Permissions page).</param>
/// <param name="DisplayName">Address or displayed name.</param>
/// <param name="TokenRoles">Roles carried by the token (empty for an account of the Permissions page: its rights come from the database).</param>
/// <param name="Groups">Entra groups of the token.</param>
/// <param name="Key">
///     Limit of the API/MCP key of the call (rights, object groups); null without a key or for a key "all my rights, everywhere". Applied again by
///     each recomputation (<see cref="AccessInputsResolution.ResolveAsync" />): real time, console, scheduled processes.
/// </param>
/// <param name="KeyId">
///     Number of the API/MCP key of the call; null for a signed-in person. A scheduling (action sequence, maintenance, snapshot
///     deletion) created by a key keeps it: at the set time, a key that is revoked, expired or no longer opens the action = refusal
///     (<see cref="AccessInputsResolution.ResolveScheduledAsync" />). Kept in the JSON of the inputs, like the limit of the key.
/// </param>
public sealed record AccessInputs(string PrincipalId, string DisplayName, IReadOnlyList<string> TokenRoles, IReadOnlyList<string> Groups, KeyLimit? Key = null,
    long? KeyId = null)
{
    /// <summary>
    ///     Roles of the person once their rights are recomputed (<paramref name="resolved" />: roles taken from the database), as on every request:
    ///     those of the database only for an account of the Permissions page, those of the token as well otherwise. A scheduled maintenance re-reads
    ///     them at the set time instead of keeping those of the moment it was scheduled. Blocked (<paramref name="blocked" />): none.
    /// </summary>
    public IReadOnlyList<string> RolesWith(IEnumerable<string> resolved, bool blocked = false) =>
        blocked
            ? []
            :
            [
                .. (PrincipalId.StartsWith(Services.RightsService.UserPrincipalPrefix, StringComparison.Ordinal) ? resolved : TokenRoles.Union(resolved, StringComparer.Ordinal))
                    .Distinct(StringComparer.Ordinal)
            ];
}

/// <summary>
///     Limit of an API/MCP key as it carries it: <paramref name="Scope" /> its rights (<see cref="Entities.Services.ApiTokenScopes" />),
///     <paramref name="Perimeter" /> its object groups (comma-separated numbers). Neither: no limit (<see cref="Of" /> returns null).
/// </summary>
public sealed record KeyLimit(string? Scope, string? Perimeter)
{
    /// <summary>Limit of a key; null when it has none ("all my rights", "everywhere I have rights").</summary>
    public static KeyLimit? Of(string? scope, string? perimeter) =>
        string.IsNullOrWhiteSpace(scope) && Entities.Services.AccessRules.PerimeterOf(perimeter) is null
            ? null
            : new KeyLimit(string.IsNullOrWhiteSpace(scope) ? null : scope, Entities.Services.AccessRules.PerimeterText(Entities.Services.AccessRules.PerimeterOf(perimeter)));

    /// <summary>Functions allowed by its rights; null: all those of the person.</summary>
    internal IReadOnlySet<string>? Functions() => ApiTokenScopeMap.AllowedFunctions(Entities.Services.ApiTokenScopes.Parse(Scope));

    /// <summary>Its object groups; null: everywhere the person has rights.</summary>
    internal IReadOnlyList<string>? Groups() => Entities.Services.AccessRules.PerimeterOf(Perimeter);
}

/// <summary>A key as it is now: active (neither revoked nor expired), its current limit, its name.</summary>
public sealed record KeyNow(bool Active, KeyLimit? Limit, string Name);

/// <summary>Recomputes the rights of a past request (real time, console, scheduled process): those of the person, then the limit of their key.</summary>
public static class AccessInputsResolution
{
    /// <summary>Roles of the person alone, without the limit of their key: only used to say which of the person or the key lacks the right.</summary>
    internal static async Task<IReadOnlyList<string>> PersonRolesAsync(this Services.IAccessResolver resolver, AccessInputs inputs, CancellationToken ct) =>
        (await resolver.PersonAccessAsync(inputs, ct)).Roles;

    /// <summary>
    ///     Roles and rights of the person alone, without the limit of their key, computed as on the request (token roles, groups): why_hidden says
    ///     whether it is the key or the person that hides a tool.
    /// </summary>
    internal static async Task<(IReadOnlyList<string> Roles, IReadOnlyList<Entities.Models.AccessGrant> Grants)> PersonAccessAsync(this Services.IAccessResolver resolver,
        AccessInputs inputs, CancellationToken ct)
    {
        var person = await resolver.ResolveAsync(inputs.PrincipalId, inputs.DisplayName, inputs.TokenRoles, inputs.Groups, ct);
        return (inputs.RolesWith(person.Roles, person.Blocked), person.Grants);
    }

    /// <summary>
    ///     Rights recomputed as on the request: never more than the key of the call, if it came from a key; none if the source of the person was cut
    ///     or no longer has them (same question as the request asks).
    /// </summary>
    public static async Task<Entities.Models.EffectiveAccessDto> ResolveAsync(this Services.IAccessResolver resolver, AccessInputs inputs, CancellationToken ct) =>
        await resolver.GoneAsync(inputs.PrincipalId, ct)
            ? new Entities.Models.EffectiveAccessDto { PrincipalId = inputs.PrincipalId, DisplayName = inputs.DisplayName, Active = false }
            : await resolver.ResolvePresentAsync(inputs, ct);

    /// <summary>Same, for a person whose presence at their source has just been checked (request).</summary>
    internal static async Task<Entities.Models.EffectiveAccessDto> ResolvePresentAsync(this Services.IAccessResolver resolver, AccessInputs inputs, CancellationToken ct)
    {
        var access = await resolver.ResolveAsync(inputs.PrincipalId, inputs.DisplayName, inputs.TokenRoles, inputs.Groups, ct);
        return inputs.Key is null ? access : await resolver.ForKeyAsync(access, inputs.Key, ct);
    }

    /// <summary>
    ///     Rights at the set time of a scheduling: like <see cref="ResolveAsync(Services.IAccessResolver, AccessInputs, CancellationToken)" />, but if
    ///     the scheduling comes from an API/MCP key (<see cref="AccessInputs.KeyId" />) the key is read again: revoked, expired or deleted = refusal;
    ///     otherwise its current limit (rights, object groups) replaces that of the creation. A person's scheduling does not change.
    /// </summary>
    public static async Task<Entities.Models.EffectiveAccessDto> ResolveScheduledAsync(this Services.IAccessResolver resolver, AccessInputs inputs, CancellationToken ct)
    {
        if (inputs.KeyId is not { } keyId)
            return await resolver.ResolveAsync(inputs, ct);
        var key = await resolver.KeyNowAsync(keyId, ct);
        if (key is not { Active: true })
            throw new Exceptions.ScheduledKeyRefusedException(Entities.Localization.Text.F(Entities.Resources.Messages.Schedule_Key_Gone, key?.Name ?? "?"));
        return await resolver.ResolveAsync(inputs with { Key = key.Limit }, ct);
    }
}
