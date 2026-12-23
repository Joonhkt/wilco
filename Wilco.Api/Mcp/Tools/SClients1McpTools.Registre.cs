using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools, continued: operation catalog and client registry (in the database, or in Semaphore: without arming, like
///     the screen), detected clients and their takeover, a client's network by OpenTofu (armed on the datacenter, like their screen), environment and
///     portal account of a client (reads). The portal account is never created or removed by a key.
/// </summary>
internal sealed partial class SClients1McpTools
{
    private const string LimitHelp = "Max lines (default 100, at most 500).";
    private const string ClientDatacenterHelp = "Datacenter of the clients, id or name (see get_client_registry_datacenters).";

    // ------------------------------------------------------------------ catalogue

    [McpServerTool(Name = "create_client_catalog", Title = "Add a catalog operation", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Add an operation to the clients catalog (Semaphore template checked, nothing written in Semaphore). Parameters as a JSON list (name, label, type, required, defaultValue, help).")]
    [McpMirror(typeof(ClientsCatalogController), nameof(ClientsCatalogController.CreateAsync))]
    public Task<string> CreateClientCatalogAsync([Description("Semaphore template id.")] [Range(1, int.MaxValue)] int templateId,
        [Description("Semaphore template name.")] [Required] [MaxLength(200)] string templateName,
        [Description("Label shown on the client page.")] [Required] [MaxLength(100)] string label,
        [Description("Category.")] [AllowedValues(nameof(ClientOperationCategory.Update), nameof(ClientOperationCategory.Maintenance), nameof(ClientOperationCategory.Deploy))]
        string category = nameof(ClientOperationCategory.Maintenance),
        [Description("Right required (ClientsOperate, ClientsUpdate…).")] [MaxLength(64)] string capability = Entities.Constants.Capabilities.ClientsOperate,
        [Description("Confirmation.")] [AllowedValues(nameof(ClientOperationConfirmation.Simple), nameof(ClientOperationConfirmation.Retype), nameof(ClientOperationConfirmation.RetypeArmed))]
        string confirmation = nameof(ClientOperationConfirmation.Retype),
        [Description("Parameters, a JSON list.")] [MaxLength(8000)] string? parametersJson = null,
        [Description("Description.")] [MaxLength(500)] string? description = null,
        [Description("Semaphore project id (empty: the default one).")] [Range(1, int.MaxValue)] int? projectId = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await CheckAsync(ct);
            var parameters = InfraMcpRules.ClientParameters(parametersJson, out var problem)
                             ?? throw await gate.RefusedAsync(Tool(), StatusCodes.Status400BadRequest, problem!);
            var created = await RefusingAsync(() => catalog.CreateAsync(new ClientOperationUpsertRequest
            {
                ProjectId = projectId, TemplateId = templateId, TemplateName = templateName.Trim(), Label = label.Trim(), Description = TextRules.NullIfBlank(description),
                Category = Enum.Parse<ClientOperationCategory>(category), Capability = capability.Trim(), Parameters = parameters,
                Confirmation = Enum.Parse<ClientOperationConfirmation>(confirmation)
            }, gate.User, ct));
            return Saved(Messages.Mcp_SClients_Operation, created.Label, created);
        });

    [McpServerTool(Name = "import_client_catalog", Title = "Import proposed catalog operations", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Add the operations proposed from these Semaphore templates (see get_client_catalog_proposals), all checked before the first write.")]
    [McpMirror(typeof(ClientsCatalogController), nameof(ClientsCatalogController.ImportAsync))]
    public Task<string> ImportClientCatalogAsync([Description("Semaphore template ids of the proposals to add.")] [Required] [MaxLength(100)] int[] templateIds,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await CheckAsync(ct);
            var proposals = await RefusingAsync(() => catalog.ProposeAsync(ct));
            var chosen = proposals.Proposals.Where(p => !p.Known && templateIds.Contains(p.Operation.TemplateId)).Select(p => p.Operation).ToList();
            var imported = await RefusingAsync(() => catalog.ImportAsync(new ClientCatalogImportRequest { Operations = chosen }, gate.User, ct));
            return InfraMcpRules.ClientsText(imported, InfraMcpRules.MaxLimit);
        });

    [McpServerTool(Name = "update_client_catalog", Title = "Edit a catalog operation", Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Edit a catalog operation (omitted values are kept). Deactivated, it leaves the client pages; tasks already run still cite it.")]
    [McpMirror(typeof(ClientsCatalogController), nameof(ClientsCatalogController.UpdateAsync))]
    public Task<string> UpdateClientCatalogAsync([Description("Operation id (see list_client_catalogs).")] [Range(1, int.MaxValue)] int id,
        [Description("New label.")] [MaxLength(100)] string? label = null,
        [Description("New description.")] [MaxLength(500)] string? description = null,
        [Description("Right required.")] [MaxLength(64)] string? capability = null,
        [Description("Confirmation.")] [AllowedValues(nameof(ClientOperationConfirmation.Simple), nameof(ClientOperationConfirmation.Retype), nameof(ClientOperationConfirmation.RetypeArmed))]
        string? confirmation = null,
        [Description("Parameters, a JSON list (replaces them).")] [MaxLength(8000)] string? parametersJson = null,
        [Description("Active or not.")] bool? active = null,
        [Description("Rank in its category.")] [Range(0, 10000)] int? sortOrder = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await CheckAsync(ct);
            var current = await catalog.FindAsync(id, ct)
                          ?? throw await gate.RefusedAsync(Tool(), StatusCodes.Status404NotFound, string.Format(C, Messages.Mcp_SClients_Operation, id));
            var parameters = parametersJson is null ? current.Parameters
                : InfraMcpRules.ClientParameters(parametersJson, out var problem) ?? throw await gate.RefusedAsync(Tool(), StatusCodes.Status400BadRequest, problem!);
            var saved = await RefusingAsync(() => catalog.UpdateAsync(id, new ClientOperationUpsertRequest
            {
                Version = current.Version, ProjectId = current.ProjectId, TemplateId = current.TemplateId, TemplateName = current.TemplateName,
                Label = label?.Trim() ?? current.Label, Description = description is null ? current.Description : TextRules.NullIfBlank(description),
                Category = current.Category, Capability = capability?.Trim() ?? current.Capability, Parameters = parameters,
                Confirmation = confirmation is null ? current.Confirmation : Enum.Parse<ClientOperationConfirmation>(confirmation),
                Active = active ?? current.Active, SortOrder = sortOrder ?? current.SortOrder
            }, gate.User, ct));
            return Saved(Messages.Mcp_SClients_Operation, saved.Label, saved);
        });

    // ------------------------------------------------------------------ registre

    [McpServerTool(Name = "import_client_registry", Title = "Import client pools", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Import pools of a clients datacenter as client sheets (all new ones when none is given; see preview_client_registry_import). Nothing is written in Proxmox.")]
    [McpMirror(typeof(ClientsRegistryController), nameof(ClientsRegistryController.ImportAsync))]
    public Task<string> ImportClientRegistryAsync([Description(ClientDatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Pools to import (empty: all new ones).")] [MaxLength(200)] string[]? pools = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await CheckAsync(ct);
            var dc = await ClientDatacenterAsync(datacenter, ct);
            return InfraMcpRules.ClientsText(await RefusingAsync(() => registry.ImportAsync(new ClientImportRequest
            {
                DatacenterId = dc.Id, Pools = [.. (pools ?? []).Select(p => p.Trim()).Where(p => p.Length > 0)]
            }, gate.User, ct)), InfraMcpRules.MaxLimit);
        });

    [McpServerTool(Name = "import_client_registry_semaphore", Title = "Import clients from Semaphore", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Import Semaphore environments as client sheets (all importable ones when none is given; see preview_client_registry_semaphore_import).")]
    [McpMirror(typeof(ClientsRegistryController), nameof(ClientsRegistryController.ImportSemaphoreAsync))]
    public Task<string> ImportClientRegistrySemaphoreAsync([Description("Semaphore environment ids (empty: all importable ones).")] [MaxLength(500)] int[]? environmentIds = null,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await CheckAsync(ct);
            return InfraMcpRules.ClientsText(await RefusingAsync(() => registry.ImportSemaphoreAsync(
                new ClientSemaphoreImportRequest { EnvironmentIds = environmentIds ?? [] }, gate.User, ct)), InfraMcpRules.MaxLimit);
        });

    [McpServerTool(Name = "create_client_registry", Title = "Add a client sheet", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Add a client sheet by hand (its pool checked in Proxmox, nothing written there). The application version is set on the screen.")]
    [McpMirror(typeof(ClientsRegistryController), nameof(ClientsRegistryController.CreateAsync))]
    public Task<string> CreateClientRegistryAsync([Description("Client code.")] [Required] [MaxLength(64)] string code,
        [Description("Company name.")] [Required] [MaxLength(200)] string name,
        [Description(ClientDatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Proxmox pool of the client.")] [Required] [MaxLength(64)] string pool,
        [Description("Contact.")] [MaxLength(200)] string? contact = null,
        [Description("Maintenance window.")] [MaxLength(200)] string? maintenanceWindow = null,
        [Description("Notes.")] [MaxLength(2000)] string? notes = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await CheckAsync(ct);
            var dc = await ClientDatacenterAsync(datacenter, ct);
            var created = await RefusingAsync(() => registry.CreateAsync(new ClientUpsertRequest
            {
                Code = code.Trim(), Name = name.Trim(), DatacenterId = dc.Id, Pool = pool.Trim(), Contact = TextRules.NullIfBlank(contact),
                MaintenanceWindow = TextRules.NullIfBlank(maintenanceWindow), Notes = TextRules.NullIfBlank(notes)
            }, gate.User, ct));
            return Answer(created, created);
        });

    [McpServerTool(Name = "update_client_registry", Title = "Edit a client sheet", Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Edit a client sheet (omitted values are kept, the code never changes). A changed name goes to its Semaphore environment too.")]
    [McpMirror(typeof(ClientsRegistryController), nameof(ClientsRegistryController.UpdateAsync))]
    public Task<string> UpdateClientRegistryAsync([Description(CodeHelp)] [Required] [MaxLength(64)] string code,
        [Description("Company name.")] [MaxLength(200)] string? name = null,
        [Description("Proxmox pool of the client.")] [MaxLength(64)] string? pool = null,
        [Description("Guacamole group.")] [MaxLength(200)] string? guacamoleGroup = null,
        [Description("Uptime Kuma filter.")] [MaxLength(200)] string? uptimeFilter = null,
        [Description("Contact.")] [MaxLength(200)] string? contact = null,
        [Description("Maintenance window.")] [MaxLength(200)] string? maintenanceWindow = null,
        [Description("Notes.")] [MaxLength(2000)] string? notes = null, CancellationToken ct = default) =>
        OnClientAsync(code, async client =>
        {
            var sheet = InfraMcpRules.ClientSheet(client);
            var request = sheet with
            {
                Name = name?.Trim() ?? sheet.Name, Pool = pool?.Trim() ?? sheet.Pool, GuacamoleGroup = Keep(guacamoleGroup, sheet.GuacamoleGroup),
                UptimeFilter = Keep(uptimeFilter, sheet.UptimeFilter), Contact = Keep(contact, sheet.Contact), MaintenanceWindow = Keep(maintenanceWindow, sheet.MaintenanceWindow),
                Notes = Keep(notes, sheet.Notes)
            };
            var saved = await RefusingAsync(() => registry.UpdateAsync(client.Code, request, gate.User, ct));
            return Answer(saved, saved);
        }, ct, visible: false);

    [McpServerTool(Name = "set_client_registry_active", Title = "Activate or deactivate a client", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Activate or deactivate a client without touching the rest of its sheet.")]
    [McpMirror(typeof(ClientsRegistryController), nameof(ClientsRegistryController.SetActiveAsync))]
    public Task<string> SetClientRegistryActiveAsync([Description(CodeHelp)] [Required] [MaxLength(64)] string code,
        [Description("True: active.")] bool active, CancellationToken ct = default) =>
        OnClientAsync(code, async client =>
        {
            var saved = await RefusingAsync(() => registry.SetActiveAsync(client.Code, active, gate.User, ct));
            return Answer(saved, saved);
        }, ct, visible: false);

    [McpServerTool(Name = "create_client_registry_semaphore_environment", Title = "Create the Semaphore environment of a client", Destructive = false, Idempotent = false,
        OpenWorld = true)]
    [Description("Give a client sheet without one its Semaphore environment: the one already named after its code or pool is linked, else one is created (no secret).")]
    [McpMirror(typeof(ClientsRegistryController), nameof(ClientsRegistryController.CreateSemaphoreEnvironmentAsync))]
    public Task<string> CreateClientRegistrySemaphoreEnvironmentAsync([Description(CodeHelp)] [Required] [MaxLength(64)] string code, CancellationToken ct = default) =>
        OnClientAsync(code, async client =>
        {
            var saved = await RefusingAsync(() => registry.CreateSemaphoreEnvironmentAsync(client.Code, gate.User, ct));
            return Answer(saved, saved);
        }, ct, visible: false);

    [McpServerTool(Name = "delete_client_registry", Title = "Delete a never deployed client sheet", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete the sheet of a client never deployed (no VM in its pool, no deployment, no probe). Ask the user to type the client name and pass it as confirmName." + Arming)]
    [McpMirror(typeof(ClientsRegistryController), nameof(ClientsRegistryController.DeleteSheetAsync))]
    public Task<string> DeleteClientRegistryAsync([Description(CodeHelp)] [Required] [MaxLength(64)] string code,
        [Description("The client name, typed by the user to confirm (never filled in by you).")] [Required] [MaxLength(200)] string confirmName,
        CancellationToken ct = default) =>
        OnClientAsync(code, async client =>
        {
            await ConfirmAsync(confirmName, client.Name);
            return await ArmedAsync(client, TokenArmingRules.ClientSheetDelete, client.Code, async () =>
            {
                await registry.DeleteSheetAsync(client.Code, confirmName.Trim(), gate.User, ct);
                return InfraMcpRules.Done(string.Format(C, Messages.Mcp_SClients_Client, client.Name));
            }, ct);
        }, ct, visible: false);

    // ------------------------------------------------------------------ detected clients and network

    [McpServerTool(Name = "list_detected_clients", Title = "List the detected clients", ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("Clients detected on the clients datacenters (VLANs, pool, machines, what is missing, OpenTofu state), in the registry or not. Nothing is written.")]
    [McpMirror(typeof(ClientsRegistryController), nameof(ClientsRegistryController.GetDetectedAsync))]
    public Task<string> ListDetectedClientsAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientsText(await environments.DetectAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "take_over_detected_client", Title = "Take over a detected client", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Take over a detected client: its sheet is created from what was read; nothing is deployed nor written in Proxmox or Terrakube." + Arming)]
    [McpMirror(typeof(ClientsRegistryController), nameof(ClientsRegistryController.TakeOverAsync))]
    public Task<string> TakeOverDetectedClientAsync([Description(ClientDatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Number of the detected client (0 to 99).")] [Range(0, ClientEnvironmentRules.MaxCc)] int cc, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await CheckAsync(ct);
            var dc = await ClientDatacenterAsync(datacenter, ct);
            return await ArmedAsync(null, TokenArmingRules.ClientTakeOver, "n° " + cc.ToString(System.Globalization.CultureInfo.InvariantCulture), async () =>
            {
                var created = await environments.TakeOverAsync(new ClientTakeOverRequest { DatacenterId = dc.Id, Cc = cc }, gate.User, ct);
                return Answer(created, created);
            }, ct, dc.Id);
        });

    [McpServerTool(Name = "get_client_environment", Title = "Get the network of a client", ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("Network of a client: its VLANs read in Proxmox, the OpenTofu state read in Terrakube, the gaps and where each machine comes from. Nothing is written.")]
    [McpMirror(typeof(ClientsController), nameof(ClientsController.GetEnvironmentAsync))]
    public Task<string> GetClientEnvironmentAsync([Description(CodeHelp)] [Required] [MaxLength(64)] string code,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        OnClientAsync(code, async client =>
        {
            // Like the API: the environment covers the whole client, refused in a partial view.
            try
            {
                await clients.FindSeenWholeAsync(client.Code, Access, ct);
            }
            catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status403Forbidden)
            {
                throw await gate.RefusedAsync(Tool(nameof(GetClientEnvironmentAsync)), ex.StatusCode, ex.Message);
            }

            return InfraMcpRules.ClientsText(await environments.GetForClientAsync(client, ct), InfraMcpRules.Limit(limit));
        }, ct, writes: false);

    [McpServerTool(Name = "get_client_portal_account", Title = "Get the portal account of a client", ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("Portal account of a client: directory ready, its group, the address and role of its account. Never a password; a key never creates nor removes it.")]
    [McpMirror(typeof(ClientPortalAccountController), nameof(ClientPortalAccountController.GetAsync))]
    public Task<string> GetClientPortalAccountAsync([Description(CodeHelp)] [Required] [MaxLength(64)] string code, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientsText(await portal.GetAsync(code.Trim(), ct), InfraMcpRules.MaxLimit), ct);

    [McpServerTool(Name = "get_client_network_setup", Title = "Get the client network setup", ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("What composing a client environment needs: allowed clients datacenters, next free client number, launchers ready or not, machine sizes, application packages.")]
    [McpMirror(typeof(ClientsNetworkController), nameof(ClientsNetworkController.GetSetupAsync))]
    public Task<string> GetClientNetworkSetupAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientsText(await network.GetSetupAsync(Access, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_client_network_plan", Title = "Plan the network of a client", ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("What deploy_client_network would create (pool, 3 VLANs, ranges, workspace, machines, applications, probes) and the collisions. Nothing is written.")]
    [McpMirror(typeof(ClientsNetworkController), nameof(ClientsNetworkController.PlanAsync))]
    public Task<string> GetClientNetworkPlanAsync([Description(ClientDatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Code of the new client.")] [Required] [MaxLength(64)] string code,
        [Description("Company name.")] [Required] [MaxLength(200)] string name,
        [Description("Client number, 0 to 99 (empty: the next free one).")] [Range(0, ClientEnvironmentRules.MaxCc)] int? cc = null,
        [Description(MachinesHelp)] [MaxLength(20)] string[]? machines = null,
        [Description(ApplicationsHelp)] [MaxLength(20)] string[]? applications = null,
        [Description(ApplicationValuesHelp)] [MaxLength(100)] string[]? applicationValues = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await CheckAsync(ct);
            var request = await NetworkRequestAsync(datacenter, code, name, cc, nameof(OpenTofuLauncher.Semaphore), machines, applications, applicationValues, null, ct);
            return InfraMcpRules.ClientsText(await RefusingAsync(() => network.PlanAsync(request, Access, ct)), InfraMcpRules.MaxLimit);
        });

    [McpServerTool(Name = "deploy_client_network", Title = "Deploy the network of a client", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Deploy the network (and machines) of a new client by OpenTofu, a job; any destruction refused. First call: the plan and previewId; then with it and the code-NN typed by the user." + Arming)]
    [McpMirror(typeof(ClientsNetworkController), nameof(ClientsNetworkController.DeployAsync))]
    public Task<string> DeployClientNetworkAsync([Description(ClientDatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Code of the new client.")] [Required] [MaxLength(64)] string code,
        [Description("Company name.")] [Required] [MaxLength(200)] string name,
        [Description("Client number, 0 to 99 (empty: the next free one).")] [Range(0, ClientEnvironmentRules.MaxCc)] int? cc = null,
        [Description("Launcher of OpenTofu.")] [AllowedValues(nameof(OpenTofuLauncher.Semaphore), nameof(OpenTofuLauncher.Terrakube))] string launcher = nameof(OpenTofuLauncher.Semaphore),
        [Description(MachinesHelp)] [MaxLength(20)] string[]? machines = null,
        [Description(ApplicationsHelp)] [MaxLength(20)] string[]? applications = null,
        [Description(ApplicationValuesHelp)] [MaxLength(100)] string[]? applicationValues = null,
        [Description("The code-NN (code and client number) shown by the plan, typed by the user (never filled in by you).")] [MaxLength(80)] string? confirmName = null,
        [Description(Preview)] [MaxLength(McpPreviewRules.Length)] string? previewId = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await CheckAsync(ct);
            var request = await NetworkRequestAsync(datacenter, code, name, cc, launcher, machines, applications, applicationValues, confirmName, ct);
            var plan = await RefusingAsync(() => network.PlanAsync(request, Access, ct));
            var text = InfraMcpRules.ClientsText(plan, InfraMcpRules.MaxLimit);
            var id = InfraMcpRules.ClientPreviewId(Tool(), request.DatacenterId, text + "|" + launcher,
                request.Applications.SelectMany(a => a.Values.Keys.Select(k => $"{a.Machine}:{a.PackageId}:{k}")));
            if (!McpPreviewRules.Check(id, previewId))
                return InfraMcpRules.ClientPreview(text, id, plan.ConfirmCode, previewId is not null);
            await ConfirmAsync(confirmName, plan.ConfirmCode);
            return await ArmedAsync(null, TokenArmingRules.ClientNetwork, request.Code, async () =>
            {
                var job = await network.DeployAsync(request with { Cc = plan.Cc }, gate.User, Access, ct);
                return InfraMcpRules.Job(string.Format(C, Messages.Mcp_SClients_Client, request.Name), job) + string.Format(C, Messages.Mcp_EcrVm_JobId, job.Id);
            }, ct, request.DatacenterId);
        });

    private const string MachinesHelp = "Machines, one 'role/kind/system/size' per entry, e.g. Application/Vm/Debian13/M.";
    private const string ApplicationsHelp = "Application packages, one 'machine:packageId' per entry (see get_client_network_setup).";
    private const string ApplicationValuesHelp = "Values of the packages, one 'machine:packageId:name=value' per entry; secret ones are never logged nor returned.";

    /// <summary>Request of a client's network: the clients' datacenter, machines and applications read (an unreadable entry: refusal traced).</summary>
    private async Task<ClientNetworkDeployRequest> NetworkRequestAsync(string datacenter, string code, string name, int? cc, string launcher, string[]? machines,
        string[]? applications, string[]? applicationValues, string? confirmName, CancellationToken ct, [System.Runtime.CompilerServices.CallerMemberName] string method = "")
    {
        var dc = await ClientDatacenterAsync(datacenter, ct, method);
        var parsedMachines = InfraMcpRules.ClientMachines(machines, out var problem);
        var parsedApps = problem is null ? InfraMcpRules.ClientApplications(applications, applicationValues, out problem) : null;
        if (problem is not null)
            throw await gate.RefusedAsync(Tool(method), StatusCodes.Status400BadRequest, problem);
        return new ClientNetworkDeployRequest
        {
            DatacenterId = dc.Id, Code = code.Trim(), Name = name.Trim(), Cc = cc, Launcher = Enum.Parse<OpenTofuLauncher>(launcher), Machines = parsedMachines!,
            Applications = parsedApps!, ConfirmCode = confirmName?.Trim()
        };
    }

    /// <summary>The clients' datacenter by identifier or name; unknown: refusal traced (404), like the API.</summary>
    private async Task<DatacenterRef> ClientDatacenterAsync(string datacenter, CancellationToken ct, [System.Runtime.CompilerServices.CallerMemberName] string method = "")
    {
        var wanted = datacenter.Trim();
        return (await registry.GetDatacentersAsync(ct)).FirstOrDefault(d => string.Equals(d.Id, wanted, StringComparison.Ordinal)
                                                                             || string.Equals(d.Name, wanted, StringComparison.OrdinalIgnoreCase))
               ?? throw await gate.RefusedAsync(Tool(method), StatusCodes.Status404NotFound, string.Format(C, Messages.Error_Datacenter_NotFound, wanted));
    }

    /// <summary>Read: the checks of the mirrored action (without write rate limit), then the service.</summary>
    private Task<string> ReadAsync(Func<Task<string>> read, CancellationToken ct, [System.Runtime.CompilerServices.CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(McpMirrors.Of(GetType(), method), new McpTarget(""), Tool(method), false, ct);
            return await read();
        });

    private static string Saved(string format, string what, object? result) =>
        InfraMcpRules.Done(string.Format(C, format, what), InfraMcpRules.ClientsText(result, InfraMcpRules.MaxLimit));

    /// <summary>Given value (empty: cleared) or that of the page if nothing is given.</summary>
    private static string? Keep(string? given, string? current) => given is null ? current : TextRules.NullIfBlank(given);
}
