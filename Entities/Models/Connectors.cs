using System.Text.Json.Serialization;

namespace Entities.Models;

// Connectors of the Clients area: Semaphore (Ansible), Guacamole (remote access) and Uptime Kuma (monitoring), read by the API with a
// service account. These objects contain no secret, except the password of an RDP connection written for the lab
// (GuacamoleRdpConnection, masked by its ToString and never returned to the interface).

/// <summary>Projet Semaphore.</summary>
public sealed record SemaphoreProjectDto
{
    public int Id { get; init; }
    public string Name { get; init; } = "";
}

/// <summary>Survey variable of a Semaphore template: parameter entered at launch.</summary>
public sealed record SemaphoreSurveyVar
{
    public string Name { get; init; } = "";
    public string Title { get; init; } = "";
    public string? Description { get; init; }

    /// <summary>Semaphore type: "" (text), "int", "secret", "enum".</summary>
    public string Type { get; init; } = "";

    public bool Required { get; init; }

    /// <summary>Value offered by default ("default_value", Semaphore 2.10 and later), if the template gives one.</summary>
    public string? DefaultValue { get; init; }

    /// <summary>Possible choices of an "enum" variable (label and value), empty for the other types.</summary>
    public IReadOnlyList<SemaphoreSurveyValue> Values { get; init; } = [];
}

/// <summary>Choice of an "enum" survey variable: label shown and value passed.</summary>
public sealed record SemaphoreSurveyValue
{
    public string Name { get; init; } = "";
    public string Value { get; init; } = "";
}

/// <summary>Semaphore template (playbook that can be launched).</summary>
public sealed record SemaphoreTemplateDto
{
    public int Id { get; init; }
    public int ProjectId { get; init; }
    public string Name { get; init; } = "";
    public string? Description { get; init; }
    public string? Playbook { get; init; }

    /// <summary>Tool run by the template ("ansible", "tofu", "terraform"…), null if not stated.</summary>
    public string? App { get; init; }

    /// <summary>Default environment of the template.</summary>
    public int? EnvironmentId { get; init; }

    public IReadOnlyList<SemaphoreSurveyVar> SurveyVars { get; init; } = [];
}

/// <summary>Semaphore environment: extra variables (JSON). The secrets of the environment are never read.</summary>
public sealed record SemaphoreEnvironmentDto
{
    public int Id { get; init; }
    public int ProjectId { get; init; }
    public string Name { get; init; } = "";

    /// <summary>Extra variables, as JSON (Semaphore "json" field), "{}" if empty.</summary>
    public string ExtraVarsJson { get; init; } = "{}";
}

[JsonConverter(typeof(JsonStringEnumConverter<SemaphoreTaskStatus>))]
public enum SemaphoreTaskStatus
{
    Waiting,
    Starting,
    Running,
    Success,
    Error,
    Stopping,
    Stopped,
    Unknown
}

/// <summary>Semaphore task (one run of a template).</summary>
public sealed record SemaphoreTaskDto
{
    public int Id { get; init; }
    public int ProjectId { get; init; }
    public int TemplateId { get; init; }
    public string? TemplateName { get; init; }
    public SemaphoreTaskStatus Status { get; init; } = SemaphoreTaskStatus.Unknown;

    /// <summary>OpenTofu plan done, the task waits for its confirmation (status <c>waiting_confirmation</c>, counted as pending).</summary>
    public bool AwaitsConfirmation { get; init; }
    public DateTimeOffset? Created { get; init; }
    public DateTimeOffset? Start { get; init; }
    public DateTimeOffset? End { get; init; }
    public string? Message { get; init; }

    /// <summary>Variables passed at launch (JSON), without secrets.</summary>
    public string? ExtraVarsJson { get; init; }

    /// <summary>Environment used.</summary>
    public int? EnvironmentId { get; init; }

    /// <summary>Semaphore user who launched the task (the service account, for launches by the application).</summary>
    public string? User { get; init; }

    public bool IsFinished => Status is SemaphoreTaskStatus.Success or SemaphoreTaskStatus.Error or SemaphoreTaskStatus.Stopped;
}

/// <summary>Log line of a Semaphore task.</summary>
public sealed record SemaphoreOutputLine
{
    public DateTimeOffset Time { get; init; }
    public string Output { get; init; } = "";
}

/// <summary>Connexion Guacamole (RDP, SSH, VNC…).</summary>
public sealed record GuacamoleConnectionDto
{
    public string Identifier { get; init; } = "";
    public string Name { get; init; } = "";
    public string Protocol { get; init; } = "";

    /// <summary>Parent connection group ("ROOT" at the root).</summary>
    public string? ParentIdentifier { get; init; }

    /// <summary>Name of the parent group, if known.</summary>
    public string? GroupName { get; init; }

    public int ActiveConnections { get; init; }
}

/// <summary>Guacamole connection and its link to open it in the browser (Integrations page, Connectors tab).</summary>
public sealed record GuacamoleConnectionLinkDto
{
    public GuacamoleConnectionDto Connection { get; init; } = new();

    /// <summary>"{base}/#/client/{encoded id}": the person signs in there with their own Guacamole account.</summary>
    public string? Url { get; init; }
}

/// <summary>Guacamole connection group (the root "ROOT" is not one of them).</summary>
public sealed record GuacamoleGroupDto
{
    public string Identifier { get; init; } = "";
    public string Name { get; init; } = "";

    /// <summary>Parent group ("ROOT" at the root).</summary>
    public string? ParentIdentifier { get; init; }

    /// <summary>Readable path from the root ("Clients › Example").</summary>
    public string Path { get; init; } = "";
}

/// <summary>
///     RDP connection that the application writes in Guacamole (lab: one per VM, in the configured group). Only object of this file that
///     carries a secret, the connection password: never shown (<see cref="ToString" /> masks it), never returned to the interface.
/// </summary>
public sealed record GuacamoleRdpConnection
{
    /// <summary>Identifier of the connection to update; null: connection to create.</summary>
    public string? Identifier { get; init; }

    public string Name { get; init; } = "";

    /// <summary>Connection group that holds it.</summary>
    public string ParentIdentifier { get; init; } = "";

    public string Hostname { get; init; } = "";
    public int Port { get; init; } = 3389;
    public string Username { get; init; } = "";
    public string Password { get; init; } = "";

    /// <summary>RDP security negotiation ("nla", "any", "tls"…), Guacamole "security" parameter.</summary>
    public string Security { get; init; } = "nla";

    /// <summary>RDP server certificate accepted without verification ("ignore-cert" parameter): lab VMs have a self-signed certificate.</summary>
    public bool IgnoreCert { get; init; } = true;

    /// <summary>Never the password in a log or a message.</summary>
    public override string ToString() =>
        $"{nameof(GuacamoleRdpConnection)} {{ Identifier = {Identifier ?? "(nouvelle)"}, Name = {Name}, ParentIdentifier = {ParentIdentifier}, Hostname = {Hostname}, " +
        $"Port = {Port}, Username = {Username}, Password = {(Password.Length == 0 ? "(vide)" : "***")}, Security = {Security}, IgnoreCert = {IgnoreCert} }}";
}

/// <summary>Uptime Kuma status (API values: 0 down, 1 up, 2 pending, 3 maintenance).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<UptimeStatus>))]
public enum UptimeStatus
{
    Unknown = -1,
    Down = 0,
    Up = 1,
    Pending = 2,
    Maintenance = 3
}

/// <summary>Uptime Kuma probe (read on a status page).</summary>
public sealed record UptimeMonitorDto
{
    public int Id { get; init; }
    public string Name { get; init; } = "";

    /// <summary>Group of the status page (often the client).</summary>
    public string? GroupName { get; init; }

    public UptimeStatus Status { get; init; } = UptimeStatus.Unknown;

    /// <summary>Availability over 24 h (0..1), if published.</summary>
    public double? Uptime24h { get; init; }

    /// <summary>Availability over 30 days (0..1) when the source gives it (Gatus); Uptime Kuma gives it through its badge.</summary>
    public double? Uptime30d { get; init; }

    public int? PingMs { get; init; }
    public DateTimeOffset? LastCheck { get; init; }

    /// <summary>Message of the last heartbeat ("200 - OK", "timeout"…).</summary>
    public string? Message { get; init; }

    /// <summary>Tags published by the status page ("Show Tags" option): name and value.</summary>
    public IReadOnlyList<UptimeTagDto> Tags { get; init; } = [];

    /// <summary>Days before the TLS certificate expires ("Show Certificate Expiry" option, HTTPS probes).</summary>
    public int? CertExpiryDays { get; init; }

    /// <summary>Certificate considered valid by Uptime Kuma (same option).</summary>
    public bool? CertValid { get; init; }

    /// <summary>Monitored address, if the status page publishes it.</summary>
    public string? Url { get; init; }

    /// <summary>Last failed heartbeat among those the status page publishes (the last 100 at most).</summary>
    public DateTimeOffset? LastDownAt { get; init; }

    /// <summary>Start of the current outage, from the published heartbeats (null: not down).</summary>
    public DateTimeOffset? DownSince { get; init; }
}

/// <summary>Tag of an Uptime Kuma probe ("client" = "acme").</summary>
public sealed record UptimeTagDto(string Name, string? Value);
