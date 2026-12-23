using Entities.Models;
using Entities.Resources;

namespace Wilco.Api.Proxmox;

/// <summary>Probable cause of a PBS server that does not answer (Health).</summary>
public enum PbsReachCause
{
    Unknown,
    Dns,
    Port,
    Fingerprint,
    Timeout,
    Token
}

/// <summary>
///     Classifies the error of an unreachable PBS (pure core): name not found (DNS), port 8007 closed, certificate or fingerprint refused,
///     timeout, token refused. Reads the error code then the words of the message and of the technical details; without a clue, "unknown".
/// </summary>
public static class PbsReachRules
{
    private static readonly string[] _Dns =
        ["name or service not known", "no such host", "name resolution", "nodename nor servname", "nom introuvable", "(dns)"];

    private static readonly string[] _Tls = ["ssl", "tls", "certificate", "certificat", "empreinte", "fingerprint", "authentication failed"];
    private static readonly string[] _Timeout = ["timed out", "timeout", "délai", "delai", "time out"];
    private static readonly string[] _Port = ["refused", "refus", "no route", "unreachable", "connexion impossible", "network is"];

    public static PbsReachCause Classify(string? code, string? message, string? details)
    {
        if (code == ApiErrorCodes.ProxmoxAuthFailed)
            return PbsReachCause.Token;
        var text = $"{details}\n{message}".ToLowerInvariant();
        if (_Dns.Any(text.Contains))
            return PbsReachCause.Dns;
        if (_Tls.Any(text.Contains))
            return PbsReachCause.Fingerprint;
        if (_Timeout.Any(text.Contains))
            return PbsReachCause.Timeout;
        return _Port.Any(text.Contains) ? PbsReachCause.Port : PbsReachCause.Unknown;
    }

    /// <summary>Cause sentence (translated text); null if the cause is unknown.</summary>
    public static string? Sentence(PbsReachCause cause) => cause switch
    {
        PbsReachCause.Dns => Messages.Sante_Pbs_CauseDns,
        PbsReachCause.Port => Messages.Sante_Pbs_CausePort,
        PbsReachCause.Fingerprint => Messages.Sante_Pbs_CauseFingerprint,
        PbsReachCause.Timeout => Messages.Sante_Pbs_CauseTimeout,
        PbsReachCause.Token => Messages.Sante_Pbs_CauseToken,
        _ => null
    };
}
