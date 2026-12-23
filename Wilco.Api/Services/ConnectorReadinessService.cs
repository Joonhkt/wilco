using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Connectors;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>
///     Configuration assistants of the Integrations page, read-only: what the application expects from the saved Semaphore connector,
///     and the state of the client registry (datacenters of the declared clients, Semaphore set up with a project).
/// </summary>
public interface IConnectorReadiness
{
    /// <summary>
    ///     Semaphore saved and enabled: visible projects, and for the default project its templates, environments and indicators.
    ///     Not set up: 409 CONNECTOR_NOT_CONFIGURED; unreachable or token refused: 502 CONNECTOR_UNAVAILABLE.
    /// </summary>
    Task<ConnectorReadinessDto> GetSemaphoreAsync(CancellationToken ct);

    /// <summary>Client datacenters (setting and declared datacenters) and Semaphore state, without reading anything from Proxmox.</summary>
    Task<RegistryReadinessDto> GetRegistryAsync(CancellationToken ct);
}

/// <summary>
///     Figures and indicators of the assistants (<see cref="ConnectorReadiness" />): from what a test read (form values) or
///     from the saved connectors. The expected names come from the settings; the recognized clients, from the registry (active pages).
/// </summary>
internal sealed class ConnectorReadinessService(
    ISemaphoreClient semaphore,
    IClientRegistry registry,
    IDatacenterRepository datacenters,
    ISettingsService settings) : IConnectorReadiness
{
    public async Task<ConnectorReadinessDto> GetSemaphoreAsync(CancellationToken ct)
    {
        var read = new ConnectorSnapshot { Projects = await semaphore.GetProjectsAsync(ct) };
        if (await semaphore.GetDefaultProjectIdAsync(ct) is { } project && read.Projects.Any(p => p.Id == project))
            read = read with
            {
                ProjectId = project, Templates = await semaphore.GetTemplatesAsync(project, ct), Environments = await semaphore.GetEnvironmentsAsync(project, ct)
            };
        return await BuildAsync(IntegrationType.Semaphore, read, ct);
    }

    public async Task<RegistryReadinessDto> GetRegistryAsync(CancellationToken ct)
    {
        var setting = settings.GetText(ClientsSettings.Datacenters);
        var all = await datacenters.GetAllAsync(ct);
        var configured = await semaphore.IsConfiguredAsync(ct);
        return new RegistryReadinessDto
        {
            Names = ClientRules.ClientDatacenters(setting),
            Datacenters =
            [
                .. all.Where(d => ClientRules.IsClientDatacenter(setting, d.Name)).Select(d => d.ToRef())
                    .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            ],
            Unknown = ConnectorReadiness.UnknownDatacenters(setting, all.Select(d => d.Name)),
            SemaphoreConfigured = configured,
            SemaphoreProjectId = configured ? await semaphore.GetDefaultProjectIdAsync(ct) : null
        };
    }

    /// <summary>Figures and indicators of what a connector read (test or saved settings).</summary>
    public async Task<ConnectorReadinessDto> BuildAsync(IntegrationType type, ConnectorSnapshot read, CancellationToken ct)
    {
        var dto = new ConnectorReadinessDto
        {
            Projects = read.Projects, ProjectId = read.ProjectId, Templates = read.Templates.Count, Environments = read.Environments.Count,
            Connections = read.Connections.Count, Groups = read.Groups, DataSource = read.DataSource, Monitors = read.Monitors.Count
        };
        switch (type)
        {
            case IntegrationType.Semaphore when read.ProjectId is not null:
                return dto with { Checks = ConnectorReadiness.Semaphore(read.Templates, read.Environments, SemaphoreExpectations()) };
            case IntegrationType.Guacamole:
            {
                var clients = await ActiveClientsAsync(ct);
                return dto with { Clients = clients.Count, ClientsMatched = ConnectorReadiness.ClientsWithConnections(read.Connections, clients) };
            }
            case IntegrationType.UptimeKuma:
            {
                var clients = await ActiveClientsAsync(ct);
                var tag = settings.GetText(ClientChecksSettings.MonitorTag);
                return dto with
                {
                    Clients = clients.Count, ClientsMatched = ConnectorReadiness.ClientsWithMonitors(read.Monitors, clients, tag),
                    Checks = ConnectorReadiness.UptimeKuma(read.Monitors, tag)
                };
            }
            default:
                return dto;
        }
    }

    private SemaphoreExpectations SemaphoreExpectations() => new(
        [
            settings.GetText(ClientChecksSettings.VpnTemplate), settings.GetText(ClientChecksSettings.FirewallTemplate),
            settings.GetText(ClientChecksSettings.RestoreTemplate), settings.GetText(ClientsOperatorSettings.RelaunchTemplate),
            settings.GetText(ClientsOperatorSettings.VpnRelaunchTemplate)
        ],
        settings.GetText(ClientsSettings.UpdateTemplatePrefix), settings.GetText(ClientChecksSettings.ModelEnvironment),
        settings.GetText(ClientsSettings.DeployEnvironment));

    private async Task<IReadOnlyList<ClientDto>> ActiveClientsAsync(CancellationToken ct) =>
        [.. (await registry.GetAllAsync(ct)).Where(c => c.Active && !c.IsDestroyed)];
}
