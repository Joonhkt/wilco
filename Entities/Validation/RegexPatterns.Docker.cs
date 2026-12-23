using System.Text.RegularExpressions;

namespace Entities.Validation;

internal static partial class RegexPatterns
{
    /// <summary>Host name or IP address (v4, v6) of a Docker host.</summary>
    [GeneratedRegex("^[A-Za-z0-9]([A-Za-z0-9.:-]{0,252})\\z")]
    internal static partial Regex DockerAddress();

    /// <summary>Linux account (useradd): lowercase or "_" first.</summary>
    [GeneratedRegex("^[a-z_][a-z0-9_-]{0,31}\\z")]
    internal static partial Regex LinuxUser();

    /// <summary>Absolute folder of a Docker host ("/opt/stacks"): letters, digits, ".", "_", "-", "/".</summary>
    [GeneratedRegex("^/[A-Za-z0-9._/-]{0,250}\\z")]
    internal static partial Regex DockerDirectory();

    /// <summary>Compose project name.</summary>
    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,62}\\z")]
    internal static partial Regex DockerStack();

    /// <summary>Docker container name.</summary>
    [GeneratedRegex("^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,127}\\z")]
    internal static partial Regex DockerContainer();

    /// <summary>SHA-256 fingerprint of an SSH host key, in OpenSSH format ("SHA256:…", base64 without "=").</summary>
    [GeneratedRegex("^SHA256:[A-Za-z0-9+/]{43}\\z")]
    internal static partial Regex DockerHostKey();
}
