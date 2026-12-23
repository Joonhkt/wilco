using Entities.Localization;
using Entities.Models;

namespace Wilco.Connecteur.Proxmox;

/// <summary>
///     Error of the Proxmox transport (error response, unreachable node, refused certificate, unreadable response, refused path). The core
///     translates it into an API error in a single place (<c>ProxmoxClient</c>), with the same code, message, status and details.
///     The details never carry the token or the authorization header.
/// </summary>
public sealed class ProxmoxTransportException(string code, string message, int statusCode, int? proxmoxStatus, string? details, string? context)
    : Exception(message)
{
    /// <summary>Code d'erreur stable (<see cref="ApiErrorCodes" />).</summary>
    public string Code { get; } = code;

    /// <summary>HTTP code returned by the API.</summary>
    public int StatusCode { get; } = statusCode;

    /// <summary>HTTP code returned by Proxmox (null if Proxmox was not reached).</summary>
    public int? ProxmoxStatus { get; } = proxmoxStatus;

    /// <summary>Technical details.</summary>
    public string? Details { get; } = details;

    /// <summary>Targeted datacenter.</summary>
    public string? Context { get; } = context;

    /// <summary>The message, rewritten in the language of its rendering (background Health).</summary>
    public LocalText Text { get; init; } = message;

    /// <summary>TLS certificate refused.</summary>
    public bool Tls { get; init; }

    /// <summary>Request refused before any send (dangerous path): a validation error, not a Proxmox error.</summary>
    public bool PathRefused { get; init; }

    internal static ProxmoxTransportException UnsafePath(string message) =>
        new(ApiErrorCodes.ValidationError, message, 400, null, null, null) { PathRefused = true };
}
