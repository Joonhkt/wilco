using Entities.Localization;
using Wilco.Api.Exceptions;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Proxmox;

/// <summary>Error returned by (or while reaching) the Proxmox API.</summary>
internal sealed class ProxmoxApiException(string code, string message, int statusCode, int? proxmoxStatus, string? details, string context)
    : ApiException(code, message, statusCode, details, context)
{
    /// <summary>HTTP code returned by Proxmox (null if Proxmox was not reached).</summary>
    internal int? ProxmoxStatus { get; } = proxmoxStatus;

    /// <summary>TLS certificate refused: the message is wilco's text that says so.</summary>
    internal bool Tls { get; init; }
}

/// <summary>Proxmox errors of the API: those of the core, and the translation of those of the connector (a single place).</summary>
internal static class ProxmoxApiErrors
{
    /// <summary>Message written in the current language, rewritten in another one if needed (<see cref="ApiException.Text" />: background Health).</summary>
    public static ProxmoxApiException Error(ProxmoxConnection connection, string code, LocalText message, int statusCode, int? proxmoxStatus,
        string? details) =>
        new(code, message.ToString(), statusCode, proxmoxStatus, details, connection.DatacenterName) { Text = message };

    /// <summary>Shared reading awaited beyond a call's timeout: same 504 error as a timed-out Proxmox call (callers already handle it).</summary>
    public static ProxmoxApiException Timeout(string datacenterName, string? details)
    {
        var message = LocalText.Format(() => Entities.Resources.Messages.Error_Proxmox_Timeout, datacenterName);
        return new(Entities.Models.ApiErrorCodes.ProxmoxUnreachable, message.ToString(), 504, null, details, datacenterName) { Text = message };
    }

    /// <summary>
    ///     Connector error as an API error: same code, message, statuses, details and context; a refused path remains a
    ///     validation error (<see cref="ApiException.Validation" />).
    /// </summary>
    public static ApiException From(ProxmoxTransportException error) => error.PathRefused
        ? ApiException.Validation(error.Message)
        : new ProxmoxApiException(error.Code, error.Message, error.StatusCode, error.ProxmoxStatus, error.Details, error.Context ?? "")
        {
            Text = error.Text, Tls = error.Tls
        };
}
