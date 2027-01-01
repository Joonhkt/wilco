using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Modules.Journaux;

/// <summary>
///     Log storage with optional Loki: the nodes are read from Loki (<c>query_range</c>, LogQL derived from the page filters)
///     when its address is configured; VMs and containers are still read at the source. Loki failing (unreachable, slow, refusal, unreadable response): the
///     node concerned is read at the source, with the earlier error if it fails too. A Loki that answers with no line for a node is not an error.
///     A node whose name also exists on another datacenter is read at the source.
/// </summary>
internal sealed class LokiLogStore(
    DirectLogStore direct,
    ILokiClient loki,
    IInventoryService inventory,
    ISettingsService settings,
    TimeProvider time,
    ILogger<LokiLogStore> logger) : ILogStore
{
    public bool Filters(LogSourceDto source) => source is { Kind: LogSourceKind.Node } && loki.IsConfigured;

    public async Task<LogStoreRead> ReadAsync(LogSourceDto source, DateTimeOffset since, AppUser user, CancellationToken ct, LogStoreFilter? filter = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Kind != LogSourceKind.Node || !loki.IsConfigured || LogRules.ParseSourceId(source.Id) is not { } id)
            return await direct.ReadAsync(source, since, user, ct, filter);
        // Loki knows a node by its name only: two datacenters with the same one would read each other's log.
        if (inventory.NodeNameElsewhere(source.DatacenterId, id.Name))
            return await direct.ReadAsync(source, since, user, ct, filter);
        var label = LokiRules.HostLabel(settings.GetText(LokiSettings.HostLabel));
        try
        {
            var lines = JournauxLimits.MaxLines(settings);
            var query = LokiRules.BuildQuery(label, id.Name, filter ?? LogStoreFilter.None);
            var body = await loki.QueryRangeAsync(LokiRules.BuildQueryString(query, since, filter?.Until ?? time.GetUtcNow(), lines), ct);
            var entries = LokiRules.ParseResponse(body, label, id.Name);
            // The last lines only, like the direct read (the response is already limited by Loki).
            return new LogStoreRead(entries.Count > lines ? [.. entries.Skip(entries.Count - lines)] : entries, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException or FormatException or InvalidOperationException)
        {
            logger.LogInformation("Journaux : Loki illisible pour {Source} ({Message}), lecture à la source", source.Name, ex.Message);
            return await direct.ReadAsync(source, since, user, ct, filter);
        }
    }
}
