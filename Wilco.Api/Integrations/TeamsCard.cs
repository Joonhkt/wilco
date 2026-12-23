using System.Text.Json.Nodes;

namespace Wilco.Api.Integrations;

/// <summary>Button of a card (Action.OpenUrl).</summary>
public sealed record TeamsAction(string Title, string Url);

/// <summary>Teams message: title, text, details (FactSet) and buttons.</summary>
public sealed record TeamsMessage
{
    public required string Title { get; init; }
    public required string Text { get; init; }
    public IReadOnlyList<NotificationFact> Facts { get; init; } = [];
    public IReadOnlyList<TeamsAction> Actions { get; init; } = [];
}

/// <summary>
///     Pure core: payload of a Teams "Workflows" webhook ("Post to a channel when a webhook request is received"):
///     a message whose attachment is an Adaptive Card 1.4 (title, text, details, buttons to URLs).
/// </summary>
internal static class TeamsCard
{
    public const string AdaptiveCardContentType = "application/vnd.microsoft.card.adaptive";

    /// <summary>Text kept in the card: Teams refuses messages that are too heavy (about 28 KB).</summary>
    internal const int MaxTextLength = 4000;

    public static string Build(TeamsMessage message)
    {
        var body = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "TextBlock", ["text"] = NotificationFormat.SingleLine(message.Title), ["weight"] = "Bolder", ["size"] = "Medium", ["wrap"] = true
            },
            new JsonObject { ["type"] = "TextBlock", ["text"] = Truncate(message.Text.Trim()), ["wrap"] = true }
        };
        if (message.Facts.Count > 0)
        {
            var facts = new JsonArray();
            foreach (var fact in message.Facts)
                facts.Add(new JsonObject { ["title"] = fact.Label, ["value"] = fact.Value });
            body.Add(new JsonObject { ["type"] = "FactSet", ["facts"] = facts });
        }

        var card = new JsonObject
        {
            ["$schema"] = "http://adaptivecards.io/schemas/adaptive-card.json",
            ["type"] = "AdaptiveCard",
            ["version"] = "1.4",
            ["body"] = body
        };
        // Only absolute http(s) URLs make a button: a relative link would not open from Teams.
        var actions = new JsonArray();
        foreach (var action in message.Actions.Where(a => Uri.TryCreate(a.Url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"))
            actions.Add(new JsonObject { ["type"] = "Action.OpenUrl", ["title"] = action.Title, ["url"] = action.Url });
        if (actions.Count > 0)
            card["actions"] = actions;

        var payload = new JsonObject
        {
            ["type"] = "message",
            ["attachments"] = new JsonArray { new JsonObject { ["contentType"] = AdaptiveCardContentType, ["contentUrl"] = null, ["content"] = card } }
        };
        return payload.ToJsonString();
    }

    private static string Truncate(string text) => text.Length <= MaxTextLength ? text : text[..(MaxTextLength - 1)] + "…";
}
