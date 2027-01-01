using System.Text;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Sensitive actions: Docker" and "Datacenters": object name of an arming request (stack or container, and
///     the action of a bulk action), preview of a bulk action on the containers of a host (containers, state, effect, then previewId), and
///     datacenter edited while keeping what is not given. Nothing is written here: the tools call the services of the screen.
/// </summary>
public static partial class InfraMcpRules
{
    /// <summary>Named object of an action on a stack or a container of the host VM: "stack web", "container web-db-1", "stack web + folder".</summary>
    public static string DockerArmingName(DockerTargetKind kind, string name, bool withFolder = false) =>
        ArmingName((kind == DockerTargetKind.Stack ? "stack " : "container ") + (name ?? "").Trim() + (withFolder ? " + folder" : ""));

    /// <summary>Named object of a bulk action: the action and the sorted containers ("stop a b c"); an approval only holds for those.</summary>
    public static string DockerBulkArmingName(DockerAction action, IEnumerable<string> names) =>
        ArmingName(action.ToString().ToLowerInvariant() + " " + string.Join(' ', DockerNames(names)));

    /// <summary>Containers of a bulk action: without blanks nor duplicates, sorted.</summary>
    public static IReadOnlyList<string> DockerNames(IEnumerable<string>? names) =>
        [.. (names ?? []).Select(n => (n ?? "").Trim()).Where(n => n.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>Items of a bulk preview (name=read state, "?" if it is not on the host): the identifier changes as soon as a state changes.</summary>
    public static IReadOnlyList<string> DockerBulkItems(IEnumerable<DockerContainerDto> containers, IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(containers);
        var states = containers.GroupBy(c => c.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().State, StringComparer.Ordinal);
        return [.. names.Select(n => n + "=" + (states.TryGetValue(n, out var state) ? state : "?"))];
    }

    /// <summary>
    ///     Preview of a bulk action: nothing is done, the action, then one container per line with its state (unknown: say so), and the previewId
    ///     to give back once the person agrees (<paramref name="stale" />: the given preview has changed since).
    /// </summary>
    public static string DockerBulkPreview(DockerAction action, string vm, IReadOnlyList<string> items, string previewId, bool stale, int limit)
    {
        ArgumentNullException.ThrowIfNull(items);
        var text = new StringBuilder(string.Format(C, stale ? Messages.Mcp_SDocker_BulkStale : Messages.Mcp_SDocker_BulkPreview, action, vm, previewId));
        text.AppendLine();
        text.Append(Lines(items, item =>
        {
            var at = item.LastIndexOf('=');
            var state = item[(at + 1)..];
            return "- " + item[..at] + " : " + (state == "?" ? Messages.Mcp_SDocker_BulkUnknown : state);
        }, limit));
        return text.ToString();
    }

    /// <summary>
    ///     Datacenter edited by a tool: like the window, which starts from the current settings; an omitted field (null) keeps its own, empty text
    ///     removes the fingerprint; an omitted secret keeps the stored one (never read back nor returned).
    /// </summary>
    public static DatacenterUpsertRequest DatacenterUpdate(DatacenterDto current, string? name, string? description, string? apiUrl, string? apiAccount,
        string? tokenSecret, DatacenterProtection? protection, bool? verifyTls, string? tlsFingerprint)
    {
        ArgumentNullException.ThrowIfNull(current);
        return new DatacenterUpsertRequest
        {
            Name = name?.Trim() ?? current.Name, Description = description?.Trim() ?? current.Description, ApiUrl = apiUrl?.Trim() ?? current.ApiUrl,
            TokenId = apiAccount?.Trim() ?? current.TokenId, TokenSecret = TextRules.NullIfBlank(tokenSecret), VerifyTls = verifyTls ?? current.VerifyTls,
            TlsFingerprint = tlsFingerprint is null ? current.TlsFingerprint : TextRules.NullIfBlank(tlsFingerprint),
            Protection = protection ?? current.Protection, FallbackUrls = current.FallbackUrls, TlsCaCertificate = current.TlsCaCertificate
        };
    }

    /// <summary>
    ///     What an edit changes in the connection of a datacenter or a PBS, named in the approval ("Paris : apiUrl https://… · tokenSecret"); null if the
    ///     connection stays the same. A new secret is said, never shown.
    /// </summary>
    public static string? ConnectionChange(DatacenterDto current, DatacenterUpsertRequest wanted)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(wanted);
        List<string> changes = [];
        if (wanted.ApiUrl.TrimEnd('/') != current.ApiUrl.TrimEnd('/'))
            changes.Add($"apiUrl {wanted.ApiUrl}");
        if (wanted.TokenId != current.TokenId)
            changes.Add($"apiAccount {wanted.TokenId}");
        if (!string.IsNullOrWhiteSpace(wanted.TokenSecret))
            changes.Add("tokenSecret");
        if (wanted.VerifyTls != current.VerifyTls)
            changes.Add($"verifyTls {(wanted.VerifyTls ? "true" : "false")}");
        if (!string.Equals(wanted.TlsFingerprint ?? "", current.TlsFingerprint ?? "", StringComparison.OrdinalIgnoreCase))
            changes.Add($"tlsFingerprint {(string.IsNullOrEmpty(wanted.TlsFingerprint) ? "-" : wanted.TlsFingerprint)}");
        return changes.Count == 0 ? null : ArmingName($"{current.Name} : {string.Join(" · ", changes)}");
    }
}
