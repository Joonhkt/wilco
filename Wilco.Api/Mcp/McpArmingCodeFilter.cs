using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Wilco.Api.Auth;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Mcp;

/// <summary>Arming requests returned by the current tool call (set by <see cref="McpArmingCodeFilter" />, filled by the gate).</summary>
internal sealed class McpArmingCall
{
    private static readonly AsyncLocal<McpArmingCall?> _Current = new();

    internal static McpArmingCall? Current
    {
        get => _Current.Value;
        set => _Current.Value = value;
    }

    public IReadOnlyList<TokenArmingRequestDto> Waiting { get; set; } = [];

    /// <summary>Exact call (<see cref="TokenArmingRules.CallContent" />): what a request made by this call shows, all its approval covers.</summary>
    public string? Content { get; init; }
}

/// <summary>
///     Arming by a 4-digit code asked of the person in the MCP client (the AI asks the person for
///     the code, "4-digit code" card). When a tool returns the link of an arming request and the client can
///     ask the person a question (elicitation, form), wilco sends a code by mail to the person of the key and the client asks them
///     for it, with the action, the object and the datacenter; never by the model, never a simple "yes". Right code: the request is approved as
///     by "Allow" and the tool acts under that approval; wrong code: attempt counted and audited; too many attempts, expired code, question refused or
///     client without elicitation: the request link remains, nothing changes. Never for an API key alone (no client to ask), nor on a production
///     armed by passkey: the person signs the request on its page.
/// </summary>
internal static class McpArmingCodeFilter
{
    // Specific to the process: after a restart, an approval on a call that holds a secret is requested again.
    private static readonly byte[] _SecretKey = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);

    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Filter(McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (context, ct) =>
        {
            if (context.MatchedPrimitive is not McpServerTool tool || context.Services is not { } services)
                return await next(context, ct);
            var codes = services.GetRequiredService<McpArmingCodes>();
            var requests = services.GetRequiredService<TokenArmingService>();
            var user = services.GetRequiredService<ICurrentUserAccessor>().Current;
            if (user.TokenId is not { } tokenId)
                return await next(context, ct);

            string? note = null;
            var ask = true;
            if (McpArmingCodeRules.ChallengeOf(context.Params?.RequestState) is { } challengeId)
            {
                ask = false;
                var expiry = codes.Find(challengeId) is { } found && await requests.CodeRequestAsync(found.RequestId, user, ct) is { } pending
                    ? pending.ExpiresAt
                    : DateTimeOffset.MinValue;
                var (outcome, code) = codes.Answer(challengeId, tokenId, user.Id, AnswerOf(context.Params?.InputResponses), expiry);
                // Code used or with no attempts left: removed from the bell.
                if (outcome != McpArmingCodeOutcome.Wrong && code is not null)
                    services.GetRequiredService<BellNotices>().RemoveCode(user.Id, code.Code);
                switch (outcome)
                {
                    case McpArmingCodeOutcome.Granted:
                        await requests.GrantByCodeAsync(code!.RequestId, user, ct);
                        break;
                    case McpArmingCodeOutcome.Wrong:
                        var left = McpArmingCodeRules.Left(code!, codes.MaxAttempts);
                        await requests.CodeRefusedAsync(code!.RequestId, user, left, ct);
                        if (await requests.CodeRequestAsync(code.RequestId, user, ct) is { } again)
                            throw Ask(again, challengeId, F(Messages.Mcp_ArmingCode_Wrong, left) + " ", codes);
                        break;
                    case McpArmingCodeOutcome.TooMany:
                        await requests.CodeRefusedAsync(code!.RequestId, user, 0, ct);
                        note = Messages.Mcp_ArmingCode_TooMany;
                        break;
                    case McpArmingCodeOutcome.Expired:
                        note = Messages.Mcp_ArmingCode_Expired;
                        break;
                }
            }

            var call = new McpArmingCall
            {
                Content = TokenArmingRules.CallContent(tool.ProtocolTool.Name, context.Params?.Arguments ?? new Dictionary<string, JsonElement>(), tool.ProtocolTool.InputSchema,
                    _SecretKey)
            };
            McpArmingCall.Current = call;
            var result = await next(context, ct);
            if (note is not null && result is { IsError: not true, Content: [TextContentBlock { Text: var text }] })
                result = new CallToolResult { Content = [new TextContentBlock { Text = note + " " + text }], IsError = result.IsError };
            if (!ask || call.Waiting is not [var single] || !CanAsk(context) || codes.IsBarred(single.Id) || codes.KeyBarred(tokenId)
                || await requests.CodeRequestAsync(single.Id, user, ct) is not { } request)
                return result;

            var challenge = codes.Start(request, tokenId, user.Id);
            var seconds = (int)codes.Validity.TotalSeconds;
            if (!await services.GetRequiredService<IMcpArmingCodeSender>().SendAsync(user, challenge.Code, What(request), seconds, ct))
            {
                codes.Drop(challenge.ChallengeId);
                return result;
            }

            throw Ask(request, challenge.ChallengeId, "", codes);
        };

    /// <summary>
    ///     Can the client ask the person the question: form elicitation declared, and a way for the answer (multi round-trip
    ///     requests, or session of an "initialize" client).
    /// </summary>
    internal static bool CanAsk(RequestContext<CallToolRequestParams> context) =>
        // 2026-07-28: capabilities declared in the request itself (_meta); before: those of the session's handshake.
        (context.JsonRpcRequest?.Context?.ClientCapabilities ?? context.Server?.ClientCapabilities)?.Elicitation is { } elicitation
        && (elicitation.Form is not null || elicitation.Url is null)
        && context.Server is { } server && (server.IsMrtrSupported || server.SessionId is not null);

    /// <summary>What the person reads in the question and in the mail: the action and the object, then the datacenter.</summary>
    private static string What(TokenArmingRequestDto request) => F(Messages.Mcp_ArmingCode_What, request.Summary, request.TargetName ?? request.DatacenterName);

    private static InputRequiredException Ask(TokenArmingRequestDto request, string challengeId, string prefix, McpArmingCodes codes) =>
        new(new Dictionary<string, InputRequest>
        {
            [McpArmingCodeRules.InputKey] = InputRequest.ForElicitation(new ElicitRequestParams
            {
                Message = prefix + F(Messages.Mcp_ArmingCode_Ask, request.TokenName, What(request), Validity(codes.Validity)),
                RequestedSchema = new ElicitRequestParams.RequestSchema
                {
                    Properties = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>
                    {
                        [McpArmingCodeRules.CodeField] = new ElicitRequestParams.StringSchema
                        {
                            Title = Messages.Mcp_ArmingCode_Field, MinLength = Entities.Validation.ArmingCode.Length, MaxLength = 16
                        }
                    },
                    Required = [McpArmingCodeRules.CodeField]
                }
            })
        }, McpArmingCodeRules.State(challengeId));

    /// <summary>
    ///     Validity announced in the question, never longer than the real one: in seconds under 2 minutes, otherwise in whole minutes rounded
    ///     down.
    /// </summary>
    internal static string Validity(TimeSpan validity) =>
        validity.TotalSeconds < 120 ? F(Messages.Mcp_ArmingCode_Seconds, (int)validity.TotalSeconds) : F(Messages.Mcp_ArmingCode_Minutes, (int)validity.TotalMinutes);

    /// <summary>Code typed by the person; null if they declined or closed the question, or if the answer cannot be read.</summary>
    private static string? AnswerOf(IDictionary<string, InputResponse>? responses)
    {
        if (responses?.TryGetValue(McpArmingCodeRules.InputKey, out var response) != true || response is null)
            return null;
        var result = response.Deserialize(InputResponse.ElicitResultJsonTypeInfo);
        return result is { IsAccepted: true, Content: { } content } && content.TryGetValue(McpArmingCodeRules.CodeField, out var value)
                                                                    && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }
}
