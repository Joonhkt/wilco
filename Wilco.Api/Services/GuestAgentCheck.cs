using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     What the QEMU agent of a VM says before a command run through it (Docker connection, write account of a reverse proxy): agent
///     enabled in the configuration and VM not on Windows (ostype), then a read (agent/get-osinfo). A read refused to the token (403:
///     VM.GuestAgent.Audit or VM.Monitor missing) counts as an answer: the command goes through the node SSH key and reports a silent
///     agent itself. Read-only.
/// </summary>
internal static class GuestAgentCheck
{
    public static async Task<(bool Answers, bool Windows, string? Os)> ReadAsync(IProxmoxClientFactory clients, ISettingsService settings, GuestContext context,
        CancellationToken ct)
    {
        var guest = context.Guest;
        var (answers, windows, os) = (false, false, (string?)null);
        if (guest is not { Type: GuestType.Qemu, IsRunning: true, IsTemplate: false })
            return (answers, windows, os);
        var reader = clients.CreateReader(context.Datacenter);
        var enabled = true;
        try
        {
            var config = GuestConfigParser.Parse(GuestType.Qemu, PveJson.TextMap(await reader.GetAsync<JsonElement>($"{context.Path}/config", ct: ct)));
            enabled = config.Agent == true;
            windows = OsFamilies.Of(config.OsType) == OsFamily.Windows;
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            // Unreadable configuration: the agent decides.
        }

        if (!enabled)
            return (answers, windows, os);
        try
        {
            var info = await reader.GetAsync<JsonElement>($"{context.Path}/agent/get-osinfo", null, settings.AgentTimeout(), ct);
            var result = info.TryGetProperty("result", out var r) ? r : info;
            var pretty = JsonRead.Str(result, "pretty-name");
            answers = true;
            windows |= JsonRead.Str(result, "id") == "mswindows" || pretty?.Contains("Windows", StringComparison.OrdinalIgnoreCase) == true;
            os = pretty ?? JsonRead.Str(result, "name");
        }
        catch (ProxmoxApiException ex) when (ex.ProxmoxStatus == 403)
        {
            answers = true;
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            answers = false;
        }

        return (answers, windows, os);
    }
}
