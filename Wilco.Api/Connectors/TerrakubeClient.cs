using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Connectors;

/// <summary>
///     Terrakube through its JSON:API (<c>/api/v1</c>), token of the Integrations page (<c>Authorization: Bearer</c>), named HTTP client
///     "terrakube". Reading: organizations, workspaces, last state (<c>output</c> link of the history) and last job.
///     Writing (network of a client, called and audited by the service): workspace created if missing, variables set, job
///     started, approved or refused; nothing else. The token only goes to the configured address: a state or an output served by another host
///     is not read. Reads shared for <see cref="ConnectorsSettings.TerrakubeCacheSeconds" />, forgotten after a decision.
/// </summary>
internal sealed class TerrakubeClient(IIntegrationStore store, ConnectorHttp http, ISettingsService settings, TimeProvider time, ILogger<TerrakubeClient> logger)
    : ITerrakubeClient, IConnectorProbe
{
    private const string Name = "Terrakube";

    /// <summary>A state or an output is a file: <c>/tfoutput/</c> answers 406 to any other type.</summary>
    private const string AnyType = "*/*";

    /// <summary>Workspaces read together (one Terrakube server, not a farm).</summary>
    private const int ParallelReads = 4;

    private readonly AsyncTtlCache<TerrakubeRead> _Cache = new(time);

    public IntegrationType Type => IntegrationType.Terrakube;

    public async Task<bool> IsConfiguredAsync(CancellationToken ct) => (await store.GetAsync(Type, ct)).IsReady;

    public async Task<TerrakubeRead> GetStatesAsync(CancellationToken ct)
    {
        var integration = ConnectorHttp.Ready(await store.GetAsync(Type, ct), Name);
        var ttl = TimeSpan.FromSeconds(settings.GetInteger(ConnectorsSettings.TerrakubeCacheSeconds));
        if (ttl <= TimeSpan.Zero)
            return await ReadAsync(integration, ct);
        var key = integration.Url + "\n" + integration.Options.SkipTlsVerification + "\n" + integration.UpdatedAt?.ToUnixTimeMilliseconds();
        return await _Cache.GetOrAddAsync(key, ttl, token => ReadAsync(integration, token), ct);
    }

    public async Task<(IntegrationTestResult Result, ConnectorSnapshot? Read)> ProbeAsync(IntegrationSettings integration, CancellationToken ct)
    {
        var organizations = await ItemsAsync(integration, "/api/v1/organization", ct);
        var workspaces = 0;
        foreach (var organization in organizations.Where(o => !o.Deleted))
            workspaces += (await ItemsAsync(integration, $"/api/v1/organization/{Uri.EscapeDataString(organization.Id)}/workspace", ct)).Count(w => !w.Deleted);
        return (new IntegrationTestResult { Success = true, Message = F(Messages.Connector_Test_Terrakube, workspaces, organizations.Count(o => !o.Deleted)) }, null);
    }

    // Terraform service discovery, public: a JSON object ("tfe.v2", "modules.v1"…).
    public Task<IntegrationTestResult> ReachAsync(IntegrationSettings integration, CancellationToken ct) =>
        http.ReachAsync(ConnectorHttp.TerrakubeClient, Name, integration, "/.well-known/terraform.json", body => ConnectorHttp.IsJsonObject(body), ct);

    public async Task<string?> CheckLaunchAsync(string organization, string template, CancellationToken ct)
    {
        var integration = ConnectorHttp.Ready(await store.GetAsync(Type, ct), Name);
        if (await OrganizationAsync(integration, organization, ct) is not { } org)
            return organization;
        return await TemplateAsync(integration, org.Id, template, ct) is null ? template : null;
    }

    public async Task<TerrakubeRun> StartPlanAsync(TerrakubePlanRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var integration = ConnectorHttp.Ready(await store.GetAsync(Type, ct), Name);
        var org = await OrganizationAsync(integration, request.Organization, ct)
                  ?? throw ApiException.Validation(F(Messages.ClientNetwork_Launcher_NoOrganization, request.Organization, ClientsSettings.NetworkTerrakubeOrganization.Key));
        var template = await TemplateAsync(integration, org.Id, request.Template, ct)
                       ?? throw ApiException.Validation(F(Messages.ClientNetwork_Launcher_NoJobTemplate, request.Template, ClientsSettings.NetworkTerrakubeTemplate.Key));
        var orgPath = $"/api/v1/organization/{Uri.EscapeDataString(org.Id)}";
        var workspace = (await ItemsAsync(integration, orgPath + "/workspace", ct)).FirstOrDefault(w => !w.Deleted && w.Name == request.Workspace);
        if (workspace is null)
        {
            if (string.IsNullOrWhiteSpace(request.Module.Source))
                throw ApiException.Validation(F(Messages.ClientNetwork_Launcher_NoModule, ClientsSettings.NetworkModuleRepository.Key));
            workspace = await WriteAsync(integration, HttpMethod.Post, orgPath + "/workspace", TerrakubeJson.Resource("workspace", null, new JsonObject
            {
                ["name"] = request.Workspace, ["source"] = request.Module.Source, ["branch"] = request.Module.Branch, ["folder"] = request.Module.Folder,
                ["iacType"] = "tofu", ["executionMode"] = "remote", ["description"] = "OpenTofu"
            }), ct);
            logger.LogInformation("Espace de travail Terrakube {Workspace} créé ({Source}, {Branch})", request.Workspace, request.Module.Source, request.Module.Branch);
        }

        var wsPath = $"{orgPath}/workspace/{Uri.EscapeDataString(workspace.Id)}";
        var existing = await ItemsAsync(integration, wsPath + "/variable", ct);
        foreach (var (key, value) in request.Variables)
        {
            var hcl = value is JsonObject or JsonArray || value?.GetValueKind() is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False;
            var attributes = new JsonObject
            {
                ["key"] = key, ["value"] = hcl ? value!.ToJsonString() : value?.GetValue<string>() ?? "", ["category"] = "TERRAFORM", ["hcl"] = hcl,
                ["sensitive"] = false, ["description"] = "OpenTofu"
            };
            var id = existing.FirstOrDefault(v => v.Key == key)?.Id;
            await WriteAsync(integration, id is null ? HttpMethod.Post : HttpMethod.Patch, wsPath + "/variable" + (id is null ? "" : "/" + Uri.EscapeDataString(id)),
                TerrakubeJson.Resource("variable", id, attributes), ct);
        }

        TerrakubeItem job;
        ct.ThrowIfCancellationRequested();
        try
        {
            job = await WriteAsync(integration, HttpMethod.Post, orgPath + "/job", TerrakubeJson.Resource("job", null,
                new JsonObject { ["templateReference"] = template.Id }, new JsonObject { ["workspace"] = new JsonObject { ["data"] = new JsonObject { ["type"] = "workspace", ["id"] = workspace.Id } } }),
                CancellationToken.None);
        }
        catch (ApiException ex) when (ex.AnswerLost)
        {
            throw new TerrakubeLaunchUnknownException(ex.Message, ex.TechnicalDetails);
        }

        if (job.Id.Length == 0)
            throw new TerrakubeLaunchUnknownException(F(Messages.Error_Connector_InvalidResponse, Name));
        logger.LogInformation("Job Terrakube {Job} lancé sur l'espace {Workspace} (modèle {Template})", job.Id, request.Workspace, request.Template);
        return new TerrakubeRun(org.Id, workspace.Id, job.Id);
    }

    public async Task<TerrakubeJobRead> GetJobAsync(TerrakubeRun run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        var integration = ConnectorHttp.Ready(await store.GetAsync(Type, ct), Name);
        var jobPath = $"/api/v1/organization/{Uri.EscapeDataString(run.OrganizationId)}/job/{Uri.EscapeDataString(run.JobId)}";
        var jobs = await ItemsAsync(integration, jobPath, ct);
        var job = jobs.Count == 0 ? null : jobs[0];
        var output = new List<string>();
        foreach (var step in (await ItemsAsync(integration, jobPath + "/step", ct)).Where(s => s.Output is not null).OrderBy(s => s.Step ?? 0))
        {
            var url = StateUrl(integration, step.Output!) ?? throw ApiException.ConnectorUnavailable(F(Messages.Terrakube_Error_OutputHost, run.JobId));
            var reply = await GetAsync(integration, url, AnyType, ct);
            output.Add(reply.Body);
        }

        return new TerrakubeJobRead(job?.Status, output);
    }

    public async Task DecideAsync(TerrakubeRun run, bool approve, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        var integration = ConnectorHttp.Ready(await store.GetAsync(Type, ct), Name);
        await WriteAsync(integration, HttpMethod.Patch, $"/api/v1/organization/{Uri.EscapeDataString(run.OrganizationId)}/job/{Uri.EscapeDataString(run.JobId)}",
            TerrakubeJson.Resource("job", run.JobId, new JsonObject { ["status"] = approve ? "approved" : "rejected" }), ct);
        _Cache.InvalidateWhere(_ => true);
        logger.LogInformation("Job Terrakube {Job} : plan {Decision}", run.JobId, approve ? "approuvé" : "refusé");
    }

    private async Task<TerrakubeItem?> OrganizationAsync(IntegrationSettings integration, string name, CancellationToken ct) =>
        (await ItemsAsync(integration, "/api/v1/organization", ct)).FirstOrDefault(o => !o.Deleted && string.Equals(o.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    private async Task<TerrakubeItem?> TemplateAsync(IntegrationSettings integration, string org, string name, CancellationToken ct) =>
        (await ItemsAsync(integration, $"/api/v1/organization/{Uri.EscapeDataString(org)}/template", ct))
        .FirstOrDefault(t => string.Equals(t.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>JSON:API POST or PATCH; the returned resource (PATCH without a body: the one sent).</summary>
    private async Task<TerrakubeItem> WriteAsync(IntegrationSettings integration, HttpMethod method, string path, JsonObject body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, ConnectorHttp.Endpoint(integration, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", integration.Secret);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.api+json"));
        request.Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/vnd.api+json");
        var reply = await http.SendAsync(ConnectorHttp.TerrakubeClient, Name, integration, request, ct);
        if (!reply.IsSuccess)
        {
            // Cut by a proxy or failed on the way: the write may have been done.
            var failure = ConnectorHttp.Failure(Name, reply, null, null);
            throw (int)reply.Status is 408 or >= 500 ? ApiException.ConnectorUnavailable(failure.Message, failure.TechnicalDetails, answerLost: true) : failure;
        }

        IReadOnlyList<TerrakubeItem> items;
        try
        {
            items = string.IsNullOrWhiteSpace(reply.Body) ? [] : ConnectorHttp.Parse(Name, reply, TerrakubeJson.ReadItems);
        }
        catch (ApiException ex)
        {
            throw ApiException.ConnectorUnavailable(ex.Message, ex.TechnicalDetails, answerLost: true);
        }

        return items.Count > 0 ? items[0] : new TerrakubeItem(body["data"]?["id"]?.GetValue<string>() ?? "", null, null, null, null, false);
    }

    private async Task<TerrakubeRead> ReadAsync(IntegrationSettings integration, CancellationToken ct)
    {
        var spaces = new List<(string Org, TerrakubeItem Workspace)>();
        foreach (var organization in (await ItemsAsync(integration, "/api/v1/organization", ct)).Where(o => !o.Deleted))
        {
            var org = Uri.EscapeDataString(organization.Id);
            spaces.AddRange((await ItemsAsync(integration, $"/api/v1/organization/{org}/workspace", ct)).Where(w => !w.Deleted).Select(w => (org, w)));
        }

        using var gate = new SemaphoreSlim(ParallelReads);
        var read = await Task.WhenAll(spaces.Select(async space =>
        {
            await gate.WaitAsync(ct);
            try
            {
                return await StateAsync(integration, space.Org, space.Workspace, ct);
            }
            finally
            {
                gate.Release();
            }
        }));
        return new TerrakubeRead([.. read.Select(r => r.State).OfType<OpenTofuState>()], [.. read.Select(r => r.Error).OfType<string>()]);
    }

    /// <summary>Last state of a workspace (null if it has none) and its last job; a failure only applies to this workspace.</summary>
    private async Task<(OpenTofuState? State, string? Error)> StateAsync(IntegrationSettings integration, string org, TerrakubeItem workspace, CancellationToken ct)
    {
        var label = workspace.Name ?? workspace.Id;
        var path = $"/api/v1/organization/{org}/workspace/{Uri.EscapeDataString(workspace.Id)}";
        try
        {
            var last = (await ItemsAsync(integration, path + "/history?sort=-createdDate&page[size]=1", ct))
                .Where(h => h.Output is not null).MaxBy(h => h.Created ?? DateTimeOffset.MinValue);
            if (last is null)
                return (null, null);
            var url = StateUrl(integration, last.Output!);
            if (url is null)
                return (null, F(Messages.Terrakube_Error_StateHost, label));
            var job = (await ItemsAsync(integration, path + "/job?sort=-id&page[size]=1", ct))
                .MaxBy(j => long.TryParse(j.Id, out var id) ? id : 0);
            var reply = await GetAsync(integration, url, AnyType, ct);
            var state = ConnectorHttp.Parse(Name, reply, body => TerrakubeJson.ReadState(label, body));
            return (state with { At = last.Created, LastRun = TerrakubeJson.RunState(job?.Status) }, null);
        }
        catch (ApiException ex)
        {
            logger.LogInformation("État Terrakube de l'espace {Workspace} illisible : {Message}", label, ex.Message);
            return (null, $"{label} : {ex.Message}");
        }
    }

    /// <summary>Link of the state, only if it leads to the configured host (same scheme, host and port); a relative link
    /// starts from the configured address.</summary>
    internal static Uri? StateUrl(IntegrationSettings integration, string output)
    {
        var root = ConnectorHttp.Endpoint(integration, "/");
        if (!Uri.TryCreate(root, output, out var url))
            return null;
        return Uri.Compare(url, root, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0 ? url : null;
    }

    private async Task<IReadOnlyList<TerrakubeItem>> ItemsAsync(IntegrationSettings integration, string path, CancellationToken ct)
    {
        var reply = await GetAsync(integration, ConnectorHttp.Endpoint(integration, path), "application/vnd.api+json, application/json", ct);
        return ConnectorHttp.Parse(Name, reply, TerrakubeJson.ReadItems);
    }

    private async Task<ConnectorReply> GetAsync(IntegrationSettings integration, Uri url, string accept, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", integration.Secret);
        request.Headers.Accept.ParseAdd(accept);
        var reply = await http.SendAsync(ConnectorHttp.TerrakubeClient, Name, integration, request, ct);
        return reply.IsSuccess ? reply : throw ConnectorHttp.Failure(Name, reply, null, null);
    }
}
