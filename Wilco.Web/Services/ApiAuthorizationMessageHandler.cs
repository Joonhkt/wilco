using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Wilco.Services.Auth;

namespace Wilco.Services;

/// <summary>
///     "View as" of a call in progress: set by <see cref="ProxmoxApiClient" /> just before the call, read by
///     <see cref="ApiAuthorizationMessageHandler" /> in the same execution flow; two simultaneous calls each keep their own.
/// </summary>
internal static class ViewAsFlow
{
    private static readonly AsyncLocal<string?> _Target = new();

    public static string? Target
    {
        get => _Target.Value;
        set => _Target.Value = value;
    }
}

/// <summary>Signature of the order of a call in progress (<see cref="ModuleOrderSigner" />), as <see cref="ViewAsFlow" />.</summary>
internal static class ModuleProofFlow
{
    private static readonly AsyncLocal<ModuleProofDto?> _Proof = new();

    public static ModuleProofDto? Proof
    {
        get => _Proof.Value;
        set => _Proof.Value = value;
    }
}

/// <summary>
///     Injects the session Bearer token, the "view as" header of the call (<see cref="ViewAsFlow" />) and forwards the browser IP
///     for the audit; the 429 warning is sent from <see cref="ProxmoxApiClient" /> (circuit scope).
/// </summary>
internal sealed class ApiAuthorizationMessageHandler(
    IApiTokenProvider tokenProvider,
    IHttpContextAccessor httpContextAccessor,
    ILogger<ApiAuthorizationMessageHandler> logger) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            if (await tokenProvider.GetTokenAsync() is { } token)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            else if (tokenProvider.RequiresToken)
            {
                // No session anymore (computer asleep, circuit on borrowed time): nothing is sent, the audit sees no "anonymous" call.
                logger.LogDebug("No user session, API call {Path} skipped", request.RequestUri?.AbsolutePath);
                return new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("No user session") };
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Failed to acquire access token");
            // The detail stays in the log: the body may reach the screen.
            return new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("Error acquiring access token") };
        }

        // Person's language: the API answers (messages, errors) in the same language as the interface.
        request.Headers.AcceptLanguage.Clear();
        request.Headers.AcceptLanguage.Add(new StringWithQualityHeaderValue(CultureInfo.CurrentUICulture.Name));

        var clientIp = httpContextAccessor.HttpContext?.Connection.RemoteIpAddress?.ToString();
        if (!string.IsNullOrEmpty(clientIp))
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", clientIp);

        // "Add after" accepted: the operation will wait for the end of the VM task instead of being refused.
        if (QueueConsent.Granted)
            request.Headers.TryAddWithoutValidation(ApiHeaders.QueueIfBusy, "1");

        if (ModuleProofFlow.Proof is { } proof)
            request.Headers.TryAddWithoutValidation(ApiHeaders.ModuleProof, JsonSerializer.Serialize(proof));

        request.Headers.Remove(ProxmoxApiClient.ViewAsHeader);
        if (ViewAsFlow.Target is { } target)
            request.Headers.TryAddWithoutValidation(ProxmoxApiClient.ViewAsHeader, target);

        return await base.SendAsync(request, cancellationToken);
    }
}
