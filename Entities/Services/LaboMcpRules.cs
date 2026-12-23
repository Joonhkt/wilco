using Entities.Models;

namespace Entities.Services;

/// <summary>Content chosen for a creation: a model, or a single VM from a template.</summary>
public sealed record LaboMcpChoice(long ModelId, int? TemplateVmId, string Name);

/// <summary>
///     MCP server of the lab: translation between what Claude sends (names, "S/M/L") and the lab, and view of my environments (state,
///     addresses, connection command). Pure core, tested.
/// </summary>
public static class LaboMcpRules
{
    public const string KindEnvironment = "environment";
    public const string KindVm = "vm";

    /// <summary>Name accepted by the tool: as on the screen, uppercase allowed then turned into lowercase.</summary>
    public const string NamePattern = "^[A-Za-z0-9][A-Za-z0-9-]{1,30}$";

    /// <summary>Bound of "days" told to the schema: the real one, maxDays of list_templates, checked again by <see cref="DaysError" />.</summary>
    public const string DaysHelp = "Lifetime in days, from 1 to maxDays of list_templates (the real limit of my profile); more is refused. Omit for maxDays.";

    /// <summary>Name of the environment as the screen passes it: spaces removed, lowercase; null if missing (a name is suggested).</summary>
    public static string? Name(string? name) => string.IsNullOrWhiteSpace(name) ? null : LaboRules.NormalizeName(name);

    /// <summary>Message if the requested duration is outside 1..maxDays (the real bound, not that of the schema), otherwise null.</summary>
    public static string? DaysError(int? requested, LaboSettingsDto settings, LaboQuotaDto quota) =>
        requested is { } days ? LaboLifetime.CheckInitialDays(settings, quota, days) : null;

    /// <summary>Starting VMs that are all running (or powering off VMs that are all stopped): nothing to do, the tool says so.</summary>
    public static bool AlreadyInState(LaboEnvironmentDto environment, LaboPowerAction action)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var wanted = action == LaboPowerAction.Start ? "running" : action is LaboPowerAction.Shutdown or LaboPowerAction.Stop ? "stopped" : null;
        return wanted is not null && environment.Vms.Count > 0 && environment.Vms.All(v => string.Equals(v.Status, wanted, StringComparison.Ordinal));
    }

    /// <summary>Model or template designated by its name (case ignored) or its template number; a model comes before a template.</summary>
    public static LaboMcpChoice? Choose(IReadOnlyList<LaboModelDto> models, IReadOnlyList<LaboTemplateDto> templates, string? wanted)
    {
        ArgumentNullException.ThrowIfNull(models);
        ArgumentNullException.ThrowIfNull(templates);
        var name = wanted?.Trim();
        if (string.IsNullOrEmpty(name))
            return null;
        // The model number first, then the name: on equal names (old duplicates) the oldest one, never at random.
        var model = long.TryParse(name, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) ? models.FirstOrDefault(m => m.Id == id) : null;
        model ??= models.Where(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)).OrderBy(m => m.Id).FirstOrDefault();
        if (model is not null)
            return new LaboMcpChoice(model.Id, null, model.Name);
        var template = templates.Where(t => t.Present).FirstOrDefault(t =>
            string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase) || t.VmId.ToString(System.Globalization.CultureInfo.InvariantCulture) == name);
        return template is null ? null : new LaboMcpChoice(0, template.VmId, template.Name);
    }

    /// <summary>Size "S", "M", "L" (case ignored); empty: that of the template; null if unknown.</summary>
    public static LaboSize? Size(string? size) => size?.Trim().ToUpperInvariant() switch
    {
        null or "" => LaboSize.Template,
        "S" => LaboSize.Small,
        "M" => LaboSize.Medium,
        "L" => LaboSize.Large,
        _ => null
    };

    /// <summary>Lifetime: the requested one, otherwise the allowed initial duration (<see cref="LaboLifetime.MaxInitialDays" />, like the screen).</summary>
    public static int Days(int? requested, LaboSettingsDto settings, LaboQuotaDto quota) => requested ?? LaboLifetime.MaxInitialDays(settings, quota);

    /// <summary>My environment designated by its identifier or its name (case ignored), otherwise null.</summary>
    public static LaboEnvironmentDto? Find(IReadOnlyList<LaboEnvironmentDto> mine, string? wanted)
    {
        ArgumentNullException.ThrowIfNull(mine);
        var key = wanted?.Trim();
        return string.IsNullOrEmpty(key)
            ? null
            : mine.FirstOrDefault(e => e.Id == key) ?? mine.FirstOrDefault(e => string.Equals(e.Name, key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Confirmed deletion: the name of the environment copied, any case (<see cref="ConfirmNameRules" />).</summary>
    public static bool Confirms(LaboEnvironmentDto environment, string? typed) => environment is not null && ConfirmNameRules.Matches(typed, environment.Name);

    /// <summary>Does the environment belong to this person? (A lab admin sees those of others: the MCP server only manages their own.)</summary>
    public static bool IsMine(LaboEnvironmentDto environment, string userId) =>
        environment is not null && string.Equals(environment.OwnerId, userId, StringComparison.Ordinal);

    /// <summary>Connection command: SSH for a Linux VM (cloud-init account), RDP (mstsc) for Windows; null without an address.</summary>
    public static string? Connect(LaboVmDto vm)
    {
        ArgumentNullException.ThrowIfNull(vm);
        if (string.IsNullOrWhiteSpace(vm.Ip))
            return null;
        return vm.SshUser is { Length: > 0 } user ? LaboRules.SshCommand(user, vm.Ip) : $"mstsc /v:{vm.Ip}";
    }

    public static McpLaboEnvironment View(LaboEnvironmentDto environment, string? note = null)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return new McpLaboEnvironment(environment.Id, environment.Name, State(environment.State), environment.ModelName, environment.ExpiresAt,
            [.. environment.Vms.Select(v => new McpLaboVm(v.Name, v.Role, v.Status, v.SshUser is null ? "windows" : "linux", v.Ip, Connect(v)))],
            environment.LastError, note ?? environment.Notice);
    }

    public static McpLaboCatalog Catalog(AccueilLaboDto accueil)
    {
        ArgumentNullException.ThrowIfNull(accueil);
        var templates = accueil.Models
            .Select(m => new McpLaboTemplate(m.Name, KindEnvironment, m.Description, "mixed", m.Vms.Count, m.MemoryMb, m.Id))
            .Concat(accueil.Templates.Where(t => t.Present)
                .Select(t => new McpLaboTemplate(t.Name, KindVm, "", LaboRules.IsLinux(t.OsType) ? "linux" : "windows", 1, t.MemoryMb)))
            .ToList();
        var quota = accueil.Quota;
        // Longest duration at creation: that of the lab capped by the profile (beyond it, create_environment is refused), not the profile alone.
        var maxDays = LaboLifetime.MaxInitialDays(accueil.Settings, quota);
        return new McpLaboCatalog(templates, [.. accueil.Sizes.Select(s => new McpLaboSize(s.Label, s.Cores, s.MemoryMb))],
            Days(null, accueil.Settings, quota), maxDays,
            new McpLaboQuota(accueil.UsedEnvironments, quota.MaxEnvironments, accueil.UsedMemoryMb, quota.MaxMemoryMb));
    }

    /// <summary>State read by the model: creating, ready, failed, expired, deleting.</summary>
    public static string State(LaboState state) => state.ToString().ToLowerInvariant();
}
