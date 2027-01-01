using System.Net;
using Entities.Models;
using Entities.Localization;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Connecteur.Proxmox;

/// <summary>
///     Errors returned by the Proxmox transport (error response, transport failure, unreadable response), as
///     <see cref="ProxmoxTransportException" /> that the core translates. The details never carry the token or the authorization header.
/// </summary>
internal static class ProxmoxErrors
{
    /// <summary>Message written in the current language, rewritten in another if needed (<see cref="ProxmoxTransportException.Text" />: background
    /// Health).</summary>
    public static ProxmoxTransportException Error(ProxmoxConnection connection, string code, LocalText message, int statusCode, int? proxmoxStatus,
        string? details) =>
        new(code, message.ToString(), statusCode, proxmoxStatus, details, connection.DatacenterName) { Text = message };

    public static ProxmoxTransportException TlsError(ProxmoxConnection connection, LocalText message, string? details) =>
        new(ApiErrorCodes.ProxmoxUnreachable, message.ToString(), 503, null, details, connection.DatacenterName) { Text = message, Tls = true };

    /// <summary>Nothing left: see <see cref="ProxmoxConnection.LacksSecret" />.</summary>
    public static ProxmoxTransportException NoSecret(ProxmoxConnection connection) =>
        Error(connection, ApiErrorCodes.ProxmoxAuthFailed, LocalText.Format(() => Messages.Error_Proxmox_NoSecret, connection.DatacenterName), 502, null, null);

    /// <summary>Error returned after the last attempt; with several URLs, the details say what each one gave.</summary>
    public static ProxmoxTransportException FromFailures(ProxmoxConnection connection, IReadOnlyList<TransportFailure> failures)
    {
        var last = failures[^1];
        var details = failures.Count == 1
            ? last.Kind == TransportFailureKind.Timeout ? last.Exception.Message : Describe(last.Exception)
            : string.Join("\n", failures.Select(f => $"{f.Url} : {f.Reason}\n{Describe(f.Exception)}"));
        return last.Kind switch
        {
            TransportFailureKind.Timeout => Error(connection, ApiErrorCodes.ProxmoxUnreachable,
                LocalText.Format(() => Messages.Error_Proxmox_Timeout, connection.DatacenterName), 504, null, details),
            TransportFailureKind.Tls => TlsError(connection,
                LocalText.Format(() => connection.TlsCaCertificate is null ? Messages.Error_Proxmox_Tls : Messages.PointsEntree_Error_TlsCa,
                    connection.DatacenterName), details),
            _ => Error(connection, ApiErrorCodes.ProxmoxUnreachable,
                LocalText.Format(() => Messages.Error_Proxmox_Unreachable, connection.DatacenterName), 503, null, details)
        };
    }

    public static ProxmoxTransportException FromErrorResponse(ProxmoxConnection connection, HttpResponseMessage response, string body)
    {
        var status = (int)response.StatusCode;
        var reason = ProxmoxErrorParser.Message(response.ReasonPhrase, body);

        return response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => Error(connection, ApiErrorCodes.ProxmoxAuthFailed,
                LocalText.Format(() => Messages.Error_Proxmox_AuthFailed, connection.DatacenterName), 502, status, reason),
            HttpStatusCode.Forbidden => Error(connection, ApiErrorCodes.ProxmoxAuthFailed,
                LocalText.Format(() => Messages.Error_Proxmox_Forbidden, connection.DatacenterName, reason), 502, status, reason),
            _ => Error(connection, ApiErrorCodes.ProxmoxError,
                LocalText.Format(() => Messages.Error_Proxmox_Error, connection.DatacenterName, reason), 502, status,
                ProxmoxBody(body))
        };
    }

    public static string Describe(Exception ex)
    {
        var parts = new List<string>();
        for (var current = ex; current is not null; current = current.InnerException)
            parts.Add($"{current.GetType().Name}: {current.Message}");
        return string.Join("\n", parts);
    }

    /// <summary>
    ///     Body of an error response returned in the technical detail only if it has the shape of a Proxmox response (JSON object with
    ///     "data", "errors" or "message"); otherwise its size only ("Test" towards an internal service would otherwise return
    ///     4,000 characters of it).
    /// </summary>
    public static string? ProxmoxBody(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return null;
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                && (document.RootElement.TryGetProperty("data", out _) || document.RootElement.TryGetProperty("errors", out _)
                                                                     || document.RootElement.TryGetProperty("message", out _)))
                return Truncate(ErrorText.Clean(body));
        }
        catch (System.Text.Json.JsonException)
        {
        }

        return $"Réponse qui n'est pas celle de Proxmox ({body.Length} caractères, non montrée).";
    }

    public static string? Truncate(string? body)
    {
        const int maxLength = 4000;
        if (string.IsNullOrWhiteSpace(body))
            return null;
        return body.Length <= maxLength ? body : string.Concat(body.AsSpan(0, maxLength), "\n[…]");
    }
}
