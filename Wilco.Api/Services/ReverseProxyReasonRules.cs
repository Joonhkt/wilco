using Entities.Resources;

namespace Wilco.Api.Services;

/// <summary>Reason for an SSH failure to a reverse proxy (pure core): common system messages, in English, become an interface sentence.</summary>
public static class ReverseProxyReasonRules
{
    /// <summary>The interface sentence for a known reason; the raw reason otherwise.</summary>
    public static string Friendly(string reason)
    {
        if (Has(reason, "no route to host"))
            return Messages.Proxy_Reason_NoRoute;
        if (Has(reason, "name or service not known") || Has(reason, "no such host") || Has(reason, "nodename nor servname"))
            return Messages.Proxy_Reason_NameUnknown;
        if (Has(reason, "connection refused"))
            return Messages.Proxy_Reason_Refused;
        if (Has(reason, "timed out"))
            return Messages.Proxy_Reason_TimedOut;
        if (Has(reason, "permission denied"))
            return Messages.Proxy_Reason_PermissionDenied;
        return Has(reason, "host key verification failed") ? Messages.Proxy_Reason_HostKeyFailed : reason;
    }

    private static bool Has(string reason, string part) => reason.Contains(part, StringComparison.OrdinalIgnoreCase);
}
