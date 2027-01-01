using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Data;
using static Entities.Localization.Text;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Reading of GET /access/permissions (PBS like PVE): "path → { privilege: propagated }" object. PBS writes the propagation bit as a
///     boolean (true / false), PVE as 0 / 1: only the presence of the privilege matters here.
/// </summary>
internal static class PermissionsParser
{
    private static readonly IReadOnlySet<string> _None = new HashSet<string>(StringComparer.Ordinal);

    public static IReadOnlyDictionary<string, IReadOnlySet<string>> Parse(JsonElement data)
    {
        var map = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        if (data.ValueKind != JsonValueKind.Object)
            return map;
        foreach (var path in data.EnumerateObject())
        {
            map[path.Name] = path.Value.ValueKind == JsonValueKind.Object
                ? path.Value.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal)
                : _None;
        }

        return map;
    }

    /// <summary>
    ///     Privileges on a path, in the answer of a reading limited to that path (GET /access/permissions?path=…): the key is the
    ///     requested path; an empty answer means "no privilege".
    /// </summary>
    public static IReadOnlySet<string> At(IReadOnlyDictionary<string, IReadOnlySet<string>> map, string path) =>
        map.TryGetValue(path, out var privileges) ? privileges
        : map.Count == 1 ? map.Values.First()
        : _None;
}

/// <summary>
///     Effective rights of the token (PVE like PBS): one reading of GET /access/permissions?path=… per path. A read error is raised
///     (<see cref="ProxmoxApiException" />): each caller decides what unreadable rights are worth.
/// </summary>
internal static class TokenPrivileges
{
    /// <summary>Privileges of the token on a path.</summary>
    public static async Task<IReadOnlySet<string>> ReadAsync(ProxmoxClient reader, string path, CancellationToken ct) =>
        PermissionsParser.At(PermissionsParser.Parse(await reader.GetAsync<JsonElement>("access/permissions",
            new Dictionary<string, string?> { ["path"] = path }, ct)), path);

    /// <summary>Privileges of the token on each path (read in parallel, once per path).</summary>
    public static async Task<IReadOnlyDictionary<string, IReadOnlySet<string>>> ReadManyAsync(ProxmoxClient reader, IEnumerable<string> paths,
        CancellationToken ct)
    {
        var read = await Task.WhenAll(paths.Distinct(StringComparer.Ordinal).Select(async path => (Path: path, Privileges: await ReadAsync(reader, path, ct))));
        return read.ToDictionary(r => r.Path, r => r.Privileges, StringComparer.Ordinal);
    }

    /// <summary>Required rights that the token does not have (restore, new VM).</summary>
    public static async Task<IReadOnlyList<RestoreRight>> MissingAsync(ProxmoxClient reader, IReadOnlyList<RestoreRight> required, CancellationToken ct) =>
        RestoreAccessRules.Missing(required, await ReadManyAsync(reader, required.Select(r => r.Path), ct));
}

/// <summary>Diagnosis of a PBS token's rights: one reading of GET /access/permissions per useful path, then the pure rule.</summary>
internal static class PbsAccessReader
{
    /// <param name="client">Server client (read).</param>
    /// <param name="tokenId">Token whose rights are read (for the fix commands).</param>
    /// <param name="stores">Known datastores: visible, or written by a PVE storage.</param>
    /// <param name="maxStores">Maximum datastores checked (each datastore costs one read), set in the Settings.</param>
    /// <param name="ct">Cancellation.</param>
    public static async Task<PbsAccessDto> ReadAsync(ProxmoxClient client, string tokenId, IEnumerable<string> stores, int maxStores,
        CancellationToken ct)
    {
        var storeList = stores.Where(s => PbsValidator.Datastore(s) is null).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Take(Math.Max(1, maxStores)).ToList();
        // A module has its own token: the commands written for that of wilco would not help.
        var place = await client.PlaceAsync(ct);
        tokenId = place ?? tokenId;
        var check = place is null ? TokenCommands.PbsCheck(tokenId) : "";
        try
        {
            var byPath = await TokenPrivileges.ReadManyAsync(client, PbsPrivileges.Paths(storeList), ct);
            var checks = PbsPrivileges.WithRefused(
                PbsPrivileges.Evaluate(storeList, path => byPath.TryGetValue(path, out var privileges) ? privileges : new HashSet<string>()),
                await RefusedAsync(client, byPath, ct));
            return new PbsAccessDto
            {
                TokenId = tokenId, PermissionsRead = true, Checks = checks, FixCommands = place is null ? TokenCommands.PbsFix(tokenId, checks) : [],
                CheckCommand = check
            };
        }
        catch (ProxmoxApiException ex)
        {
            return new PbsAccessDto
            {
                TokenId = tokenId, PermissionsRead = false,
                PermissionsError = F(Messages.Pbs_Access_Unreadable, ex.Message),
                PermissionsErrorText = Entities.Localization.LocalText.Format(() => Messages.Pbs_Access_Unreadable, ex.Text),
                CheckCommand = check
            };
        }
    }

    /// <summary>
    ///     Rights announced by /access/permissions that the real read refuses (403): PBS may say Sys.Audit is granted on /system/certificates
    ///     and still refuse to read the certificate. Any other error leaves the diagnosis as is.
    /// </summary>
    private static async Task<IReadOnlyCollection<(string Path, string Privilege)>> RefusedAsync(ProxmoxClient client,
        IReadOnlyDictionary<string, IReadOnlySet<string>> byPath, CancellationToken ct)
    {
        var refused = await Task.WhenAll(PbsPrivileges.Probes
            .Where(p => byPath.TryGetValue(p.Path, out var granted) && granted.Contains(p.Privilege))
            .Select(async p =>
            {
                try
                {
                    await client.GetAsync<JsonElement>(p.Endpoint, ct: ct);
                    return ((string Path, string Privilege)?)null;
                }
                catch (ProxmoxApiException ex) when (ex.ProxmoxStatus == 403)
                {
                    return (p.Path, p.Privilege);
                }
                catch (ProxmoxApiException)
                {
                    return null;
                }
            }));
        return refused.OfType<(string Path, string Privilege)>().ToHashSet();
    }
}

/// <summary>
///     Matching of a "pbs" type PVE storage with a declared PBS server: same host and same port (primary or backup
///     URL, port 8007 by default), or same certificate fingerprint.
/// </summary>
internal static class PbsWriterMatcher
{
    public const int DefaultPort = PbsContentRules.DefaultPort;

    public static bool Matches(DatacenterRecord server, string? storageServer, int? storagePort, string? storageFingerprint)
    {
        if (!string.IsNullOrWhiteSpace(storageFingerprint) && server.TlsFingerprint is { } pinned
            && string.Equals(ProxmoxValidator.NormalizeFingerprint(storageFingerprint), ProxmoxValidator.NormalizeFingerprint(pinned),
                StringComparison.OrdinalIgnoreCase))
            return true;

        if (string.IsNullOrWhiteSpace(storageServer))
            return false;
        var host = storageServer.Trim().Trim('[', ']');
        var port = storagePort ?? DefaultPort;
        return server.FallbackUrls.Prepend(server.ApiUrl).Any(url =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri) && string.Equals(uri.Host.Trim('[', ']'), host, StringComparison.OrdinalIgnoreCase)
                                                             && uri.Port == port);
    }
}
