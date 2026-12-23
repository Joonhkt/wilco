using Entities.Services;

namespace Entities.Models;

/// <summary>Where what the template installs comes from.</summary>
public enum AppSourceKind
{
    /// <summary>A command line run in the working directory (git clone, curl -o).</summary>
    Command,

    /// <summary>A file downloaded by the VM (https), checked against its SHA-256 when given.</summary>
    Url,

    /// <summary>A file uploaded once to {app}, fetched by the VM through a single-use link, always checked against its SHA-256.</summary>
    ServerFile
}

/// <summary>Where a template can be run.</summary>
public enum AppTemplateWhere
{
    /// <summary>Only on a VM of a Lab environment.</summary>
    Labo,

    /// <summary>Lab and test datacenters.</summary>
    Test,

    /// <summary>Everywhere (a production datacenter is still armed).</summary>
    All
}

/// <summary>What the installation window says about the templates open to the person but excluded by their "Where".</summary>
public enum AppElsewhere
{
    /// <summary>All are reserved for the VMs of Lab environments.</summary>
    Labo,

    /// <summary>All are reserved for the Lab and test datacenters.</summary>
    Test,

    /// <summary>Both cases.</summary>
    Both
}

/// <summary>Type of a parameter: its value is validated by this type, then always inserted between single quotes.</summary>
public enum AppParameterType
{
    Version,
    Port,
    Domain,
    Integer,
    Choice,
    Text,

    /// <summary>Value entered by the template's author, encrypted, never read back or shown to the person running it.</summary>
    Secret
}

/// <summary>A parameter of a template: name used in the lines (<c>{{nom}}</c>), type, default and bounds.</summary>
public sealed record AppTemplateParameter
{
    public string Name { get; init; } = "";
    public AppParameterType Type { get; init; } = AppParameterType.Version;
    public string? Default { get; init; }
    public long? Min { get; init; }
    public long? Max { get; init; }
    public IReadOnlyList<string> Choices { get; init; } = [];

    /// <summary>Author's expression for an <see cref="AppParameterType.Text" /> parameter (anchored when checked).</summary>
    public string? Pattern { get; init; }
}

/// <summary>Application template, as seen by whoever manages templates: everything except the secrets (only their name, "set").</summary>
public sealed record AppTemplateDto
{
    public long Id { get; init; }
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public AppSourceKind Source { get; init; }
    public string SourceCommand { get; init; } = "";
    public string Url { get; init; } = "";
    public string? Sha256 { get; init; }
    public string? FileName { get; init; }
    public long? FileSize { get; init; }
    public string InstallCommand { get; init; } = "";
    public IReadOnlyList<AppTemplateParameter> Parameters { get; init; } = [];

    /// <summary>Secret parameters that have a saved value (never the value).</summary>
    public IReadOnlyList<string> SecretsSet { get; init; } = [];

    public bool Everyone { get; init; }
    public IReadOnlyList<string> Groups { get; init; } = [];
    public IReadOnlyList<string> Users { get; init; } = [];
    public AppTemplateWhere Where { get; init; }
    public int Revision { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
    public string UpdatedBy { get; init; } = "";
}

/// <summary>Saving of a template (new or edited). <see cref="Secrets" />: new values only, a missing secret keeps its own.</summary>
public sealed record AppTemplateSaveRequest
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public AppSourceKind Source { get; init; }
    public string SourceCommand { get; init; } = "";
    public string Url { get; init; } = "";
    public string? Sha256 { get; init; }
    public string InstallCommand { get; init; } = "";
    public IReadOnlyList<AppTemplateParameter> Parameters { get; init; } = [];
    public IReadOnlyDictionary<string, string>? Secrets { get; init; }
    public bool Everyone { get; init; }
    public IReadOnlyList<string> Groups { get; init; } = [];
    public IReadOnlyList<string> Users { get; init; } = [];
    public AppTemplateWhere Where { get; init; } = AppTemplateWhere.Labo;

    /// <summary>
    ///     <see cref="AppTemplateDto.Revision" /> of the template as it was read; if it has changed since, saving is refused (409);
    ///     null: no check.
    /// </summary>
    public int? ExpectedRevision { get; init; }

    public override string ToString() => $"{nameof(AppTemplateSaveRequest)} {{ Key = {Key}, Name = {Name}, Source = {Source} }}";
}

/// <summary>Template as seen by whoever runs it: neither its lines, nor its file, nor any secret.</summary>
public sealed record AppTemplateLaunchDto
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public AppSourceKind Source { get; init; }

    /// <summary>File checked against a SHA-256 (file on the server, or URL with a hash).</summary>
    public bool Verified { get; init; }

    /// <summary>Parameters to fill in (secrets are excluded: supplied by {app}).</summary>
    public IReadOnlyList<AppTemplateParameter> Parameters { get; init; } = [];

    public IReadOnlyList<string> Secrets { get; init; } = [];
    public AppTemplateWhere Where { get; init; }
    public int Revision { get; init; }
}

/// <summary>Last installation of a template on a VM.</summary>
public sealed record AppInstallLastDto
{
    public string Template { get; init; } = "";
    public string Version { get; init; } = "";
    public DateTimeOffset At { get; init; }
    public string? JobId { get; init; }
    public bool Success { get; init; }
}

/// <summary>What the "Install an app" window reads for a VM: templates that can be run here, last installations.</summary>
public sealed record AppInstallChoicesDto
{
    public IReadOnlyList<AppTemplateLaunchDto> Templates { get; init; } = [];

    /// <summary>Templates open to the person but reserved for other VMs ("Where": Lab environments, test datacenters).</summary>
    public int ElsewhereOnly { get; init; }

    /// <summary>Among <see cref="ElsewhereOnly" />, those whose "Where" is "Lab environments" (the others are reserved for the Lab and test datacenters).</summary>
    public int ElsewhereLaboOnly { get; init; }

    public IReadOnlyList<AppInstallLastDto> Last { get; init; } = [];

    /// <summary>
    ///     True under "Production arming by passkey" on a datacenter armed by passkey: the installation is prepared (plan), its passkey
    ///     signs the exact commands, then the job runs them as is.
    /// </summary>
    public bool SignedPlan { get; init; }

    /// <summary>
    ///     True on a test datacenter under "Production arming by passkey": no free-form command is possible there, the installation is refused
    ///     in advance.
    /// </summary>
    public bool PasskeyBlocked { get; init; }
}

/// <summary>
///     Plan of an installation under passkey: each step and its exact command (secrets and link masked), what the passkey signs (the tool's
///     action, the hash of each command, the VM, one operation), its end. The job runs these commands, nothing is rendered again.
/// </summary>
public sealed record AppInstallPlanDto
{
    public string PlanId { get; init; } = "";
    public IReadOnlyList<AppInstallPlanStepDto> Steps { get; init; } = [];
    public IReadOnlyList<string> Gestures { get; init; } = [];
    public IReadOnlyList<string> Targets { get; init; } = [];
    public int Count { get; init; }
    public DateTimeOffset ExpiresAt { get; init; }

    /// <summary>Scope to be signed by the passkey (arming window).</summary>
    public PasskeyPlan ToPasskeyPlan() => new(Gestures, Targets, Count);
}

/// <summary>A step of the plan: its name, its command as it will be run, secrets and link masked.</summary>
public sealed record AppInstallPlanStepDto
{
    public string Name { get; init; } = "";
    public string Command { get; init; } = "";
}

/// <summary>Run of a template on a VM: its key and the parameter values (defaults otherwise).</summary>
public sealed record AppInstallRequest
{
    public string DatacenterId { get; init; } = "";
    public int VmId { get; init; }
    public string Template { get; init; } = "";
    public IReadOnlyDictionary<string, string>? Parameters { get; init; }

    /// <summary>Plan prepared then signed by passkey (<see cref="AppInstallPlanDto.PlanId" />); required under "Production arming by passkey".</summary>
    public string? PlanId { get; init; }
}
