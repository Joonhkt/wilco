namespace Entities.Models;

// Responses of the lab MCP server tools (Claude Code): English names, read by the model; never a password.

/// <summary>What I can create: models (combos) and templates (single VM), sizes, lifetime, quota.</summary>
public sealed record McpLaboCatalog(
    IReadOnlyList<McpLaboTemplate> Templates,
    IReadOnlyList<McpLaboSize> Sizes,
    int DefaultDays,
    int MaxDays,
    McpLaboQuota Quota);

/// <summary>A model ("environment", several VMs) or a template ("vm", one VM, size S/M/L possible).</summary>
public sealed record McpLaboTemplate(string Name, string Kind, string Description, string Os, int Vms, long MemoryMb, long? ModelId = null);

public sealed record McpLaboSize(string Size, int Cores, long MemoryMb);

public sealed record McpLaboQuota(int UsedEnvironments, int MaxEnvironments, long UsedMemoryMb, long MaxMemoryMb);

/// <summary>One of my environments: state, VMs, address and connection command.</summary>
public sealed record McpLaboEnvironment(
    string Id,
    string Name,
    string State,
    string Template,
    DateTimeOffset ExpiresAt,
    IReadOnlyList<McpLaboVm> Vms,
    string? Error,
    string? Note);

/// <summary>A VM: "connect" is the SSH (Linux) or RDP (Windows) command, null until the address is known.</summary>
public sealed record McpLaboVm(string Name, string Role, string Status, string Os, string? Ip, string? Connect);
