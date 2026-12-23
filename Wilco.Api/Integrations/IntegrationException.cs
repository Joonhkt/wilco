using Entities.Services;

namespace Wilco.Api.Integrations;

/// <summary>
///     Failure of a channel (unreachable server, refusal, unreadable response): readable message in French and technical details. Neither
///     one contains a secret (password, full webhook URL, API key).
/// </summary>
public sealed class IntegrationException(string message, string? technicalDetails = null, Exception? inner = null) : Exception(message, inner)
{
    public string? TechnicalDetails { get; } = technicalDetails;

    /// <summary>
    ///     Detail of a refused response, without its body: testing a free-form address must not be usable to read what a service on the
    ///     internal network answers. The body only goes to the server log (<see cref="BodyForLog" />).
    /// </summary>
    public static string ResponseSummary(int status, string? reason, int bodyLength) =>
        $"HTTP {status} {reason}, {bodyLength} octet(s) de réponse (corps dans le journal du serveur)".Replace("  ", " ", StringComparison.Ordinal);

    /// <summary>Body of a refused response for the server log, capped at 2,000 characters.</summary>
    public static string BodyForLog(string body) => TextRules.Cut(body, 2000);
}
