using System.ComponentModel.DataAnnotations;

namespace Entities.Models;

/// <summary>Single command in a Docker container (MCP run_docker_command).</summary>
public sealed record DockerExecRequest
{
    [Required]
    [MaxLength(128)]
    public string Container { get; init; } = "";

    [Required]
    public string Command { get; init; } = "";
}

/// <summary>Last log lines of a Docker container (MCP docker_logs); null: the "log lines" setting.</summary>
public sealed record DockerLogsRequest
{
    [Required]
    [MaxLength(128)]
    public string Container { get; init; } = "";

    public int? Lines { get; init; }
}
