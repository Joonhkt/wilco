using System.Globalization;
using System.Text;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Modules.Journaux;

/// <summary>
///     Direct read at the source, without collection in the database: node through the syslog of the Proxmox API (Sys.Syslog right of the
///     token), VM through the
///     fixed command of "Last errors" (right, arming and audit of the command in the guest), container through <c>docker logs</c> (Docker
///     path, audited like its logs).
/// </summary>
internal sealed class DirectLogStore(
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    IGuestCommandService commands,
    IDockerService docker,
    ISettingsService settings,
    TimeProvider time,
    ILogger<DirectLogStore> logger) : ILogStore
{
    public bool Filters(LogSourceDto source) => false;

    public async Task<LogStoreRead> ReadAsync(LogSourceDto source, DateTimeOffset since, AppUser user, CancellationToken ct, LogStoreFilter? filter = null)
    {
        var now = time.GetUtcNow();
        var zone = time.LocalTimeZone;
        var lines = JournauxLimits.MaxLines(settings);
        try
        {
            if (LogRules.ParseSourceId(source.Id) is not { } id)
                return new LogStoreRead([], F(Messages.Logs_Source_Unknown, source.Id));
            switch (id.Kind)
            {
                case LogSourceKind.Node:
                {
                    var dc = await inventory.GetDatacenterAsync(id.DatacenterId, ct);
                    var local = TimeZoneInfo.ConvertTime(since, time.LocalTimeZone).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                    var reader = clients.CreateReader(dc);
                    var path = $"nodes/{Uri.EscapeDataString(id.Name)}/syslog?since={Uri.EscapeDataString(local)}&limit={lines.ToString(CultureInfo.InvariantCulture)}";
                    var envelope = await reader.GetEnvelopeAsync(path, ct);
                    // More lines than the setting: re-read the end, the oldest ones are left out.
                    var total = envelope.ValueKind == JsonValueKind.Object && envelope.TryGetProperty("total", out var count) && count.TryGetInt32(out var n) ? n : 0;
                    if (LogRules.TailStart(total, lines) is { } start)
                        envelope = await reader.GetEnvelopeAsync($"{path}&start={start.ToString(CultureInfo.InvariantCulture)}", ct);
                    var data = envelope.ValueKind == JsonValueKind.Object && envelope.TryGetProperty("data", out var rows) ? rows : default;
                    // Splitting and analysis bounded for the whole server, never 16 at once on the thread pool.
                    return new LogStoreRead(await LogAnalysisGate.RunAsync(settings, () =>
                    {
                        var text = new StringBuilder();
                        if (data.ValueKind == JsonValueKind.Array)
                            foreach (var row in data.EnumerateArray())
                                if (row.TryGetProperty("t", out var t) && t.ValueKind == JsonValueKind.String)
                                    text.Append(t.GetString()).Append('\n');
                        return LogRules.ParseText(text.ToString(), now, zone);
                    }, ct), null);
                }
                case LogSourceKind.Vm:
                {
                    var result = await commands.ReadErrorsAsync(id.DatacenterId, id.VmId, user, ct);
                    // Command cut off by its timeout or failed without output: source in error, never "0 lines" silently.
                    return new LogStoreRead(await LogAnalysisGate.RunAsync(settings,
                            () => (IReadOnlyList<LogEntry>)[.. LogRules.ParseText(result.Output, now, zone, LogLineLevel.Error).Where(e => e.At >= since)], ct),
                        LogRules.VmReadOutcome(result, source.Name));
                }
                default:
                {
                    var seconds = (long)Math.Ceiling((now - since).TotalSeconds);
                    var text = await docker.LogsAsync(id.DatacenterId, id.VmId, id.Name, lines, user, ct, seconds);
                    return new LogStoreRead(await LogAnalysisGate.RunAsync(settings, () => LogRules.ParseDocker(text, id.Name), ct), null);
                }
            }
        }
        catch (ProxmoxApiException ex) when (ex.ProxmoxStatus == 403 && source.Kind == LogSourceKind.Node)
        {
            return new LogStoreRead([], Messages.Logs_Syslog_Forbidden, true);
        }
        catch (GuestAgentAbsentException ex)
        {
            return new LogStoreRead([], ex.Message, AgentAbsent: true);
        }
        catch (ApiException ex)
        {
            // Command in the VM refused for lack of arming: the page offers to arm the datacenter.
            return new LogStoreRead([], ex.Message, ReadOnly: ex.Code == ApiErrorCodes.DatacenterLocked);
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            logger.LogInformation("Journaux : {Source} illisible : {Message}", source.Name, ex.Message);
            return new LogStoreRead([], F(Messages.Logs_Read_Failed, ex.Message));
        }
    }
}
