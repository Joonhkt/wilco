using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Connectors;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Reading of a client's VPN state. Today through Semaphore (<see cref="SemaphoreVpnReader" />); the tunnels could be read
///     directly on the firewalls (pfSense, Stormshield, strongSwan) by implementing this interface, without touching the checks.
/// </summary>
public interface IClientVpnReader
{
    /// <summary>
    ///     Last known state of the client's VPN (never an exception: an unknown state carries the reason in its message, written by
    ///     <paramref name="texts" /> to be read in each person's language).
    /// </summary>
    Task<ClientVpnDto> ReadAsync(ClientDto client, ClientCheckTexts texts, CancellationToken ct);
}

/// <summary>
///     VPN read from the log of the last task, for this client, of the configured Semaphore template ("Semaphore VPN
///     check template" parameter): output of swanctl --list-sas then of the ping of the remote IP (<see cref="VpnCheckParser" />).
/// </summary>
internal sealed class SemaphoreVpnReader(ISemaphoreClient semaphore, ClientCheckTasks tasks, ILogger<SemaphoreVpnReader> logger) : IClientVpnReader
{
    public const string Source = "Semaphore";

    public async Task<ClientVpnDto> ReadAsync(ClientDto client, ClientCheckTexts texts, CancellationToken ct)
    {
        try
        {
            if (!await semaphore.IsConfiguredAsync(ct))
                return Unknown(null); // the "Semaphore is not set up" banner is said once at the top of the page
            if (await tasks.ProjectAsync(client, ct) is not { } project)
                return Unknown(texts.Say(new LocalText(() => Messages.Clients_Semaphore_NoProject)));
            if (await tasks.TemplateAsync(project, ClientChecksSettings.VpnTemplate, ct) is not { } template)
                return Unknown(texts.Say(ClientCheckMessages.TemplateMissingText(ClientChecksSettings.VpnTemplate, project)));
            var (finished, running) = await tasks.LastAsync(project, template.Id, client, ct);
            if (finished is null)
            {
                return Unknown(texts.Say(LocalText.Format(() => Messages.ClientChecks_NeverChecked, template.Name))) with
                {
                    RunningTaskId = running?.Id
                };
            }

            var output = await tasks.OutputAsync(project, finished, ct);
            return VpnCheckParser.Parse(output, client.Code, finished.Status == SemaphoreTaskStatus.Success) with
            {
                CheckedAt = ClientRules.At(finished), TaskId = finished.Id, RunningTaskId = running?.Id, Source = Source
            };
        }
        catch (ApiException ex)
        {
            logger.LogDebug("VPN du client {Client} illisible dans Semaphore : {Message}", client.Code, ex.Message);
            return Unknown(texts.Say(LocalText.Format(() => Messages.ClientChecks_SemaphoreUnreadable, ex.Message)));
        }
    }

    private static ClientVpnDto Unknown(string? message) =>
        new() { State = ClientVpnState.Unknown, Level = ClientCheckLevel.Unknown, Source = Source, Message = message };
}

/// <summary>Messages composed by the client checks.</summary>
internal static class ClientCheckMessages
{
    /// <summary>Template not set (empty parameter) or not found in the project.</summary>
    public static string TemplateMissing(SettingDefinition setting, int project) =>
        string.Format(CultureInfo.CurrentCulture, Messages.ClientChecks_TemplateMissing, setting.Label, project);

    /// <summary>The same, written at rendering time (checks kept in memory, read in each person's language).</summary>
    public static LocalText TemplateMissingText(SettingDefinition setting, int project) =>
        LocalText.Format(() => Messages.ClientChecks_TemplateMissing, setting.Label, project);
}
