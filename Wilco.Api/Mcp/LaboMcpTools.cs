using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Mcp;

/// <summary>
///     Tools of the lab MCP server (Claude Code, personal token): my templates, my environments, create some, follow them, start them,
///     stop them, delete one. Everything goes through <see cref="ILaboService" /> (quotas, safeguards, arming, audit, VM names); only
///     the caller's environments are visible and modifiable, even for a lab admin. Nothing else is exposed.
/// </summary>
[McpServerToolType]
[Microsoft.AspNetCore.Authorization.Authorize(Roles = Entities.Constants.UserRoles.UseLabo)]
internal sealed class LaboMcpTools(
    ILaboService labo,
    ICurrentUserAccessor users,
    IAccessContext access,
    ISettingsService settings,
    IJobRunner jobs,
    IAuditService audit,
    TimeProvider time,
    ILogger<LaboMcpTools> logger)
{
    private const string EnvironmentHelp = "Environment id or name (see list_environments).";

    [McpServerTool(Name = "list_templates", Title = "List lab templates", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("List what I can create in the lab: templates (kind 'vm': one VM, size S/M/L allowed) and models (kind 'environment': " +
                 "several VMs), the S/M/L sizes, default and maximum lifetime in days, and my quota.")]
    public Task<McpLaboCatalog> ListTemplatesAsync(CancellationToken ct) =>
        RunAsync(async () => LaboMcpRules.Catalog(await AccueilAsync(ct)));

    [McpServerTool(Name = "list_environments", Title = "List my lab environments", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("List my lab environments: state, expiry, VMs with IP address and the SSH or RDP command to connect.")]
    public Task<IReadOnlyList<McpLaboEnvironment>> ListEnvironmentsAsync(CancellationToken ct) =>
        RunAsync<IReadOnlyList<McpLaboEnvironment>>(async () => [.. (await AccueilAsync(ct)).Environments.Select(e => LaboMcpRules.View(e))]);

    [McpServerTool(Name = "get_environment", Title = "Get a lab environment", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("State of one of my lab environments: VMs, IP addresses, connection commands, last error.")]
    public Task<McpLaboEnvironment> GetEnvironmentAsync([Description(EnvironmentHelp)] [Required] [MaxLength(64)] string environment,
        CancellationToken ct) =>
        RunAsync(async () => LaboMcpRules.View(await labo.GetEnvironmentAsync((await MineAsync(environment, ct)).Id, User, Access, ct)));

    [McpServerTool(Name = "create_environment", Title = "Create a lab environment", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create a lab environment from a template or model (list_templates); waits until ready if possible, then gives IPs and SSH/RDP commands, else call get_environment.")]
    public Task<McpLaboEnvironment> CreateEnvironmentAsync(
        [Description("Template or model name, model id or template VM id, from list_templates.")] [Required] [MaxLength(128)] string template,
        [Description("Size of a single VM: S, M or L. Omit for the template's own size. Ignored for a model.")] [AllowedValues("S", "M", "L")]
        string? size = null,
        [Description("Environment name: 2 to 31 letters, digits or '-', starting with a letter or digit; stored in lowercase. Omit to get one.")]
        [RegularExpression(LaboMcpRules.NamePattern)]
        string? name = null,
        [Description(LaboMcpRules.DaysHelp)] int? days = null,
        CancellationToken ct = default) =>
        RunAsync(async () =>
        {
            var accueil = await AccueilAsync(ct);
            var choice = LaboMcpRules.Choose(accueil.Models, accueil.Templates, template)
                         ?? throw new McpException(F(Messages.Error_Mcp_TemplateUnknown, template));
            var labSize = LaboMcpRules.Size(size) ?? throw new McpException(Messages.Error_Mcp_Size);
            if (LaboMcpRules.DaysError(days, accueil.Settings, accueil.Quota) is { } daysError)
                throw new McpException(daysError);
            var request = new LaboCreateRequest
            {
                ModelId = choice.ModelId,
                TemplateVmId = choice.TemplateVmId,
                Size = choice.TemplateVmId is null ? LaboSize.Template : labSize,
                Name = LaboMcpRules.Name(name) ?? LaboRules.SuggestName(choice.Name, accueil.Environments.Select(e => e.Name)),
                Days = LaboMcpRules.Days(days, accueil.Settings, accueil.Quota)
            };
            var created = await labo.CreateAsync(request, User, Access, ct);
            await WaitAsync(created.JobId, ct);
            var env = await labo.GetEnvironmentAsync(created.Id, User, Access, ct);
            return LaboMcpRules.View(env, env.State == LaboState.Creating ? Messages.Mcp_Note_Creating : null);
        });

    [McpServerTool(Name = "start_environment", Title = "Start a lab environment", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Start the VMs of one of my lab environments.")]
    public Task<McpLaboEnvironment> StartEnvironmentAsync([Description(EnvironmentHelp)] [Required] [MaxLength(64)] string environment,
        CancellationToken ct) =>
        PowerAsync(environment, LaboPowerAction.Start, ct);

    [McpServerTool(Name = "stop_environment", Title = "Stop a lab environment", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Shut down (cleanly) the VMs of one of my lab environments.")]
    public Task<McpLaboEnvironment> StopEnvironmentAsync([Description(EnvironmentHelp)] [Required] [MaxLength(64)] string environment,
        CancellationToken ct) =>
        PowerAsync(environment, LaboPowerAction.Shutdown, ct);

    [McpServerTool(Name = "extend_environment", Title = "Extend a lab environment", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Extend one of my lab environments like 'Extend' on its page: by the lab's extension length, from its current expiry, " +
                 "within the self-service extensions left (otherwise the answer says: ask an admin).")]
    public Task<McpLaboEnvironment> ExtendEnvironmentAsync([Description(EnvironmentHelp)] [Required] [MaxLength(64)] string environment,
        CancellationToken ct) =>
        RunAsync(async () => LaboMcpRules.View(await labo.ExtendAsync((await MineAsync(environment, ct)).Id, null, User, Access, ct, selfService: true)));

    [McpServerTool(Name = "delete_environment", Title = "Delete a lab environment", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete one of my lab environments and its VMs. Cannot be undone: ask the user to type the environment name, and pass it as confirmName.")]
    public Task<McpLaboEnvironment> DeleteEnvironmentAsync([Description(EnvironmentHelp)] [Required] [MaxLength(64)] string environment,
        CancellationToken ct,
        [Description("The environment name, typed by the user to confirm (never filled in by you).")] [MaxLength(64)] string? confirmName = null) =>
        RunAsync(async () =>
        {
            // Name to retype: the confirmation is no longer left to the AI alone.
            var mine = await MineAsync(environment, ct);
            if (!LaboMcpRules.Confirms(mine, confirmName))
                throw McpCalls.NotConfirmed(Messages.Error_Mcp_DeleteNotConfirmed);
            return LaboMcpRules.View(await labo.DeleteAsync(mine.Id, User, Access, ct));
        });

    private AppUser User => users.Current;

    private EffectiveAccessDto Access => access.Current ?? throw new McpException(Messages.Error_Access_Unavailable);

    /// <summary>Start or stop launched: the state returned is the previous one (the VM takes a moment); the note says to follow it.</summary>
    private Task<McpLaboEnvironment> PowerAsync(string environment, LaboPowerAction action, CancellationToken ct) =>
        RunAsync(async () =>
        {
            var mine = await MineAsync(environment, ct);
            if (LaboMcpRules.AlreadyInState(mine, action))
                return LaboMcpRules.View(mine, action == LaboPowerAction.Start ? Messages.Mcp_Note_AlreadyRunning : Messages.Mcp_Note_AlreadyStopped);

            var env = await labo.PowerAsync(mine.Id, action, User, Access, ct);
            return LaboMcpRules.View(env, env.Notice is { Length: > 0 } notice ? $"{notice} {Messages.Mcp_Note_Power}" : Messages.Mcp_Note_Power);
        });

    private async Task<AccueilLaboDto> AccueilAsync(CancellationToken ct)
    {
        var accueil = await labo.GetAccueilAsync(User, Access, ct);
        return accueil.Configured ? accueil : throw new McpException(Messages.Error_Mcp_NotConfigured);
    }

    /// <summary>My environment (identifier or name). Another person's one is refused, and the refusal audited, even for a lab admin.</summary>
    private async Task<LaboEnvironmentDto> MineAsync(string environment, CancellationToken ct)
    {
        var mine = (await AccueilAsync(ct)).Environments;
        if (LaboMcpRules.Find(mine, environment) is { } found && LaboMcpRules.IsMine(found, User.Id))
            return found;

        var other = false;
        try
        {
            other = !LaboMcpRules.IsMine(await labo.GetEnvironmentAsync(environment.Trim(), User, Access, ct), User.Id);
        }
        catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status403Forbidden)
        {
            other = true;
        }
        catch (ApiException)
        {
            // Unknown: nothing to reveal.
        }

        if (!other)
            throw new McpException(F(Messages.Error_Mcp_EnvironmentUnknown, environment));
        await audit.LogAsync(User, AuditActions.AccessDenied, AuditEntityTypes.LaboEnvironment, environment.Trim(),
            new AuditContext { Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_McpLaboOtherEnvironment)) });
        throw new McpException(Messages.Error_Mcp_NotMine);
    }

    /// <summary>Waits for the end of the job (creation) within the configured limit; beyond it, Claude follows the state with get_environment.</summary>
    private async Task WaitAsync(string? jobId, CancellationToken ct)
    {
        if (jobId is null)
            return;
        await McpWait.UntilDoneAsync(() => Task.FromResult(jobs.Get(jobId) is { State: JobState.Pending or JobState.Running }), time,
            TimeSpan.FromSeconds(settings.GetInteger(ApiTokenSettings.McpWaitSeconds)),
            TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(ApiTokenSettings.McpPollSeconds))), ct);
    }

    /// <summary>Server open, and errors made readable: the API message as is, an unexpected error logged without detail.</summary>
    private async Task<T> RunAsync<T>(Func<Task<T>> action)
    {
        if (!settings.GetBoolean(ApiTokenSettings.McpEnabled))
            throw new McpException(Messages.Error_Mcp_Disabled);
        try
        {
            return await action();
        }
        catch (ApiException ex)
        {
            throw new McpException(ex.Message, ex);
        }
        catch (Exception ex) when (ex is not (McpException or OperationCanceledException))
        {
            logger.LogError(ex, "Serveur MCP du labo : erreur inattendue");
            throw new McpException(Messages.Error_Mcp_Unexpected, ex);
        }
    }
}
