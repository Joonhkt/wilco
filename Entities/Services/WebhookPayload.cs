using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Outgoing webhooks (Integrations), pure core: payload sent according to the format (generic JSON, Slack, Mattermost, GitLab
///     trigger), HMAC-SHA256 signature of the payload (<see cref="SignatureHeader" /> header), displayed host, and retry rule.
/// </summary>
public static class WebhookPayload
{
    /// <summary>
    ///     Old signature header: "sha256=" followed by the hexadecimal (lowercase) HMAC-SHA256 of the payload alone, key = the secret. Kept one
    ///     version for receivers, to be removed afterwards: it does not cover the time, a captured delivery can be replayed.
    /// </summary>
    public const string SignatureHeader = "X-Wilco-Signature";

    /// <summary>
    ///     Header of the v1 signature: "v1=" followed by the hexadecimal (lowercase) HMAC-SHA256 of "&lt;X-Wilco-Timestamp&gt;.&lt;body&gt;",
    ///     key = the secret: the time is signed, the receiver rejects a delivery that is too old.
    /// </summary>
    public const string SignatureV1Header = "X-Wilco-Signature-V1";

    /// <summary>Header that carries the event identifier ("backup-failed", "test").</summary>
    public const string EventHeader = "X-Wilco-Event";

    /// <summary>Header that carries the delivery identifier (GUID), the same for all attempts of one delivery: the receiver discards a duplicate.</summary>
    public const string DeliveryHeader = "X-Wilco-Delivery";

    /// <summary>Header that carries the time of the attempt (Unix seconds, UTC): the receiver rejects a payload that is too old (replay).</summary>
    public const string TimestampHeader = "X-Wilco-Timestamp";

    /// <summary>New delivery identifier (GUID, 32 hexadecimal digits with hyphens), drawn once per delivery.</summary>
    public static string NewDeliveryId() => Guid.NewGuid().ToString("D", CultureInfo.InvariantCulture);

    /// <summary>Value of <see cref="TimestampHeader" />: Unix seconds of the instant (UTC).</summary>
    public static string Timestamp(DateTimeOffset at) => at.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

    /// <summary>Event of a "Send a test".</summary>
    public const string TestEvent = "test";

    /// <summary>
    ///     Message of "Send a test": the same for sending (API) and for "What is sent" (window), without datacenter or object, time in UTC;
    ///     <paramref name="link" />: absolute link of the Integrations page (null on the API side, set at sending).
    /// </summary>
    public static WebhookMessage TestMessage(string name, DateTimeOffset at, string? link) => new(TestEvent,
        string.Format(CultureInfo.CurrentCulture, Messages.Webhook_TestTitle, name.Trim()), Messages.Webhook_TestText, "", null, at.ToUniversalTime(), link);

    private static readonly JsonSerializerOptions _Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>JSON body sent (application/json) for this format.</summary>
    public static string Build(WebhookFormat format, WebhookMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        JsonObject body = format switch
        {
            WebhookFormat.Slack => new JsonObject { ["text"] = SlackText(message) },
            WebhookFormat.Mattermost => new JsonObject { ["text"] = MattermostText(message) },
            WebhookFormat.GitLabTrigger => new JsonObject { ["variables"] = GitLabVariables(message) },
            _ => new JsonObject
            {
                ["event"] = message.Event, ["title"] = message.Title, ["text"] = message.Text, ["datacenter"] = message.Datacenter, ["object"] = message.Subject,
                ["at"] = message.At.ToString("o", CultureInfo.InvariantCulture), ["link"] = message.Link
            }
        };
        return body.ToJsonString(_Json);
    }

    /// <summary>Signature of the payload: "sha256=&lt;hex&gt;"; null without a secret.</summary>
    public static string? Signature(string? secret, string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (string.IsNullOrEmpty(secret))
            return null;
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body));
        return "sha256=" + Convert.ToHexStringLower(hash);
    }

    /// <summary>v1 signature: "v1=&lt;hex&gt;", HMAC-SHA256 of "timestamp.body"; null without a secret.</summary>
    public static string? SignatureV1(string? secret, string timestamp, string body)
    {
        ArgumentNullException.ThrowIfNull(timestamp);
        ArgumentNullException.ThrowIfNull(body);
        if (string.IsNullOrEmpty(secret))
            return null;
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(timestamp + "." + body));
        return "v1=" + Convert.ToHexStringLower(hash);
    }

    /// <summary>Host of the address ("hooks.slack.com"); "?" if the address is unreadable. Only the host appears in the audit log and in the logs.</summary>
    public static string Host(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host : "?";

    /// <summary>
    ///     Retry? Yes without a response (unreachable host, timeout: <paramref name="status" /> null), for a server error
    ///     (5xx) or an overload (429, 408); no for a refusal (other 4xx: wrong address, token or format, a retry would change nothing).
    /// </summary>
    public static bool ShouldRetry(HttpStatusCode? status) => status switch
    {
        null => true,
        HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout => true,
        { } code => (int)code >= 500
    };

    /// <summary>Variables passed to the GitLab pipeline: WILCO_EVENT, WILCO_TITLE, WILCO_TEXT, WILCO_DATACENTER, WILCO_OBJECT, WILCO_AT, WILCO_LINK.</summary>
    public static JsonObject GitLabVariables(WebhookMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return new JsonObject
        {
            ["WILCO_EVENT"] = message.Event, ["WILCO_TITLE"] = message.Title, ["WILCO_TEXT"] = message.Text, ["WILCO_DATACENTER"] = message.Datacenter,
            ["WILCO_OBJECT"] = message.Subject ?? "", ["WILCO_AT"] = message.At.ToString("o", CultureInfo.InvariantCulture),
            ["WILCO_LINK"] = message.Link ?? ""
        };
    }

    /// <summary>Slack text (mrkdwn): title in bold, text, link "&lt;url|Ouvrir…&gt;"; &amp;, &lt; and &gt; escaped as Slack requires.</summary>
    public static string SlackText(WebhookMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var lines = new List<string> { $"*{Slack(message.Title)}*" };
        if (message.Text.Length > 0 && message.Text != message.Title)
            lines.Add(Slack(message.Text));
        if (message.Link is { Length: > 0 } link)
            lines.Add($"<{link}|{Slack(Messages.Integration_Message_Open)}>");
        return string.Join('\n', lines);
    }

    /// <summary>Mattermost text (Markdown): title in bold, text, link "[Ouvrir…](url)".</summary>
    public static string MattermostText(WebhookMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var lines = new List<string> { $"**{message.Title}**" };
        if (message.Text.Length > 0 && message.Text != message.Title)
            lines.Add(message.Text);
        if (message.Link is { Length: > 0 } link)
            lines.Add($"[{Messages.Integration_Message_Open}]({link})");
        return string.Join('\n', lines);
    }

    private static string Slack(string text) => text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal)
        .Replace(">", "&gt;", StringComparison.Ordinal);
}
