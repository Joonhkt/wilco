using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>"Ask the AI" of the Load report: re-reads the report with the same rights as the screen, sends it summarized and masked.</summary>
public interface ILoadAdviceService
{
    /// <summary>AI leads for each requested axis; the computed recommendations and the report are re-read here, never taken from the client.</summary>
    Task<AiLoadAdviceDto> AdviseAsync(AiLoadAdviceRequest request, AppUser user, CancellationToken ct);

    /// <summary>AI opinion on the capacity of an axis (CPU, RAM, storage, IOwait) of a cluster, from <c>Dc.Capacity</c> re-read here.</summary>
    Task<AiCapacityAdviceDto> AdviseCapacityAsync(AiCapacityAdviceRequest request, AppUser user, CancellationToken ct);
}

internal sealed class LoadAdviceService(ILoadReportService report, IAiExplainService ai, ISettingsService settings, TimeProvider time) : ILoadAdviceService
{
    public async Task<AiLoadAdviceDto> AdviseAsync(AiLoadAdviceRequest request, AppUser user, CancellationToken ct)
    {
        if (LoadAdviceRules.Validate(request) is { } error)
            throw ApiException.Validation(error);
        var axes = request.Axes.Distinct().Order().ToList();
        var datacenter = TextRules.NullIfBlank(request.Datacenter);
        var node = TextRules.NullIfBlank(request.Node);
        var loaded = await report.GetAsync(datacenter, node, request.Timeframe, request.Cf, ct);
        var summary = LoadAdviceRules.Summary(loaded, LoadRecommendationRules.Compute(loaded));
        var answer = await ai.AskAsync(LoadAdviceRules.SystemPrompt, LoadAdviceRules.UserPrompt(summary, axes), (int)settings.GetInteger(ChargeSettings.RecoAiMaxTokens),
            DemoAiAnswers.LoadAdvice(axes), user, "pistes du rapport Charge", ct);
        var sections = LoadAdviceRules.Parse(answer, axes, summary.Aliases);
        return sections.Count == 0
            ? new AiLoadAdviceDto { Refused = true, GeneratedAt = time.GetUtcNow() }
            : new AiLoadAdviceDto { Sections = sections, GeneratedAt = time.GetUtcNow() };
    }

    public async Task<AiCapacityAdviceDto> AdviseCapacityAsync(AiCapacityAdviceRequest request, AppUser user, CancellationToken ct)
    {
        if (LoadCapacityAdviceRules.Validate(request) is { } error)
            throw ApiException.Validation(error);
        var loaded = await report.GetAsync(request.Datacenter.Trim(), null, request.Timeframe, request.Cf, ct);
        if (loaded.Datacenters.FirstOrDefault(d => d.DatacenterId == request.Datacenter.Trim()) is not { Capacity: { } capacity } dc)
            return new AiCapacityAdviceDto { Refused = true, GeneratedAt = time.GetUtcNow() };
        var summary = LoadCapacityAdviceRules.Summary(loaded, dc, capacity, request.Axis);
        var answer = await ai.AskAsync(LoadCapacityAdviceRules.SystemPrompt, LoadCapacityAdviceRules.UserPrompt(summary, request.Axis),
            (int)settings.GetInteger(ChargeSettings.RecoAiMaxTokens), DemoAiAnswers.CapacityAdvice(request.Axis), user, "capacité du rapport Charge", ct);
        var items = LoadCapacityAdviceRules.Parse(answer, summary.Aliases);
        return items.Count == 0
            ? new AiCapacityAdviceDto { Refused = true, GeneratedAt = time.GetUtcNow() }
            : new AiCapacityAdviceDto { Items = items, GeneratedAt = time.GetUtcNow() };
    }
}
