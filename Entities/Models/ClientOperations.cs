using System.Text.Json.Serialization;
using Entities.Localization;

namespace Entities.Models;

// Clients area, operations: catalog of operations (Semaphore templates presented to support), launches followed live, wizard to deploy a
// new client, destruction of a client's environment.

/// <summary>Category of a catalog operation (layout of the Operations tab of the client page).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientOperationCategory>))]
public enum ClientOperationCategory
{
    /// <summary>"Update" of the client's servers.</summary>
    Update,

    /// <summary>"Maintenance": any other routine operation.</summary>
    Maintenance,

    /// <summary>"Deployment" of a new client (wizard /clients/new, not the client page).</summary>
    Deploy,

    /// <summary>"Destruction" of a client's environment (Destroy the environment).</summary>
    Destroy
}

/// <summary>Confirmation asked before launching an operation.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientOperationConfirmation>))]
public enum ClientOperationConfirmation
{
    /// <summary>A confirmation that recalls the client and its datacenter.</summary>
    Simple,

    /// <summary>Client code typed again.</summary>
    Retype,

    /// <summary>Client code typed again and arming of the client's datacenter (production).</summary>
    RetypeArmed
}

/// <summary>Type of an operation parameter (taken from the survey variables of the Semaphore template).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientParameterType>))]
public enum ClientParameterType
{
    Text,
    Integer,

    /// <summary>Choice in a list (Semaphore "enum" variable).</summary>
    Choice,

    /// <summary>Secret value: never kept or traced (masked in the tracking and the audit).</summary>
    Secret
}

/// <summary>Choice of a "list" parameter: label shown and value passed.</summary>
public sealed record ClientParameterChoice
{
    public string Label { get; init; } = "";
    public string Value { get; init; } = "";
}

/// <summary>Parameter entered when launching an operation (extra variable passed to the Semaphore task).</summary>
public sealed record ClientOperationParameter
{
    /// <summary>Name of the Ansible variable ("service").</summary>
    public string Name { get; init; } = "";

    /// <summary>Label shown ("Service to restart").</summary>
    public string Label { get; init; } = "";

    public ClientParameterType Type { get; init; } = ClientParameterType.Text;
    public bool Required { get; init; }
    public string? DefaultValue { get; init; }

    /// <summary>Help shown under the field.</summary>
    public string? Help { get; init; }

    public IReadOnlyList<ClientParameterChoice> Choices { get; init; } = [];
}

/// <summary>Catalog operation: a Semaphore template presented to support, with its parameters and its confirmation.</summary>
public sealed record ClientOperationDto
{
    public int Id { get; init; }

    /// <summary>Semaphore project of the template (the clients' one).</summary>
    public int ProjectId { get; init; }

    public int TemplateId { get; init; }

    /// <summary>Name of the template when it was saved (display).</summary>
    public string TemplateName { get; init; } = "";

    /// <summary>Button label ("Restart the application").</summary>
    public string Label { get; init; } = "";

    /// <summary>What the operation does, in one or two sentences (shown to the operator).</summary>
    public string? Description { get; init; }

    public ClientOperationCategory Category { get; init; }

    /// <summary>Function required on the client ("Operate the clients", "Update the clients"…).</summary>
    public string Capability { get; init; } = "";

    public IReadOnlyList<ClientOperationParameter> Parameters { get; init; } = [];
    public ClientOperationConfirmation Confirmation { get; init; }
    public bool Active { get; init; } = true;

    /// <summary>Rank in its category (smallest first).</summary>
    public int SortOrder { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
    public string CreatedBy { get; init; } = "";
    public DateTimeOffset? UpdatedAt { get; init; }
    public string? UpdatedBy { get; init; }

    /// <summary>Version of the entry (changes at each save): a change made in the meantime is not overwritten.</summary>
    public uint Version { get; init; }
}

/// <summary>Creation or change of a catalog operation.</summary>
public sealed record ClientOperationUpsertRequest
{
    /// <summary>Change: version read; if outdated, the change is refused (409).</summary>
    public uint? Version { get; init; }

    /// <summary>Semaphore project of the template; empty: default project from the Integrations.</summary>
    public int? ProjectId { get; init; }

    public int TemplateId { get; init; }
    public string TemplateName { get; init; } = "";
    public string Label { get; init; } = "";
    public string? Description { get; init; }
    public ClientOperationCategory Category { get; init; } = ClientOperationCategory.Maintenance;
    public string Capability { get; init; } = Constants.Capabilities.ClientsOperate;
    public IReadOnlyList<ClientOperationParameter> Parameters { get; init; } = [];
    public ClientOperationConfirmation Confirmation { get; init; } = ClientOperationConfirmation.Retype;
    public bool Active { get; init; } = true;
    public int SortOrder { get; init; }
}

/// <summary>Semaphore template offered for the catalog, and the operations that already use it.</summary>
public sealed record ClientCatalogTemplateDto
{
    public required SemaphoreTemplateDto Template { get; init; }
    public IReadOnlyList<int> OperationIds { get; init; } = [];
}

/// <summary>Templates of the clients' Semaphore project, or the state of the connector.</summary>
public sealed record ClientCatalogTemplatesDto
{
    public bool Configured { get; init; }
    public int? ProjectId { get; init; }
    public IReadOnlyList<ClientCatalogTemplateDto> Templates { get; init; } = [];
    public string? Error { get; init; }
}

/// <summary>Operation proposed from a template ("Propose" on the catalog card, or the bulk add).</summary>
public sealed record ClientCatalogProposalDto
{
    public required ClientOperationUpsertRequest Operation { get; init; }

    /// <summary>The template already has an operation in the catalog: unticked by default.</summary>
    public bool Known { get; init; }
}

/// <summary>Catalog proposals, or the state of the connector.</summary>
public sealed record ClientCatalogProposalsDto
{
    public bool Configured { get; init; }
    public int? ProjectId { get; init; }
    public IReadOnlyList<ClientCatalogProposalDto> Proposals { get; init; } = [];
    public string? Error { get; init; }
}

/// <summary>Adding several proposed operations.</summary>
public sealed record ClientCatalogImportRequest
{
    public IReadOnlyList<ClientOperationUpsertRequest> Operations { get; init; } = [];
}

/// <summary>Nature of a launch from the application.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientRunKind>))]
public enum ClientRunKind
{
    /// <summary>Catalog operation launched from the client page.</summary>
    Operation,

    /// <summary>Deployment of a new client (wizard).</summary>
    Deploy,

    /// <summary>Destruction of a client's environment.</summary>
    Destroy,

    /// <summary>Large button of the page ("Restart the application", "Restart the VPN"): template set in the Settings, outside the catalog.</summary>
    Action
}

/// <summary>Parameter of a launch as it is shown (secrets masked).</summary>
public sealed record ClientRunValue(string Name, string Label, string Value);

/// <summary>Semaphore task launched by the application for a client: who, what, when, with what, and where it stands.</summary>
public sealed record ClientRunDto
{
    public long Id { get; init; }
    public string ClientCode { get; init; } = "";
    public string ClientName { get; init; } = "";
    public ClientRunKind Kind { get; init; }

    /// <summary>Catalog operation launched (null if it has been removed since).</summary>
    public int? OperationId { get; init; }

    /// <summary>Label kept at launch: translated when it comes from the application, as is when it is the name chosen in the catalog.</summary>
    public string Label { get => ResourceTexts.NameInViewerLanguage(field) ?? ""; init; } = "";
    public ClientOperationCategory Category { get; init; }
    public int ProjectId { get; init; }
    public int TemplateId { get; init; }

    /// <summary>Semaphore task.</summary>
    public int TaskId { get; init; }

    public SemaphoreTaskStatus Status { get; init; } = SemaphoreTaskStatus.Waiting;
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; }

    /// <summary>Person who launched it (Semaphore only sees the service account).</summary>
    public string User { get; init; } = "";

    public IReadOnlyList<ClientRunValue> Values { get; init; } = [];

    /// <summary>Motif saisi (destruction).</summary>
    public string? Reason { get; init; }

    /// <summary>End message (Semaphore error, task not found…).</summary>
    public string? Message { get; init; }

    /// <summary>Operation number ("26A-143"), null before its launch.</summary>
    public string? OperationNumber { get; init; }

    /// <summary>The caller can stop it (same function as for launching it, task in progress).</summary>
    public bool CanStop { get; init; }

    public bool IsFinished => Status is SemaphoreTaskStatus.Success or SemaphoreTaskStatus.Error or SemaphoreTaskStatus.Stopped or SemaphoreTaskStatus.Unknown;
}

/// <summary>A launch and its log, read again live.</summary>
public sealed record ClientRunDetailDto
{
    public required ClientRunDto Run { get; init; }
    public IReadOnlyList<SemaphoreOutputLine> Output { get; init; } = [];

    /// <summary>Log unreadable for now (Semaphore unreachable): the tracking resumes at the next reading.</summary>
    public string? Error { get; init; }
}

/// <summary>Operation offered on a client's page.</summary>
public sealed record ClientOperationChoiceDto
{
    public required ClientOperationDto Operation { get; init; }

    /// <summary>Reason why it cannot be launched now (missing Semaphore environment…), otherwise null.</summary>
    public string? Unavailable { get; init; }
}

/// <summary>Operations tab of the client page: allowed operations, recent launches, destruction.</summary>
public sealed record ClientOperationsDto
{
    public required DatacenterRef Datacenter { get; init; }

    /// <summary>Catalog operations the caller can launch on this client (update, maintenance).</summary>
    public IReadOnlyList<ClientOperationChoiceDto> Operations { get; init; } = [];

    /// <summary>Tasks launched by the application for this client, most recent first (tasks in progress at the top).</summary>
    public IReadOnlyList<ClientRunDto> Runs { get; init; } = [];

    public ClientConnectorState Semaphore { get; init; }

    /// <summary>What prevents launching anything (Semaphore not configured, client environment missing…).</summary>
    public string? Message { get; init; }

    /// <summary>"Destroy a client" on this client, and a destruction operation in the catalog.</summary>
    public bool CanDestroy { get; init; }

    public ClientOperationDto? DestroyOperation { get; init; }
}

/// <summary>Launch of an operation: parameter values and client code typed again (depending on the confirmation).</summary>
public sealed record ClientOperationLaunchRequest
{
    public IReadOnlyDictionary<string, string?> Values { get; init; } = new Dictionary<string, string?>();

    /// <summary>Client code typed again ("typed again" confirmations).</summary>
    public string? ConfirmCode { get; init; }
}

/// <summary>Destruction of a client's environment: code typed again and reason.</summary>
public sealed record ClientDestroyRequest
{
    public string? ConfirmCode { get; init; }
    public string? Reason { get; init; }
}

/// <summary>
///     Deployment rules read from the ".regles" Semaphore environment (read-only): VMID numbering, VM names, roles, pool, VLAN, templates,
///     storage, datacenter.
/// </summary>
public sealed record ClientDeployRules
{
    public int VmIdBase { get; init; }
    public int VmIdStep { get; init; }

    /// <summary>Pattern of a VM name ("{code}-{role}-01").</summary>
    public string VmNamePattern { get; init; } = "";

    public IReadOnlyList<string> Roles { get; init; } = [];

    /// <summary>Pattern of the pool ("{code}").</summary>
    public string PoolPattern { get; init; } = "{code}";

    public int? VlanBase { get; init; }
    public string? Storage { get; init; }

    /// <summary>Name of the client datacenter to deploy to.</summary>
    public string? Datacenter { get; init; }

    /// <summary>Proxmox template of each role ("template_app").</summary>
    public IReadOnlyDictionary<string, string> Templates { get; init; } = new Dictionary<string, string>();
}

/// <summary>What the deployment wizard needs: rules read from Semaphore, deployment operation, datacenter.</summary>
public sealed record ClientDeploySetupDto
{
    public bool SemaphoreConfigured { get; init; }

    /// <summary>Reading impossible or missing setting (rules environment missing, deployment operation missing…).</summary>
    public string? Error { get; init; }

    /// <summary>
    ///     <see cref="Error" /> is a refusal for lack of rights (no "Deploy a client" on the target datacenter): nothing to set in Semaphore,
    ///     the page says so without sending back to the wizard.
    /// </summary>
    public bool Denied { get; init; }

    /// <summary>Name of the rules environment (setting).</summary>
    public string EnvironmentName { get; init; } = "";

    public int? EnvironmentId { get; init; }

    /// <summary>Variables of the rules environment, formatted (read-only).</summary>
    public string? RulesJson { get; init; }

    public ClientDeployRules? Rules { get; init; }

    /// <summary>Unreadable or incomplete rules ("vmid_base manquant"…).</summary>
    public IReadOnlyList<string> RuleProblems { get; init; } = [];

    /// <summary>"Deployment rules validated" setting: otherwise a "Rules to approve" badge.</summary>
    public bool RulesValidated { get; init; }

    /// <summary>Deployment operation of the catalog (its parameters are those of the wizard).</summary>
    public ClientOperationDto? Operation { get; init; }

    public DatacenterRef? Datacenter { get; init; }

    /// <summary>Failed deployments on this datacenter, to retry or abandon (their code is not free as long as they remain).</summary>
    public IReadOnlyList<ClientDto> FailedDeploys { get; init; } = [];
}

/// <summary>New client to deploy: code, company name and values of the deployment operation's parameters.</summary>
public sealed record ClientDeployRequest
{
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public IReadOnlyDictionary<string, string?> Values { get; init; } = new Dictionary<string, string?>();

    /// <summary>Code typed again ("typed again" confirmation of the deployment operation).</summary>
    public string? ConfirmCode { get; init; }

    /// <summary>Variables of the plan shown (<see cref="ClientDeployPlanDto.VariablesJson" />): refused if it is no longer the one computed; null: not checked.</summary>
    public string? ShownPlan { get; init; }
}

/// <summary>Nature of a collision detected before a deployment.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientCollisionKind>))]
public enum ClientCollisionKind
{
    /// <summary>Code already in the registry.</summary>
    Code,

    /// <summary>Pool already present in the datacenter.</summary>
    Pool,

    /// <summary>VMID already taken in the datacenter.</summary>
    VmId,

    /// <summary>VM name already taken in the datacenter.</summary>
    VmName,

    /// <summary>Semaphore environment with this name already present.</summary>
    Environment,

    /// <summary>VLAN already given to another client ("vlan" variable of its Semaphore environment).</summary>
    Vlan,

    /// <summary>No free VMID range left.</summary>
    NoSlot
}

/// <summary>Collision detected before a deployment.</summary>
/// <param name="Kind">Nature of the collision.</param>
/// <param name="Message">What is already taken, in one sentence.</param>
/// <param name="Subject">Name of the VM concerned (VMID or name already taken), to show it on its tile of the plan; null otherwise.</param>
public sealed record ClientCollisionDto(ClientCollisionKind Kind, string Message, string? Subject = null);

/// <summary>VM that a deployment will create.</summary>
public sealed record ClientDeployVmDto(string Role, int VmId, string Name, string? Template);

/// <summary>Values computed for a new client, and the collisions detected.</summary>
public sealed record ClientDeployPlanDto
{
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public DatacenterRef? Datacenter { get; init; }
    public string Pool { get; init; } = "";

    /// <summary>Rank of the VMID range chosen (0: the first one).</summary>
    public int Slot { get; init; }

    public int? Vlan { get; init; }
    public IReadOnlyList<ClientDeployVmDto> Vms { get; init; } = [];

    /// <summary>Variables of the Semaphore environment that will be created for the client (formatted JSON).</summary>
    public string VariablesJson { get; init; } = "{}";

    public IReadOnlyList<ClientCollisionDto> Collisions { get; init; } = [];
    public bool RulesValidated { get; init; }
    public bool CanDeploy => Collisions.Count == 0;
}

/// <summary>Deployment launched: the registry entry created (inactive until it succeeds) and the tracked task.</summary>
public sealed record ClientDeployResultDto
{
    public required ClientDto Client { get; init; }
    public required ClientRunDto Run { get; init; }
}
