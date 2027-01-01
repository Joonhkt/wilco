using System.Globalization;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Actions on all the nodes of a datacenter, pure core, tested: renew the certificates (ACME through the API, self-signed through the SSH
///     key), update the SSH script then remove the subscription banner. For each node, what will be done or why it is skipped.
/// </summary>
public static class ClusterNodeOpsRules
{
    /// <summary>File of the imported (or ACME) certificate that the web interface presents when it exists.</summary>
    public const string CustomCertificate = "pveproxy-ssl.pem";

    /// <summary>
    ///     Renewal of a node's certificate: offline or unreadable, skipped; certificate whose fingerprint is pinned in
    ///     wilco, skipped (renewing it would cut wilco off); ACME configured with no ACME certificate yet, first certificate ordered;
    ///     certificate valid beyond <paramref name="renewBefore" /> (threshold "Certificates: renew when less than"), skipped without a
    ///     warning; ACME configured, renewed through the API (without "force": Proxmox renews under 30 days); certificate
    ///     imported by hand, skipped; self-signed, regenerated through the SSH key (reached node only).
    /// </summary>
    public static (CertificateRenewal Renewal, string Text) Certificate(CertificateNodeFacts facts, string? pinnedFingerprint, bool sshJoined,
        DateTimeOffset renewBefore)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (!facts.Online)
            return (CertificateRenewal.None, Messages.ClusterOps_Skip_Offline);
        if (facts.Error is not null || facts.Served is null)
            return (CertificateRenewal.None, F(Messages.ClusterOps_Skip_CertUnreadable, facts.Error ?? "—"));
        if (SameFingerprint(facts.Served.Fingerprint, pinnedFingerprint))
            return (CertificateRenewal.None, Messages.ClusterOps_Skip_Pinned);
        if (facts.Acme && facts.Served.Filename != CustomCertificate)
            return (CertificateRenewal.Acme, Messages.ClusterOps_Plan_AcmeFirst);
        if (facts.Served.NotAfter is { } notAfter && notAfter > renewBefore)
            return (CertificateRenewal.Valid, F(Messages.ClusterOps_Skip_Valid, Day(notAfter)));
        if (facts.Acme)
            return (CertificateRenewal.Acme, Messages.ClusterOps_Plan_Acme);
        if (facts.Served.Filename == CustomCertificate)
            return (CertificateRenewal.None, Messages.ClusterOps_Skip_Custom);
        return sshJoined
            ? (CertificateRenewal.SelfSigned, Messages.ClusterOps_Plan_SelfSigned)
            : (CertificateRenewal.None, Messages.ClusterOps_Skip_NoSsh);
    }

    /// <summary>Equal SHA-256 fingerprints, however they are written ("AB:CD…" or "abcd…"); one missing: no.</summary>
    public static bool SameFingerprint(string? a, string? b)
    {
        static string Bare(string value) => new([.. value.Where(Uri.IsHexDigit).Select(char.ToUpperInvariant)]);
        return !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) && Bare(a) == Bare(b);
    }

    /// <summary>
    ///     SSH script and banner of a node (features ticked in the "SSH script" dialog, both by default): offline, key never
    ///     tried (fingerprint not pinned) or script too old to update itself, skipped; nothing to do for the ticked features
    ///     (script up to date, banner already removed), skipped without a warning; otherwise the script is updated if needed, then the banner removed.
    /// </summary>
    public static (bool Run, string Text) Script(bool online, bool joined, int? version, SubscriptionNagState nag, bool updateScript = true,
        bool removeNag = true)
    {
        if (!online)
            return (false, Messages.ClusterOps_Skip_Offline);
        if (!joined)
            return (false, Messages.ClusterOps_Skip_NotJoined);
        var state = NodeSshRules.ScriptState(version);
        if (state == NodeSshScriptState.Reinstall)
            return (false, F(Messages.ClusterOps_Skip_Reinstall, NodeScriptVersion.Text(version)));
        var script = updateScript && state is NodeSshScriptState.SelfUpdate or NodeSshScriptState.Unknown;
        var banner = removeNag && nag != SubscriptionNagState.Removed;
        if (!script && !banner)
            return (false, removeNag ? Messages.ClusterOps_Skip_UpToDate : Messages.ClusterOps_Skip_ScriptUpToDate);
        return (script, banner, state) switch
        {
            (true, true, NodeSshScriptState.SelfUpdate) => (true, F(Messages.ClusterOps_Plan_ScriptUpdate, NodeScriptVersion.Text(version), NodeSshRules.ScriptVersionText)),
            (true, true, _) => (true, Messages.ClusterOps_Plan_ScriptCheck),
            (true, false, NodeSshScriptState.SelfUpdate) => (true, F(Messages.ClusterOps_Plan_ScriptOnly, NodeScriptVersion.Text(version), NodeSshRules.ScriptVersionText)),
            (true, false, _) => (true, Messages.ClusterOps_Plan_ScriptCheckOnly),
            _ => (true, Messages.ClusterOps_Plan_NagOnly)
        };
    }

    /// <summary>
    ///     Job that prevents launching an action on all the nodes (and vice versa): full shutdown or power-up, maintenance (a
    ///     node or the cluster), adding or removing a node, firmwares of a node (its host restarts at the end), the other "All nodes" action.
    /// </summary>
    public static bool Conflicts(string tool) =>
        tool is ToolIds.ClusterPower or ToolIds.Maintenance or ToolIds.NodeAdd or ToolIds.NodeRemove or ToolIds.ClusterCertificates or ToolIds.ClusterNodeScripts
            or ToolIds.CorosyncLinkEdit or ToolIds.CorosyncLinkRemove or ToolIds.QDeviceAdd or ToolIds.FirmwareUpdate;

    /// <summary>"Back to the origin" of a node job: the PBS server's page ("/pbs/{id}") or that of the datacenter.</summary>
    public static string Origin(string id, EndpointKind kind) => kind == EndpointKind.Pbs ? AppLinks.Pbs(id) : AppLinks.Datacenter(id);

    /// <summary>Summary of a renewal: "expires on 12/03/2026 → on 14/03/2028" (missing date: "?").</summary>
    public static string Expiry(DateTimeOffset? before, DateTimeOffset? after) => F(Messages.ClusterOps_Expiry, Day(before), Day(after));

    private static string Day(DateTimeOffset? date) => date is { } d ? d.ToLocalTime().ToString("dd/MM/yyyy", CultureInfo.CurrentCulture) : "?";
}
