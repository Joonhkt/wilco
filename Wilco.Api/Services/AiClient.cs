using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta;
using Anthropic.Models.Beta.Messages;
using Entities.Resources;
using Entities.Settings;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>A call to the model: key, model, length, timeout, instructions and message (already masked).</summary>
public sealed record AiCall(string ApiKey, string Model, int MaxTokens, TimeSpan Timeout, string System, string User)
{
    /// <summary>Never the key or the content in a log.</summary>
    public override string ToString() => $"AiCall {{ Model = {Model}, MaxTokens = {MaxTokens} }}";
}

/// <summary>Raw answer of the model (unformatted text), refusal, tokens consumed.</summary>
public sealed record AiCompletion(string? Text, bool Refused, string? StopReason, long InputTokens, long OutputTokens);

/// <summary>Call to the model, replaceable (tests: NSubstitute; demo without a key: <see cref="DemoAiClient" />).</summary>
public interface IAiClient
{
    /// <summary>Sends the call; a Claude API error becomes an <see cref="ApiException" /> with a short message.</summary>
    Task<AiCompletion> CompleteAsync(AiCall call, CancellationToken ct);
}

/// <summary>
///     Claude API through Anthropic's official .NET SDK ("Anthropic" package): low effort, no thinking setting (Opus 5.5 always
///     keeps it), "default" server-side fallback (server-side-fallback beta) so that a policy refusal is taken over by another model.
/// </summary>
internal sealed class AnthropicAiClient(ILogger<AnthropicAiClient> logger) : IAiClient, IDisposable
{
    private readonly Lock _Lock = new();
    private AnthropicClient? _Client;
    private string? _ClientFor;

    /// <summary>Tests: HTTP transport replaced (no real call).</summary>
    internal HttpMessageHandler? Handler { get; init; }

    public async Task<AiCompletion> CompleteAsync(AiCall call, CancellationToken ct)
    {
        var parameters = new MessageCreateParams
        {
            Model = call.Model,
            MaxTokens = call.MaxTokens,
            System = call.System,
            Messages = [new BetaMessageParam { Role = Role.User, Content = call.User }],
            OutputConfig = new BetaOutputConfig { Effort = Effort.Low },
            Betas = [AnthropicBeta.ServerSideFallback2026_07_01],
            Fallbacks = new Default()
        };

        // End-to-end timeout: the SDK retries a call that is too slow or in error (2 times), its own timeout only applies per attempt.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(call.Timeout);
        try
        {
            var message = await Client(call).WithOptions(o => o with { Timeout = call.Timeout }).Beta.Messages.Create(parameters, deadline.Token);
            var refused = message.StopReason?.Raw() == "refusal";
            var text = refused ? null : AnswerText(message.Content);
            return new AiCompletion(text, refused, message.StopReason?.Raw(), message.Usage.InputTokens, message.Usage.OutputTokens);
        }
        catch (AnthropicUnauthorizedException)
        {
            logger.LogWarning("IA : clé d'API refusée (401)");
            throw ApiException.ConnectorUnavailable(Messages.Ai_KeyRejected);
        }
        catch (AnthropicForbiddenException)
        {
            logger.LogWarning("IA : accès refusé (403)");
            throw ApiException.ConnectorUnavailable(Messages.Ai_KeyRejected);
        }
        catch (AnthropicRateLimitException)
        {
            logger.LogWarning("IA : limite de débit atteinte (429)");
            throw ApiException.ConnectorUnavailable(Messages.Ai_Busy);
        }
        catch (Anthropic5xxException ex) when ((int)ex.StatusCode == 529)
        {
            logger.LogWarning("IA : service surchargé (529)");
            throw ApiException.ConnectorUnavailable(Messages.Ai_Busy);
        }
        catch (AnthropicNotFoundException)
        {
            logger.LogWarning("IA : modèle {Model} inconnu (404)", call.Model);
            throw ApiException.ConnectorUnavailable(Messages.Ai_ModelUnknown);
        }
        catch (Anthropic5xxException ex)
        {
            logger.LogWarning("IA : erreur du service ({Status})", (int)ex.StatusCode);
            throw ApiException.ConnectorUnavailable(Messages.Ai_Unreachable);
        }
        catch (AnthropicIOException ex)
        {
            logger.LogWarning("IA : service injoignable ({Error})", ex.GetType().Name);
            throw ApiException.ConnectorUnavailable(Messages.Ai_Unreachable);
        }
        catch (AnthropicApiException ex)
        {
            logger.LogWarning("IA : appel refusé ({Status})", (int)ex.StatusCode);
            throw ApiException.ConnectorUnavailable(Messages.Ai_Unavailable);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("IA : pas de réponse en {Seconds} s", call.Timeout.TotalSeconds);
            throw ApiException.ConnectorUnavailable(Messages.Ai_Unreachable);
        }
        catch (AnthropicException ex)
        {
            logger.LogWarning("IA : réponse illisible ({Error})", ex.GetType().Name);
            throw ApiException.ConnectorUnavailable(Messages.Ai_Unavailable);
        }
    }

    // Response text: only that of the last model that answered (a "fallback" block separates each takeover; what precedes it
    // is the partial output of the model that declined).
    private static string AnswerText(IReadOnlyList<BetaContentBlock> content)
    {
        var text = new System.Text.StringBuilder();
        foreach (var block in content)
        {
            if (block.TryPickFallback(out _))
                text.Clear();
            else if (block.TryPickText(out var part))
                text.Append(part.Text);
        }

        return text.ToString();
    }

    // One client per key: reused from one call to the next (connections kept), rebuilt only when the key changes. The timeout (that of
    // the explanation and that of the advice may differ) is passed to each call, without recreating the client. The old client (and its key) is
    // released once the longest possible call timeout has passed: a call still running with it finishes first.
    private AnthropicClient Client(AiCall call)
    {
        lock (_Lock)
        {
            if (_Client is null || _ClientFor != call.ApiKey)
            {
                if (_Client is { } old)
                    _ = ReleaseLaterAsync(old);
                _Client = Handler is null
                    ? new AnthropicClient { ApiKey = call.ApiKey }
                    : new AnthropicClient { ApiKey = call.ApiKey, HttpClient = new HttpClient(Handler, false) { Timeout = Timeout.InfiniteTimeSpan } };
                _ClientFor = call.ApiKey;
            }

            return _Client;
        }
    }

    private static async Task ReleaseLaterAsync(AnthropicClient client)
    {
        await Task.Delay(TimeSpan.FromSeconds((AiSettings.TimeoutSeconds.Max ?? 300) + 30));
        client.Dispose();
    }

    public void Dispose() => _Client?.Dispose();
}

/// <summary>Demo without a key (Ui:Edition "Demo"): a plausible explanation specific to the alert's family (<see cref="DemoAiAnswers" />), without a call.</summary>
internal sealed class DemoAiClient : IAiClient
{
    public Task<AiCompletion> CompleteAsync(AiCall call, CancellationToken ct) =>
        Task.FromResult(new AiCompletion(DemoAiAnswers.For(call.User), false, "end_turn", 0, 0));
}
