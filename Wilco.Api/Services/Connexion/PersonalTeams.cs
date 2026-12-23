using System.Net;
using System.Text.Json.Nodes;
using Entities.Resources;
using Wilco.Api.Integrations;
using static Entities.Localization.Text;

namespace Wilco.Api.Services.Connexion;

/// <summary>Person found in Entra ID: object identifier (the destination of a Teams message) and name.</summary>
internal sealed record PersonalTeamsUser(string ObjectId, string DisplayName);

/// <summary>
///     Teams direct message to a person through Microsoft Graph, with the application token of the Entra ID already connected to wilco:
///     a Teams activity feed notification (<c>sendActivityNotification</c>, application permission <c>TeamsActivity.Send</c>). Free chat
///     by an application does not exist in Graph outside migration: this is the only way without a Teams bot.
/// </summary>
internal interface IPersonalTeams
{
    /// <summary>Is Entra ID connected to wilco (an active Entra ID provider)?</summary>
    Task<bool> ReadyAsync(CancellationToken ct);

    /// <summary>The person by their address; null: Entra ID absent or person not found.</summary>
    Task<PersonalTeamsUser?> FindAsync(string email, CancellationToken ct);

    /// <summary><see cref="IntegrationException" /> on failure (permission not granted, Teams application not installed for the person).</summary>
    Task SendAsync(string objectId, string title, string text, string? link, CancellationToken ct);
}

internal sealed class GraphPersonalTeams(ISignInSecrets secrets, GraphClient graph) : IPersonalTeams
{
    /// <summary>Activity type declared by wilco's Teams application (its manifest: template "{message}").</summary>
    internal const string ActivityType = Entities.Services.TeamsAppManifestRules.ActivityType;

    public async Task<bool> ReadyAsync(CancellationToken ct) => await ProviderAsync(ct) is not null;

    public async Task<PersonalTeamsUser?> FindAsync(string email, CancellationToken ct)
    {
        if (await ProviderAsync(ct) is not { } provider)
            return null;
        return await graph.FindUserAsync(provider, email, ct) is { Id.Length: > 0 } user ? new PersonalTeamsUser(user.Id, user.DisplayName) : null;
    }

    public async Task SendAsync(string objectId, string title, string text, string? link, CancellationToken ct)
    {
        var provider = await ProviderAsync(ct) ?? throw new IntegrationException(Messages.Notif_Teams_NoEntra);
        var body = Body(title, text, link);
        var status = await graph.PostAsync(provider, $"/users/{Uri.EscapeDataString(objectId)}/teamwork/sendActivityNotification", body, ct);
        if (status is HttpStatusCode.NoContent or HttpStatusCode.OK or HttpStatusCode.Accepted)
            return;
        throw new IntegrationException(status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized
            ? Messages.Notif_Teams_Permission
            : status == HttpStatusCode.NotFound ? Messages.Notif_Teams_NotInstalled : F(Messages.Notif_Teams_Failed, (int)status));
    }

    /// <summary>Graph payload: the subject (title and link), the preview and the text (bounded), with nothing else about the person.</summary>
    internal static JsonObject Body(string title, string text, string? link) => new()
    {
        ["topic"] = new JsonObject { ["source"] = "text", ["value"] = Cut(title, 120), ["webUrl"] = link ?? "https://teams.microsoft.com" },
        ["activityType"] = ActivityType,
        ["previewText"] = new JsonObject { ["content"] = Cut(text, 150) },
        ["templateParameters"] = new JsonArray(new JsonObject { ["name"] = "message", ["value"] = Cut(title, 200) })
    };

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..(max - 1)] + "…";

    private async Task<OidcProvider?> ProviderAsync(CancellationToken ct) =>
        (await secrets.ProvidersAsync(ct)).FirstOrDefault(p => p.Kind == Entities.Models.SignInProviderKind.Entra);
}
