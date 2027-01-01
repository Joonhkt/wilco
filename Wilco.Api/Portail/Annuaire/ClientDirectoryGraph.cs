using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Portail.Annuaire;

/// <summary>Graph token of the operator signed in to the clients' tenant (in the directory's memory only); null without a valid sign-in.</summary>
public interface IClientDirectoryToken
{
    string? GraphToken { get; }
}

/// <summary>
///     Graph actions on the portal account of a client, with the operator's delegated token (device code sign-in, no
///     application permission): "client-&lt;nom&gt;" security groups, local accounts (one-time code by e-mail), members.
///     Without sign-in: refusal "sign in"; a refusal from Graph: its code and its message.
/// </summary>
public interface IClientDirectoryGraph
{
    bool SignedIn { get; }

    Task<string> CreateGroupAsync(string name, CancellationToken ct);

    /// <summary>Group name, null if it no longer exists.</summary>
    Task<string?> GroupNameAsync(string groupId, CancellationToken ct);

    Task RenameGroupAsync(string groupId, string name, CancellationToken ct);

    /// <summary>Group deleted; already absent: nothing.</summary>
    Task DeleteGroupAsync(string groupId, CancellationToken ct);

    /// <summary>Local account whose sign-in address is this one ("emailAddress" identity of the domain), null otherwise.</summary>
    Task<string?> FindAccountAsync(string email, string domain, CancellationToken ct);

    /// <summary>Local account created, one-time code sign-in; its random password is neither kept nor shown.</summary>
    Task<string> CreateAccountAsync(string email, string domain, string displayName, CancellationToken ct);

    /// <summary>Groups the account is a member of (identifiers).</summary>
    Task<IReadOnlyList<string>> AccountGroupsAsync(string accountId, CancellationToken ct);

    /// <summary>Everything the account is attached to (identifiers): groups, roles of the directory, administrative units.</summary>
    Task<IReadOnlyList<string>> AccountMembershipsAsync(string accountId, CancellationToken ct);

    /// <summary>Account added to the group; already a member: nothing.</summary>
    Task AddMemberAsync(string groupId, string accountId, CancellationToken ct);

    /// <summary>Account removed from the group; already out: nothing.</summary>
    Task RemoveMemberAsync(string groupId, string accountId, CancellationToken ct);

    /// <summary>Account deleted; already absent: nothing.</summary>
    Task DeleteAccountAsync(string accountId, CancellationToken ct);
}

internal sealed class ClientDirectoryGraph(IHttpClientFactory http, IClientDirectoryToken token) : IClientDirectoryGraph
{
    public bool SignedIn => token.GraphToken is not null;

    public async Task<string> CreateGroupAsync(string name, CancellationToken ct)
    {
        var cree = await ExigerAsync(HttpMethod.Post, "/groups", new JsonObject
        {
            ["displayName"] = name, ["mailEnabled"] = false, ["mailNickname"] = name, ["securityEnabled"] = true,
            ["description"] = Entities.Localization.AppIdentity.Name + " : compte du portail de ce client",
        }, ct);
        return cree?["id"]?.GetValue<string>() is { } id && Entities.Validation.ClientDirectoryGroupRules.IsGroupId(id)
            ? id.ToLowerInvariant()
            : throw ApiException.BadRequest(Messages.Error_ClientGroup_Graph, "POST /groups: id");
    }

    public async Task<string?> GroupNameAsync(string groupId, CancellationToken ct)
    {
        var lu = await EnvoyerAsync(HttpMethod.Get, $"/groups/{Id(groupId)}?$select=id,displayName", null, ct);
        return lu.Statut == HttpStatusCode.NotFound ? null : Exiger(lu)?["displayName"]?.GetValue<string>() ?? "";
    }

    public Task RenameGroupAsync(string groupId, string name, CancellationToken ct) =>
        ExigerAsync(HttpMethod.Patch, $"/groups/{Id(groupId)}", new JsonObject { ["displayName"] = name, ["mailNickname"] = name }, ct);

    public Task DeleteGroupAsync(string groupId, CancellationToken ct) => SansAbsentAsync(HttpMethod.Delete, $"/groups/{Id(groupId)}", ct);

    public async Task<string?> FindAccountAsync(string email, string domain, CancellationToken ct)
    {
        var adresse = ClientPortalAccountRules.NormalizeEmail(email) ?? throw ApiException.Validation(Messages.Error_ClientAccount_Email);
        var filtre = Uri.EscapeDataString($"identities/any(c:c/issuerAssignedId eq '{adresse}' and c/issuer eq '{domain.Replace("'", "''", StringComparison.Ordinal)}')");
        var lu = await ExigerAsync(HttpMethod.Get, $"/users?$filter={filtre}&$select=id", null, ct);
        return (lu?["value"] as JsonArray)?.OfType<JsonObject>().Select(u => u["id"]?.GetValue<string>()).FirstOrDefault(i => i is not null)?.ToLowerInvariant();
    }

    public async Task<string> CreateAccountAsync(string email, string domain, string displayName, CancellationToken ct)
    {
        var adresse = ClientPortalAccountRules.NormalizeEmail(email) ?? throw ApiException.Validation(Messages.Error_ClientAccount_Email);
        var cree = await ExigerAsync(HttpMethod.Post, "/users", new JsonObject
        {
            ["displayName"] = displayName,
            ["mail"] = adresse,
            ["identities"] = new JsonArray(new JsonObject { ["signInType"] = "emailAddress", ["issuer"] = domain, ["issuerAssignedId"] = adresse }),
            // Graph requires a password; the portal sign-in goes through the one-time code: that password is neither kept nor shown.
            ["passwordProfile"] = new JsonObject { ["password"] = MotDePasseJetable(), ["forceChangePasswordNextSignIn"] = false },
            ["passwordPolicies"] = "DisablePasswordExpiration",
        }, ct);
        return cree?["id"]?.GetValue<string>()?.ToLowerInvariant() ?? throw ApiException.BadRequest(Messages.Error_ClientGroup_Graph, "POST /users: id");
    }

    public async Task<IReadOnlyList<string>> AccountGroupsAsync(string accountId, CancellationToken ct) =>
        Identifiants((await AppartenancesAsync(accountId, ct)).Where(g => g["@odata.type"]?.GetValue<string>() is null or "#microsoft.graph.group"));

    public async Task<IReadOnlyList<string>> AccountMembershipsAsync(string accountId, CancellationToken ct) => Identifiants(await AppartenancesAsync(accountId, ct));

    private static List<string> Identifiants(IEnumerable<JsonObject> objets) =>
        [.. objets.Select(o => o["id"]?.GetValue<string>()?.ToLowerInvariant()).OfType<string>()];

    // An answer without a list is not an empty one: an account would be deleted, or taken for a free one, because of it.
    private async Task<IEnumerable<JsonObject>> AppartenancesAsync(string accountId, CancellationToken ct)
    {
        var lu = await EnvoyerAsync(HttpMethod.Get, $"/users/{Id(accountId)}/memberOf?$select=id&$top=999", null, ct);
        if (lu.Statut == HttpStatusCode.NotFound)
            return [];
        return (Exiger(lu)?["value"] as JsonArray ?? throw ApiException.BadRequest(Messages.Error_ClientGroup_Graph, "GET /users/memberOf: value")).OfType<JsonObject>();
    }

    public async Task AddMemberAsync(string groupId, string accountId, CancellationToken ct)
    {
        var lu = await EnvoyerAsync(HttpMethod.Post, $"/groups/{Id(groupId)}/members/$ref",
            new JsonObject { ["@odata.id"] = $"{RegleAnnuaire.Graph}/directoryObjects/{Id(accountId)}" }, ct);
        // Already a member: Graph answers 400 "One or more added object references already exist".
        if (lu.Statut == HttpStatusCode.BadRequest && (lu.Corps?["error"]?["message"]?.GetValue<string>() ?? "").Contains("already exist", StringComparison.OrdinalIgnoreCase))
            return;
        Exiger(lu);
    }

    public Task RemoveMemberAsync(string groupId, string accountId, CancellationToken ct) =>
        SansAbsentAsync(HttpMethod.Delete, $"/groups/{Id(groupId)}/members/{Id(accountId)}/$ref", ct);

    public Task DeleteAccountAsync(string accountId, CancellationToken ct) => SansAbsentAsync(HttpMethod.Delete, $"/users/{Id(accountId)}", ct);

    /// <summary>Object identifier alone in a path (GUID), never typed text.</summary>
    private static string Id(string id) => Guid.TryParseExact(id, "D", out var g) ? g.ToString("D") : throw ApiException.Validation(Messages.Error_ClientGroup_Id);

    private static string MotDePasseJetable()
    {
        const string Lettres = "abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        // The four families required by Entra, then 28 characters drawn at random.
        return RandomNumberGenerator.GetString("abcdefghijkmnopqrstuvwxyz", 1) + RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZ", 1)
               + RandomNumberGenerator.GetString("23456789", 1) + RandomNumberGenerator.GetString("!#%+-=?@_", 1) + RandomNumberGenerator.GetString(Lettres, 28);
    }

    private async Task SansAbsentAsync(HttpMethod methode, string chemin, CancellationToken ct)
    {
        var lu = await EnvoyerAsync(methode, chemin, null, ct);
        if (lu.Statut != HttpStatusCode.NotFound)
            Exiger(lu);
    }

    private async Task<JsonNode?> ExigerAsync(HttpMethod methode, string chemin, JsonObject? corps, CancellationToken ct) =>
        Exiger(await EnvoyerAsync(methode, chemin, corps, ct));

    private static JsonNode? Exiger(Reponse reponse)
    {
        if ((int)reponse.Statut is >= 200 and < 300)
            return reponse.Corps;
        if (reponse.Statut is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            throw ApiException.BadRequest(Messages.Error_ClientGroup_Graph, Messages.Error_PortailAnnuaire_Rights);
        var erreur = reponse.Corps?["error"];
        throw ApiException.BadRequest(Messages.Error_ClientGroup_Graph,
            $"HTTP {(int)reponse.Statut} {erreur?["code"]?.GetValue<string>()}: {erreur?["message"]?.GetValue<string>()}".Trim());
    }

    private async Task<Reponse> EnvoyerAsync(HttpMethod methode, string chemin, JsonObject? corps, CancellationToken ct)
    {
        var jeton = token.GraphToken ?? throw ApiException.InvalidState(Messages.Error_PortailAnnuaire_SignIn);
        using var requete = new HttpRequestMessage(methode, RegleAnnuaire.Graph + chemin);
        requete.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jeton);
        if (corps is not null)
            requete.Content = new StringContent(corps.ToJsonString(), Encoding.UTF8, "application/json");
        HttpStatusCode statut;
        string texte;
        try
        {
            using var reponse = await http.CreateClient(ClientDirectoryProvisioner.HttpClientName).SendAsync(requete, ct);
            statut = reponse.StatusCode;
            texte = await reponse.Content.ReadAsStringAsync(ct);
        }
        // Graph unreachable or silent: a refusal like a Graph error, audited and caught by the caller (the following clients go on).
        catch (Exception ex) when (ex is HttpRequestException or IOException or TimeoutException || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw ApiException.BadRequest(Messages.Error_ClientGroup_Graph, $"{methode}: {ex.Message}");
        }

        JsonNode? lu;
        try
        {
            lu = string.IsNullOrWhiteSpace(texte) ? null : JsonNode.Parse(texte);
        }
        catch (JsonException)
        {
            lu = null;
        }

        return new Reponse(statut, lu);
    }

    private sealed record Reponse(HttpStatusCode Statut, JsonNode? Corps);
}
