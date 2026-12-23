using Entities.Models;
using Wilco.Api.Data;

namespace Wilco.Api.Connectors;

/// <summary>
///     Test of a connector with given settings ("Test" button of the Integrations page and its wizards: values of the form,
///     even unsaved), without cache or shared token.
/// </summary>
internal interface IConnectorProbe
{
    IntegrationType Type { get; }

    /// <summary>
    ///     Result of the test (success, or readable failure: default project absent…) and what it read, for the wizard; <c>ApiException</c>
    ///     if the service does not answer.
    /// </summary>
    Task<(IntegrationTestResult Result, ConnectorSnapshot? Read)> ProbeAsync(IntegrationSettings settings, CancellationToken ct);

    /// <summary>Does the service answer at the configured address (public endpoint, without account or token)? <c>ApiException</c> otherwise.</summary>
    Task<IntegrationTestResult> ReachAsync(IntegrationSettings settings, CancellationToken ct);
}

/// <summary>What a connector test read, raw: the wizard derives its figures and status dots from it (ConnectorReadinessService).</summary>
internal sealed record ConnectorSnapshot
{
    public IReadOnlyList<SemaphoreProjectDto> Projects { get; init; } = [];
    public int? ProjectId { get; init; }
    public IReadOnlyList<SemaphoreTemplateDto> Templates { get; init; } = [];
    public IReadOnlyList<SemaphoreEnvironmentDto> Environments { get; init; } = [];
    public IReadOnlyList<GuacamoleConnectionDto> Connections { get; init; } = [];
    public int Groups { get; init; }
    public string? DataSource { get; init; }
    public IReadOnlyList<UptimeMonitorDto> Monitors { get; init; } = [];
}
