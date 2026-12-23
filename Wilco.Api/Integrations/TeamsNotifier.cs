using System.Text;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Wilco.Api.Integrations;

/// <summary>Messages in a Teams channel, through its "Workflows" webhook.</summary>
public interface ITeamsNotifier
{
    /// <summary>Posts the card; <see cref="IntegrationException" /> on failure (the message never quotes the full URL).</summary>
    Task SendAsync(string webhookUrl, TeamsMessage message, CancellationToken ct);
}

/// <summary>POST of the Adaptive Card to the webhook URL (named HTTP client "teams", replaceable by the tests).</summary>
internal sealed class TeamsNotifier(IHttpClientFactory http, ILogger<TeamsNotifier> logger) : ITeamsNotifier
{
    public const string HttpClientName = "teams";

    public async Task SendAsync(string webhookUrl, TeamsMessage message, CancellationToken ct)
    {
        // The URL carries the webhook signature (sig=…): only the host appears in errors and logs.
        var host = Host(webhookUrl);
        var client = http.CreateClient(HttpClientName);
        using var content = new StringContent(TeamsCard.Build(message), Encoding.UTF8, "application/json");
        HttpResponseMessage response;
        try
        {
            response = await client.PostAsync(webhookUrl, content, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new IntegrationException(F(Messages.Error_Integration_TeamsUnreachable, host, ex.Message),
                ex.GetType().Name + " : " + ex.Message);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                logger.LogWarning("Message Teams refusé par {Host} (HTTP {Status}) : {Body}", host, (int)response.StatusCode, IntegrationException.BodyForLog(body));
                throw new IntegrationException(
                    F(Messages.Error_Integration_TeamsRefused, (int)response.StatusCode, response.ReasonPhrase),
                    IntegrationException.ResponseSummary((int)response.StatusCode, response.ReasonPhrase, body.Length));
            }
        }

        logger.LogInformation("Message Teams « {Title} » accepté par {Host}", message.Title, host);
    }

    internal static string Host(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : "?";
}
