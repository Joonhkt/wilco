using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Caching.Memory;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     "Explain": a Health alert or a failed task explained by Claude in three sentences at most. Only sends the
///     masked text (<see cref="AiExplainRules.Redact" />), the check name and the object type; same alert = same answer
///     for the duration of the cache; the call is logged without its content. Key: Settings, otherwise ANTHROPIC_API_KEY, otherwise (demo)
///     simulated answers.
/// </summary>
public interface IAiExplainService
{
    Task<AiStatusDto> GetStatusAsync(CancellationToken ct);
    Task<AiExplanationDto> ExplainAsync(AiExplainRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     "It doesn't work": other solutions, the AI receiving those already proposed and the action launched; after the last allowed
    ///     attempt ("ia.essais"), no more calls: the text ready to copy.
    /// </summary>
    Task<AiExplanationDto> RetryAsync(long id, AppUser user, CancellationToken ct);

    /// <summary>Action launched from a solution and its outcome (masked): taken up by the next "It doesn't work".</summary>
    Task ReportGestureAsync(long id, AiGestureReport report, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Target of this person's conversation ("Run" and ready terminal check it); 404 if it does not exist or is not
    ///     theirs; null: conversation without a VM.
    /// </summary>
    Task<AiTargetRef?> TargetAsync(long id, AppUser user, CancellationToken ct);

    /// <summary>Read command run ("Run") and its output, kept with the last turn: taken up (masked) by the following "It doesn't work".</summary>
    Task RecordRunAsync(long id, AiCommandRunDto run, AppUser user, CancellationToken ct);

    Task<IReadOnlyList<AiConversationSummaryDto>> ListConversationsAsync(AppUser user, CancellationToken ct);

    Task<AiConversationDto> GetConversationAsync(long id, AppUser user, CancellationToken ct);

    Task DeleteConversationAsync(long id, AppUser user, CancellationToken ct);

    Task<int> DeleteConversationsAsync(AppUser user, CancellationToken ct);

    /// <summary>Saves the API key (encrypted); audited without the key.</summary>
    Task<AiStatusDto> SetKeyAsync(string key, AppUser user, CancellationToken ct);

    /// <summary>Removes the entered key; audited.</summary>
    Task<AiStatusDto> DeleteKeyAsync(AppUser user, CancellationToken ct);

    /// <summary>
    ///     Proposed backup e-mail template: the wish (masked) and the current template, never backup data; to be reviewed
    ///     in the preview, nothing is saved here.
    /// </summary>
    Task<AiMailTemplateDto> ProposeMailTemplateAsync(AiMailTemplateRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Short text asked to the AI by a process (recommendation of the report e-mail, facts already without names); null: AI off, no key,
    ///     refusal, truncated answer or error. Demo without a key: <paramref name="demoAnswer" />, without a call.
    /// </summary>
    Task<string?> CompleteAsync(string system, string prompt, int maxTokens, string demoAnswer, CancellationToken ct);

    /// <summary>
    ///     Question asked by a person (Load report): the text already masked, never a key or an address. AI off or without a key:
    ///     "AI disabled or without a key" conflict; Claude API error: its short message. Null: refusal or truncated answer. Demo without a key:
    ///     <paramref name="demoAnswer" />, without a call.
    /// </summary>
    Task<string?> AskAsync(string system, string prompt, int maxTokens, string demoAnswer, AppUser user, string usage, CancellationToken ct);
}

internal sealed class AiExplainService(
    IAiClient client,
    IAiKeyStore keys,
    ISettingsService settings,
    IMemoryCache cache,
    IConfiguration configuration,
    IAuditService audit,
    IAiKnownNames known,
    IAiConversationStore conversations,
    TimeProvider time,
    ILogger<AiExplainService> logger,
    IHttpContextAccessor? http = null,
    IAccessContext? access = null,
    IInventoryService? inventory = null) : IAiExplainService
{
    /// <summary>Maximum conversations listed in the tab (the most recent ones).</summary>
    private const int MaxListed = 200;

    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    /// <summary>Environment variable read when no key has been entered.</summary>
    internal const string EnvironmentKey = "ANTHROPIC_API_KEY";

    internal const string DemoEdition = Entities.Constants.Product.DemoEdition;

    private static readonly DemoAiClient _Demo = new();

    public async Task<AiStatusDto> GetStatusAsync(CancellationToken ct)
    {
        var (_, source) = await KeyAsync(ct);
        var enabled = settings.GetBoolean(AiSettings.Enabled);
        return new AiStatusDto { Enabled = enabled, Source = source, Available = enabled && source != AiKeySource.None };
    }

    public async Task<AiExplanationDto> ExplainAsync(AiExplainRequest request, AppUser user, CancellationToken ct)
    {
        if (AiExplainRules.Validate(request) is { } error)
            throw ApiException.Validation(error);
        var (key, source) = await RequireKeyAsync(ct);

        var model = settings.GetText(AiSettings.Model).Trim();
        // Names of the alert and known names from the inventory and the registry; the check and the object type are masked too.
        IReadOnlyList<string?> names = [.. request.Names, .. await known.GetAsync(ct)];
        var text = AiExplainRules.Redact(request.Text, names);
        var check = AiExplainRules.RedactLabel(request.Check, names);
        var kind = AiExplainRules.RedactLabel(request.Kind, names);
        // Actions offered (already filtered by the person's right on the object) and screens: same alert with other actions = other answer.
        var offered = request.Actions.Distinct().ToList();
        var screens = AiFixRules.Screens(request.Target is not null);
        var context = AiExplainRules.RedactLabel(request.Context, names);
        var sent = AiExplainRules.UserPrompt(check, kind, text, context);
        // Interface language: the answer follows it, and a cached answer is that of the same language; the same text seen from another
        // screen (context) = other question, other answer.
        var cacheKey = "ai:" + AiExplainRules.CacheKey(model, check, kind, text) + ":" + string.Join(',', offered) + ":" + string.Join(',', screens) + ":" + Language
                       + ":" + AiExplainRules.CacheKey(model, "", "", context ?? "");
        var fromCache = cache.TryGetValue(cacheKey, out AiExplanationDto? explanation) && explanation is not null;
        if (!fromCache || explanation is null)
        {
            var completion = await CallAsync(key, source, model, sent + "\n" + AiFixRules.Guide(offered, screens), user, check, kind, ct);
            // Solution lines removed from the text; an action or a screen outside those offered is ignored (the model only proposes).
            var parsed = AiFixRules.Parse(completion.Text, offered, screens);
            if (completion.Refused || AiExplainRules.Clean(parsed.Text) is not { } answer)
                return new AiExplanationDto { Text = Messages.Ai_Unavailable, Refused = true };
            explanation = new AiExplanationDto { Text = answer, Solutions = parsed.Solutions };
            cache.Set(cacheKey, explanation, TimeSpan.FromHours(settings.GetInteger(AiSettings.CacheHours)));
        }
        else
            logger.LogInformation("IA : explication reprise du cache pour {User} ({Check})", user.Email, check);
        // The cache keeps the answer with its aliases (same text, other real names possible): the real names are put back after it.
        explanation = AiExplainRules.RestoreAliases(explanation, request.Aliases);

        // History (Conversations tab): what was sent, already masked; the full masked log for the text to copy.
        var now = time.GetUtcNow();
        await conversations.PurgeAsync(now.AddDays(-settings.GetInteger(AiSettings.ConversationDays)), ct);
        var target = request.Target;
        var row = new AiConversationRow
        {
            OwnerId = user.Id, CreatedAt = now, UpdatedAt = now, Subject = Cut(request.Subject ?? request.Kind ?? request.Check, 200) ?? "", Kind = Cut(request.Kind, 100),
            DatacenterName = Cut(target?.DatacenterName, 200), TargetDatacenterId = Cut(target?.DatacenterId, 64), TargetVmId = target?.VmId,
            TargetName = Cut(target?.Name, 200), TargetNode = Cut(target?.Node, 63), Sent = TextRules.Storable(sent),
            FullLog = TextRules.Storable(AiFixRules.CutLog(request.FullLog is { } log ? AiExplainRules.Redact(log, names) : null)),
            Actions = string.Join(',', offered.Select(a => AiSolutionRules.Keys[a])), Rounds = JsonSerializer.Serialize(new[] { explanation }, _Json)
        };
        var id = await conversations.AddAsync(row, ct);
        return explanation with { ConversationId = id, MaxRetries = MaxRetries, Cached = fromCache };
    }

    public async Task<AiExplanationDto> RetryAsync(long id, AppUser user, CancellationToken ct)
    {
        var row = await RowAsync(id, user, ct);
        var rounds = Rounds(row);
        var tried = rounds.SelectMany(r => r.Solutions).ToList();
        // The kept solutions carry the real names put back behind the aliases (Load report): masked before going back to the AI.
        var names = await NamesAsync(row, ct);
        var sentTried = tried.Select(s => s with { Title = AiExplainRules.Redact(s.Title, names), Command = s.Command is null ? null : AiExplainRules.Redact(s.Command, names) }).ToList();
        var offered = Actions(row);
        var screens = AiFixRules.Screens(row.TargetVmId is not null);
        var max = MaxRetries;
        // Last command run ("Run"): the end of its output, masked like the rest (addresses, names) before being sent to the AI.
        var run = rounds.Select(r => r.Run).LastOrDefault(r => r is not null) is { } last
            ? AiExplainRules.Redact(AiCommandRules.PromptBlock(last), names)
            : null;
        // Attempts exhausted: no more calls, the text ready to copy (instructions, context, attempts, full log, answer format).
        if (row.Retries >= max)
            return rounds[^1] with
            {
                ConversationId = row.Id, Retries = row.Retries, MaxRetries = max, Cached = false,
                Handoff = AiFixRules.Handoff(new AiHandoffInput(AiExplainRules.Redact(row.Subject, names), row.Sent, row.FullLog, sentTried,
                    Gesture(row), row.GestureOutcome, offered, screens, run))
            };

        var (key, source) = await RequireKeyAsync(ct);
        var model = settings.GetText(AiSettings.Model).Trim();
        var attempt = row.Retries + 1;
        var prompt = AiFixRules.RetryPrompt(row.Sent, sentTried, Gesture(row), row.GestureOutcome, attempt, max, AiFixRules.Guide(offered, screens), run);
        var completion = await CallAsync(key, source, model, prompt, user, "retry", row.Kind, ct);
        var parsed = AiFixRules.Parse(completion.Text, offered, screens);
        // A solution already tried is not proposed again.
        var fresh = parsed.Solutions.Where(s => !tried.Any(t => AiFixRules.Same(s, t))).ToList();
        var round = completion.Refused || AiExplainRules.Clean(parsed.Text) is not { } answer
            ? new AiExplanationDto { Text = Messages.Ai_Unavailable, Refused = true }
            : new AiExplanationDto { Text = answer, Solutions = fresh };
        row.Retries = attempt;
        row.UpdatedAt = time.GetUtcNow();
        row.Rounds = JsonSerializer.Serialize(rounds.Append(round), _Json);
        await conversations.UpdateAsync(row, ct);
        return round with { ConversationId = row.Id, Retries = attempt, MaxRetries = max };
    }

    public async Task ReportGestureAsync(long id, AiGestureReport report, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (!Enum.IsDefined(report.Action) || (report.Outcome?.Length ?? 0) > AiFixRules.MaxOutcome)
            throw ApiException.Validation(Messages.Ai_TextTooLong);
        var row = await RowAsync(id, user, ct);
        row.Gesture = AiSolutionRules.Keys[report.Action];
        row.GestureOutcome = string.IsNullOrWhiteSpace(report.Outcome) ? null : TextRules.Storable(AiExplainRules.Redact(report.Outcome.Trim(), await NamesAsync(row, ct)));
        row.UpdatedAt = time.GetUtcNow();
        await conversations.UpdateAsync(row, ct);
    }

    public async Task<AiTargetRef?> TargetAsync(long id, AppUser user, CancellationToken ct)
    {
        var row = await RowAsync(id, user, ct);
        return row is { TargetDatacenterId: { } dc, TargetVmId: { } vmId } ? new AiTargetRef(dc, row.DatacenterName ?? dc, vmId, row.TargetName ?? "", row.TargetNode) : null;
    }

    public async Task RecordRunAsync(long id, AiCommandRunDto run, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        var row = await RowAsync(id, user, ct);
        var rounds = Rounds(row);
        rounds[^1] = rounds[^1] with { Run = run };
        row.Rounds = JsonSerializer.Serialize(rounds, _Json);
        row.UpdatedAt = time.GetUtcNow();
        await conversations.UpdateAsync(row, ct);
    }

    public async Task<IReadOnlyList<AiConversationSummaryDto>> ListConversationsAsync(AppUser user, CancellationToken ct)
    {
        await conversations.PurgeAsync(time.GetUtcNow().AddDays(-settings.GetInteger(AiSettings.ConversationDays)), ct);
        var shown = new List<AiConversationSummaryDto>();
        foreach (var row in await conversations.ListAsync(user.Id, MaxListed, ct))
            if (await OpenToKeyAsync(row, ct))
                shown.Add(Summary(row));
        return shown;
    }

    public async Task<AiConversationDto> GetConversationAsync(long id, AppUser user, CancellationToken ct)
    {
        var row = await RowAsync(id, user, ct);
        var rounds = Rounds(row);
        return new AiConversationDto
        {
            Summary = Summary(row), Sent = row.Sent, GestureOutcome = row.GestureOutcome,
            Target = row is { TargetDatacenterId: { } dc, TargetVmId: { } vmId }
                ? new AiTargetRef(dc, row.DatacenterName ?? dc, vmId, row.TargetName ?? "", row.TargetNode)
                : null,
            Actions = Actions(row),
            Latest = rounds[^1] with { ConversationId = row.Id, Retries = row.Retries, MaxRetries = MaxRetries },
            Tried = [.. rounds.SkipLast(1).SelectMany(r => r.Solutions)]
        };
    }

    public async Task DeleteConversationAsync(long id, AppUser user, CancellationToken ct)
    {
        await RowAsync(id, user, ct);
        if (!await conversations.DeleteAsync(id, user.Id, ct))
            throw ApiException.NotFound(Messages.Ai_Conversation_NotFound);
    }

    public async Task<int> DeleteConversationsAsync(AppUser user, CancellationToken ct)
    {
        if (!KeyHasGroups)
            return await conversations.DeleteAllAsync(user.Id, ct);
        var deleted = 0;
        foreach (var shown in await ListConversationsAsync(user, ct))
            deleted += await conversations.DeleteAsync(shown.Id, user.Id, ct) ? 1 : 0;
        return deleted;
    }

    /// <summary>Interface language of the current request ("fr" or "en"), French by default.</summary>
    private static string Language => Languages.Normalize(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName) ?? Languages.French;

    private int MaxRetries => (int)settings.GetInteger(AiSettings.Retries);

    private async Task<AiCompletion> CallAsync(string? key, AiKeySource source, string model, string prompt, AppUser user, string? check, string? kind,
        CancellationToken ct)
    {
        var call = new AiCall(key ?? "", model, (int)settings.GetInteger(AiSettings.MaxTokens),
            TimeSpan.FromSeconds(settings.GetInteger(AiSettings.TimeoutSeconds)), AiExplainRules.SystemPromptFor(Language), prompt + "\n" + AiExplainRules.LanguageLine(Language));
        var watch = Stopwatch.StartNew();
        var completion = await (source == AiKeySource.Simulated ? _Demo : client).CompleteAsync(call, ct);
        logger.LogInformation("IA : explication pour {User} ({Check}, {Kind}), modèle {Model}{Simulated}, arrêt {StopReason}, {Input} + {Output} jetons, {Ms} ms",
            user.Email, check, kind, model, source == AiKeySource.Simulated ? " (simulé)" : "", completion.StopReason,
            completion.InputTokens, completion.OutputTokens, watch.ElapsedMilliseconds);
        return completion;
    }

    private async Task<AiConversationRow> RowAsync(long id, AppUser user, CancellationToken ct) =>
        await conversations.GetAsync(id, user.Id, ct) is { } row && await OpenToKeyAsync(row, ct)
            ? row
            : throw ApiException.NotFound(Messages.Ai_Conversation_NotFound);

    /// <summary>Call made with a key restricted to object groups ("only here").</summary>
    private bool KeyHasGroups => http?.HttpContext is { } context && WilcoClaimsTransformation.InputsOf(context)?.Key?.Groups() is not null;

    /// <summary>
    ///     The conversations are those of the person; a key restricted to object groups only reads those about an object of its groups. Without a
    ///     target, or about a VM that is gone, it does not see them.
    /// </summary>
    private async Task<bool> OpenToKeyAsync(AiConversationRow row, CancellationToken ct)
    {
        if (!KeyHasGroups)
            return true;
        if (access is null || inventory is null || row.TargetDatacenterId is not { } datacenter)
            return false;
        if (row.TargetVmId is not { } vmId)
            return access.Scope(Capabilities.Infrastructure).CoversDatacenter(datacenter);
        try
        {
            // The pool is read in the inventory: a VM can be in the groups through it.
            var guest = await inventory.FindGuestAsync(datacenter, vmId, ct);
            return access.Scope(Capabilities.Infrastructure).CoversGuest(datacenter, vmId, guest.Guest.Pool);
        }
        catch (ApiException)
        {
            return false;
        }
    }

    private async Task<IReadOnlyList<string?>> NamesAsync(AiConversationRow row, CancellationToken ct) =>
        [.. AiExplainRules.NamesOf([row.DatacenterName, row.TargetName, row.TargetNode]), .. await known.GetAsync(ct)];

    private static List<AiExplanationDto> Rounds(AiConversationRow row) =>
        JsonSerializer.Deserialize<List<AiExplanationDto>>(row.Rounds, _Json) is { Count: > 0 } rounds ? rounds : [new AiExplanationDto { Text = "" }];

    private static List<AiSolutionAction> Actions(AiConversationRow row) =>
        [.. row.Actions.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(k => AiSolutionRules.Keys.FirstOrDefault(x => x.Value == k))
            .Where(x => x.Value is not null).Select(x => x.Key)];

    private static AiSolutionAction? Gesture(AiConversationRow row) =>
        AiSolutionRules.Keys.FirstOrDefault(x => x.Value == row.Gesture) is { Value: not null } found ? found.Key : null;

    private static AiConversationSummaryDto Summary(AiConversationRow row) => new()
    {
        Id = row.Id, CreatedAt = row.CreatedAt, Subject = row.Subject, Kind = row.Kind, TargetName = row.TargetName, DatacenterName = row.DatacenterName,
        Retries = row.Retries, Gesture = Gesture(row)
    };

    private static string? Cut(string? value, int max) => string.IsNullOrWhiteSpace(value) ? null : TextRules.CutOrNull(TextRules.Storable(value), max);

    public async Task<AiMailTemplateDto> ProposeMailTemplateAsync(AiMailTemplateRequest request, AppUser user, CancellationToken ct)
    {
        if (AiMailTemplateRules.Validate(request) is { } error)
            throw ApiException.Validation(error);
        var (key, source) = await RequireKeyAsync(ct);
        // Demo without a key: the default template, slightly retouched, without a call.
        if (source == AiKeySource.Simulated)
            return new AiMailTemplateDto { Html = BackupReportRules.DefaultTemplate.Replace("#BF551C", "#00A389", StringComparison.Ordinal) };

        var model = settings.GetText(AiSettings.Model).Trim();
        var wish = AiExplainRules.Redact(request.Wish, [.. await known.GetAsync(ct)]);
        var call = new AiCall(key ?? "", model, (int)settings.GetInteger(MailSauvegardeSettings.AiMaxTokens),
            TimeSpan.FromSeconds(settings.GetInteger(AiSettings.TimeoutSeconds) * 3), AiMailTemplateRules.SystemPrompt,
            AiMailTemplateRules.UserPrompt(request with { Wish = wish }));
        var watch = Stopwatch.StartNew();
        var completion = await client.CompleteAsync(call, ct);
        logger.LogInformation("IA : modèle de mail proposé pour {User}, modèle {Model}, arrêt {StopReason}, {Input} + {Output} jetons, {Ms} ms",
            user.Email, model, completion.StopReason, completion.InputTokens, completion.OutputTokens, watch.ElapsedMilliseconds);
        // Answer cut off by the token limit: incomplete HTML, refused.
        return completion.Refused || completion.StopReason == "max_tokens" || AiMailTemplateRules.Clean(completion.Text) is not { } html
            ? new AiMailTemplateDto { Refused = true }
            : new AiMailTemplateDto { Html = html };
    }

    public async Task<AiStatusDto> SetKeyAsync(string key, AppUser user, CancellationToken ct)
    {
        var value = key.Trim();
        if (value.Length is < 20 or > 300 || value.Any(char.IsWhiteSpace))
            throw ApiException.Validation(Messages.Ai_KeyInvalid);
        await keys.SetAsync(value, user, ct);
        await LogAsync(user, "saisie");
        return await GetStatusAsync(ct);
    }

    public async Task<AiStatusDto> DeleteKeyAsync(AppUser user, CancellationToken ct)
    {
        await keys.DeleteAsync(user, ct);
        await LogAsync(user, "retirée");
        return await GetStatusAsync(ct);
    }

    /// <summary>Entered key, otherwise environment variable, otherwise simulated answers in demo.</summary>
    public async Task<string?> CompleteAsync(string system, string prompt, int maxTokens, string demoAnswer, CancellationToken ct)
    {
        var (key, source) = await KeyAsync(ct);
        if (!settings.GetBoolean(AiSettings.Enabled) || source == AiKeySource.None)
            return null;
        if (source == AiKeySource.Simulated)
            return demoAnswer;
        var model = settings.GetText(AiSettings.Model).Trim();
        try
        {
            var watch = Stopwatch.StartNew();
            var completion = await client.CompleteAsync(new AiCall(key ?? "", model, maxTokens, TimeSpan.FromSeconds(settings.GetInteger(AiSettings.TimeoutSeconds)),
                system, prompt), ct);
            logger.LogInformation("IA : texte demandé par un traitement, modèle {Model}, arrêt {StopReason}, {Input} + {Output} jetons, {Ms} ms", model,
                completion.StopReason, completion.InputTokens, completion.OutputTokens, watch.ElapsedMilliseconds);
            return completion.Refused || completion.StopReason == "max_tokens" ? null : completion.Text;
        }
        catch (ApiException ex)
        {
            logger.LogWarning("IA : texte demandé par un traitement non obtenu ({Message})", ex.Message);
            return null;
        }
    }

    public async Task<string?> AskAsync(string system, string prompt, int maxTokens, string demoAnswer, AppUser user, string usage, CancellationToken ct)
    {
        var (key, source) = await RequireKeyAsync(ct);
        if (source == AiKeySource.Simulated)
            return demoAnswer;
        var model = settings.GetText(AiSettings.Model).Trim();
        var watch = Stopwatch.StartNew();
        var completion = await client.CompleteAsync(new AiCall(key ?? "", model, maxTokens, TimeSpan.FromSeconds(settings.GetInteger(AiSettings.TimeoutSeconds) * 3), system, prompt), ct);
        logger.LogInformation("IA : {Usage} pour {User}, modèle {Model}, arrêt {StopReason}, {Input} + {Output} jetons, {Ms} ms", usage, user.Email, model,
            completion.StopReason, completion.InputTokens, completion.OutputTokens, watch.ElapsedMilliseconds);
        return completion.Refused || completion.StopReason == "max_tokens" ? null : completion.Text;
    }

    /// <summary>The key and its source; AI off or without a key: "AI disabled" refusal.</summary>
    private async Task<(string? Key, AiKeySource Source)> RequireKeyAsync(CancellationToken ct)
    {
        var (key, source) = await KeyAsync(ct);
        if (!settings.GetBoolean(AiSettings.Enabled) || source == AiKeySource.None)
            throw ApiException.InvalidState(Messages.Ai_Off);
        return (key, source);
    }

    private async Task<(string? Key, AiKeySource Source)> KeyAsync(CancellationToken ct)
    {
        if (await keys.GetAsync(ct) is { Length: > 0 } saved)
            return (saved, AiKeySource.Settings);
        if (configuration[EnvironmentKey] is { Length: > 0 } environment)
            return (environment.Trim(), AiKeySource.Environment);
        return string.Equals(configuration["Ui:Edition"], DemoEdition, StringComparison.Ordinal) ? (null, AiKeySource.Simulated) : (null, AiKeySource.None);
    }

    private Task LogAsync(AppUser user, string what) =>
        audit.LogAsync(user, AuditActions.SettingUpdate, AuditEntityTypes.Setting, AiKeyStore.RowKey,
            new AuditContext { EntityName = "Clé d'API Claude", Details = what });
}
