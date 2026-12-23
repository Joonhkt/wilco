namespace Entities.Models;

/// <summary>Command to run in a VM or a container (MCP tool run_guest_command).</summary>
public sealed record GuestCommandRequest
{
    public string? Command { get; init; }
}

/// <summary>Outcome of a command run in a VM or a container: bounded output, exit code, duration.</summary>
public sealed record GuestCommandResultDto
{
    public required string Target { get; init; }
    public int? ExitCode { get; init; }
    public bool TimedOut { get; init; }
    public string Output { get; init; } = "";
    public bool Truncated { get; init; }
    public double Seconds { get; init; }
}

/// <summary>Limits of a free command read by the "Run a command" window (settings, the API applies them again).</summary>
public sealed record GuestCommandLimitsDto
{
    public int MaxCommandBytes { get; init; }
    public int MaxSeconds { get; init; }
    public int MaxOutputBytes { get; init; }

    /// <summary>"Production arming by passkey" setting on: on a test datacenter, no free command is possible.</summary>
    public bool ProductionPasskey { get; init; }
}
