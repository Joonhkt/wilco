using System.Text.RegularExpressions;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Reading of the output of "pveceph install" in the Proxmox terminal (termproxy cmd=ceph_install, like the Ceph wizard of its
///     UI), as it streams (pure core, tested): same cleanup, same answer to the single apt confirmation and same errors as the update
///     of a node (<see cref="UpgradeConsoleParser" />). End: "installed ceph … successfully". A "login:" prompt means that
///     Proxmox opened /bin/login instead of the installation (it does so for an API token): stop, like an unexpected question.
/// </summary>
internal sealed partial class CephInstallConsoleParser : ITermProxyConsoleParser
{
    private readonly UpgradeConsoleParser _Inner = new();

    /// <summary>"installed ceph … successfully" seen.</summary>
    public bool Installed { get; private set; }

    /// <summary>Proxmox opened a login prompt instead of the installation.</summary>
    public bool LoginPrompt { get; private set; }

    /// <summary>First apt or dpkg error seen.</summary>
    public string? Error => _Inner.Error;

    /// <summary>Current line, cleaned up.</summary>
    public string PendingLine => _Inner.PendingLine;

    public UpgradeConsoleStep Feed(string chunk)
    {
        var step = _Inner.Feed(chunk);
        if (step.Lines.Any(l => Success().IsMatch(l)))
            Installed = true;

        if (Login().IsMatch(_Inner.PendingLine))
        {
            LoginPrompt = true;
            return step with { Answer = null, Outcome = UpgradeConsoleOutcome.Question, Reason = _Inner.PendingLine.Trim() };
        }

        if (step.Outcome is UpgradeConsoleOutcome.Question or UpgradeConsoleOutcome.Failed)
            return step;
        if (Error is not null && step.Answer is null)
            return step with { Outcome = UpgradeConsoleOutcome.Failed, Reason = Error };
        return Installed ? step with { Outcome = UpgradeConsoleOutcome.Succeeded } : step with { Outcome = UpgradeConsoleOutcome.Running };
    }

    /// <summary>Current line, to keep in the log when the session closes.</summary>
    public string? Flush() => _Inner.Flush();

    /// <summary>End message of pveceph install ("installed ceph squid successfully!", "installed Ceph 19.2 Squid successfully!").</summary>
    [GeneratedRegex(@"installed ceph .*successfully", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Success();

    /// <summary>/bin/login prompt ("pve-node-01 login: ").</summary>
    [GeneratedRegex(@"(^|\s)login:\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex Login();
}
