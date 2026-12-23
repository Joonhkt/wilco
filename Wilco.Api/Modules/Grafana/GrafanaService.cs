using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using static Entities.Localization.Text;

namespace Wilco.Api.Modules.Grafana;

/// <summary>
///     Grafana: state of the four provided dashboards and push into the "Wilco" folder. Each push first re-reads Grafana (version of
///     each dashboard), then replaces; what was pushed (hash, version, date) is kept to say "up to date" or "modified in Grafana".
/// </summary>
public interface IGrafanaService
{
    /// <summary>State; <paramref name="remote" />: reads Grafana (test and preview), otherwise only the local states.</summary>
    Task<GrafanaStatusDto> StatusAsync(bool remote, CancellationToken ct);

    /// <summary>Pushes the four dashboards (replaces those that exist); one error per dashboard, the push goes on.</summary>
    Task<GrafanaStatusDto> PushAsync(CancellationToken ct);
}

internal sealed class GrafanaService(IGrafanaClient grafana, IGrafanaTokenStore tokens, IDbContextFactory<WilcoDbContext> contexts, TimeProvider time,
    ILogger<GrafanaService> logger) : IGrafanaService
{
    internal const string RowKey = "systeme.grafana.poussee";

    private sealed record Pushed(string Hash, long Version, DateTimeOffset At);

    private sealed record Memory(DateTimeOffset? At, Dictionary<string, Pushed> Items);

    /// <summary>One push at a time: the memory of the pushed dashboards is read then rewritten.</summary>
    private readonly Wilco.Api.Services.KeyedLocks _Push = new();

    public async Task<GrafanaStatusDto> StatusAsync(bool remote, CancellationToken ct)
    {
        var configured = grafana.IsConfigured;
        var hasToken = await tokens.HasAsync(ct);
        var memory = await ReadAsync(ct);
        var versions = new Dictionary<string, long?>();
        string? error = null;
        var reached = false;
        if (remote && configured && hasToken)
            try
            {
                foreach (var dashboard in GrafanaDashboards.All)
                    versions[dashboard.Uid] = await grafana.ReadVersionAsync(dashboard.Uid, ct);
                reached = true;
            }
            catch (Exception ex) when (ex is HttpRequestException or TimeoutException or InvalidOperationException)
            {
                error = ex.Message;
            }

        return Build(configured, hasToken, memory, reached, versions, error, []);
    }

    public async Task<GrafanaStatusDto> PushAsync(CancellationToken ct)
    {
        using var held = await _Push.EnterAsync(RowKey, ct);
        var memory = await ReadAsync(ct);
        var errors = new Dictionary<string, string>();
        var versions = new Dictionary<string, long?>();
        string? error = null;
        var reached = false;
        try
        {
            await grafana.EnsureFolderAsync(ct);
            reached = true;
            foreach (var dashboard in GrafanaDashboards.All)
                try
                {
                    var version = await grafana.PushAsync(dashboard.Json, ct);
                    memory.Items[dashboard.Uid] = new Pushed(dashboard.Hash, version, time.GetUtcNow());
                    versions[dashboard.Uid] = version;
                }
                catch (Exception ex) when (ex is HttpRequestException or TimeoutException or InvalidOperationException)
                {
                    errors[dashboard.Uid] = ex.Message;
                    versions[dashboard.Uid] = memory.Items.TryGetValue(dashboard.Uid, out var old) ? old.Version : null;
                }
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException or InvalidOperationException)
        {
            error = ex.Message;
        }

        var done = GrafanaDashboards.All.Count - errors.Count;
        if (reached && errors.Count < GrafanaDashboards.All.Count)
            memory = memory with { At = time.GetUtcNow() };
        await WriteAsync(memory, ct);
        if (errors.Count > 0)
        {
            // Refusal reasons (Grafana texts, not objects): one sentence with the same reason only once.
            var reasons = string.Join(", ", errors.Values.Distinct());
            error = F(Messages.Grafana_PushSummary, reasons, done, GrafanaDashboards.All.Count);
        }

        logger.LogInformation("Poussée vers Grafana : {Done} tableaux sur {Total}", done, GrafanaDashboards.All.Count);
        return Build(true, true, memory, reached && error is null || errors.Count > 0, versions, error, errors);
    }

    private static GrafanaStatusDto Build(bool configured, bool hasToken, Memory memory, bool reached, Dictionary<string, long?> versions, string? error,
        Dictionary<string, string> errors) =>
        new()
        {
            Configured = configured, HasToken = hasToken, FolderTitle = ObservabiliteRules.GrafanaFolderTitle, LastPushAt = memory.At, Error = error, Reached = reached,
            Dashboards =
            [
                .. GrafanaDashboards.All.Select(d =>
                {
                    memory.Items.TryGetValue(d.Uid, out var pushed);
                    var state = ObservabiliteRules.State(pushed?.Hash, pushed?.Version, d.Hash, reached, versions.GetValueOrDefault(d.Uid));
                    return new GrafanaDashboardDto { Uid = d.Uid, Title = d.Title, State = state, PushedAt = pushed?.At, Error = errors.GetValueOrDefault(d.Uid) };
                })
            ]
        };

    private async Task<Memory> ReadAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var json = await db.ValueAsync(RowKey, ct);
        try
        {
            return string.IsNullOrEmpty(json) ? new Memory(null, []) : JsonSerializer.Deserialize<Memory>(json) ?? new Memory(null, []);
        }
        catch (JsonException)
        {
            return new Memory(null, []);
        }
    }

    private async Task WriteAsync(Memory memory, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.UpsertAsync(RowKey, JsonSerializer.Serialize(memory), time, AppUser.System.Email, ct);
    }
}
