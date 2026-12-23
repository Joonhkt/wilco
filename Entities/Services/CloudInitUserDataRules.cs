using System.Globalization;
using System.Text;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;

namespace Entities.Services;

/// <summary>
///     Free-form user-data of a VM (pure core): an administrator provides their own "#cloud-config" in the Cloud-init dialog;
///     the node script writes it to a file with a fixed name (<see cref="FileName" />) on a storage that already accepts "snippets"
///     content (never enabled silently), then "cicustom: user=" refers to it. The content never goes into a command line:
///     it is sent as base64 on the standard input of a fixed verb of the script; the audit keeps only its fingerprint and size.
/// </summary>
public static class CloudInitUserDataRules
{
    /// <summary>Mandatory first line of the user-data.</summary>
    public const string Header = "#cloud-config";

    /// <summary>Hard limit of the node script (decoded bytes), beyond any setting.</summary>
    public const int ScriptMaxBytes = 65536;

    /// <summary>Hard limit of the base64 received by the script (<see cref="ScriptMaxBytes" /> encoded).</summary>
    public const int ScriptMaxBase64 = (ScriptMaxBytes + 2) / 3 * 4;

    /// <summary>Name of the file in the "snippets" folder: set by the VM number, never a path given by the user.</summary>
    public static string FileName(int vmId) => string.Create(CultureInfo.InvariantCulture, $"wilco-{vmId}-user.yaml");

    /// <summary>Proxmox volume of the file: "nfs-snip:snippets/wilco-101-user.yaml".</summary>
    public static string Volume(string storage, int vmId) => $"{storage}:{AgentSnippetRules.Content}/{FileName(vmId)}";

    /// <summary>Argument of the "snippet-user" and "snippet-user-remove" verbs: "storage:number"; null if either is invalid (nothing is sent).</summary>
    public static string? Argument(string? storage, int vmId) =>
        storage is null || ProxmoxValidator.StorageId(storage) is not null || vmId is < 100 or > 999_999_999
            ? null
            : string.Create(CultureInfo.InvariantCulture, $"{storage}:{vmId}");

    /// <summary>Standard input of the "snippet-user" verb: the content in UTF-8, base64-encoded (one line).</summary>
    public static string Input(string content) => Convert.ToBase64String(Encoding.UTF8.GetBytes(content));

    /// <summary>SHA-256 fingerprint (hex, lowercase) of the content in UTF-8: the only trace kept in the audit.</summary>
    public static string Hash(string content) => TextRules.Sha256Hex(content);

    /// <summary>Audit detail: fingerprint and size, never the content (it may contain secrets).</summary>
    public static string AuditDetails(string content) =>
        string.Create(CultureInfo.InvariantCulture, $"user-data sha256={Hash(content)}; {Encoding.UTF8.GetByteCount(content)} octets");

    /// <summary>
    ///     Refusal of the content (form only; the API also checks that the YAML can be read): empty, more than <paramref name="maxBytes" /> bytes
    ///     (capped by <see cref="ScriptMaxBytes" />), first line other than <see cref="Header" />, null character; null if it is accepted.
    /// </summary>
    public static string? Refusal(string? content, int maxBytes)
    {
        if (string.IsNullOrWhiteSpace(content))
            return Messages.CloudInitUserData_Empty;
        var limit = Math.Clamp(maxBytes, 1, ScriptMaxBytes);
        if (Encoding.UTF8.GetByteCount(content) > limit)
            return string.Format(CultureInfo.CurrentCulture, Messages.CloudInitUserData_TooLarge, Math.Max(1, limit / 1024));
        if (content.Split('\n', 2)[0].TrimEnd('\r') != Header)
            return Messages.CloudInitUserData_NoHeader;
        return content.Contains('\0', StringComparison.Ordinal) ? Messages.CloudInitUserData_NulChar : null;
    }

    /// <summary>"user=" part of "cicustom" (the volume), null without it.</summary>
    public static string? UserVolume(string? cicustom) =>
        Parts(cicustom).FirstOrDefault(p => p.StartsWith("user=", StringComparison.Ordinal)) is { } part ? part["user=".Length..] : null;

    /// <summary>Storage of this VM's wilco file referred to by "user="; null if "user=" is missing or refers to another file (set by hand).</summary>
    public static string? WilcoStorage(string? cicustom, int vmId) =>
        UserVolume(cicustom) is { } volume && volume.Split(':', 2) is [var storage, var path] && path == $"{AgentSnippetRules.Content}/{FileName(vmId)}"
            ? storage
            : null;

    /// <summary>"cicustom" with the wilco file as "user=" (another "user=" is replaced), the other parts kept in order.</summary>
    public static string WithUser(string? cicustom, string storage, int vmId) =>
        string.Join(',', [.. Parts(cicustom).Where(p => !p.StartsWith("user=", StringComparison.Ordinal)), "user=" + Volume(storage, vmId)]);

    /// <summary>
    ///     "cicustom" without the wilco file: the other parts kept; "" when nothing is left (the key is then removed); null when
    ///     "user=" does not refer to the wilco file (nothing is touched, a file set by hand is never removed).
    /// </summary>
    public static string? WithoutUser(string? cicustom, int vmId) =>
        WilcoStorage(cicustom, vmId) is null ? null : string.Join(',', Parts(cicustom).Where(p => !p.StartsWith("user=", StringComparison.Ordinal)));

    /// <summary>Storages of this node that already accept "snippets" content (active), shared ones first: a migrated VM keeps them.</summary>
    public static IReadOnlyList<string> Storages(string node, IEnumerable<StorageSummary> storages) =>
    [
        .. storages.Where(s => AgentSnippetRules.Accepts(s.Storage, node, [s])).OrderByDescending(s => s.Shared).ThenBy(s => s.Storage, StringComparer.Ordinal)
            .Select(s => s.Storage).Distinct(StringComparer.Ordinal)
    ];

    private static string[] Parts(string? cicustom) => TextRules.CommaList(cicustom);
}
