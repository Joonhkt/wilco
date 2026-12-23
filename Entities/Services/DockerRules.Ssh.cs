using System.Globalization;
using Entities.Resources;

namespace Entities.Services;

public static partial class DockerRules
{
    /// <summary>
    ///     Reason for a refused SSH connection to a Docker host, said in plain words: "Permission denied (publickey)" becomes
    ///     "clé refusée : à poser dans ~/.ssh/authorized_keys du compte X (droits 600)"; any other reason is returned as is.
    /// </summary>
    public static string SshReason(string message, string user) =>
        IsKeyRefusal(message) ? string.Format(CultureInfo.CurrentCulture, Messages.Docker_KeyRefused, user) : message;

    /// <summary>SSH refusal "Permission denied (publickey)": account absent from the host or wilco key absent from its authorized_keys.</summary>
    public static bool IsKeyRefusal(string message) =>
        message.Contains("Permission denied", StringComparison.OrdinalIgnoreCase) && message.Contains("publickey", StringComparison.OrdinalIgnoreCase);

    /// <summary>Host error that says "clé refusée" for this account (<see cref="SshReason" />): the automatic connection repairs it.</summary>
    public static bool SaysKeyRefused(string? error, string user) =>
        !string.IsNullOrEmpty(error) && error.Contains(string.Format(CultureInfo.CurrentCulture, Messages.Docker_KeyRefused, user), StringComparison.Ordinal);
}
