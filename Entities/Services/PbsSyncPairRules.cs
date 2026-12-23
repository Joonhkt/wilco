using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>A PBS known to wilco, as the sync sees it: its API address and the pinned fingerprint of its certificate.</summary>
public sealed record PbsSyncEndpoint(string Id, string Name, string Host, int Port, string? Fingerprint);

/// <summary>
///     What wilco writes for a sync between two PBS: on the source, the read account <see cref="PbsSyncPairRules.SyncUser" /> (created
///     if missing), its token specific to the target (replaced if its remote has disappeared: its secret is kept nowhere) and the
///     <see cref="PbsSyncPairRules.ReaderRole" /> role on the datastore read; on the target, the remote (unless it already points there with
///     this token) then
///     the sync job.
/// </summary>
public sealed record PbsSyncPairPlan(
    string RemoteName,
    bool CreateRemote,
    bool CreateUser,
    bool ReplaceToken,
    string TokenName,
    string TokenId,
    string AclPath,
    PbsJobRequest Job);

/// <summary>
///     Pure core of "Sync to / from another PBS": direction, names of the remote and the token, refusals (same server,
///     datastore absent on one side, remote of the same name elsewhere, invalid job) and rights of the wilco token. The sync is always a "pull":
///     the job lives on the target and reads the source through its remote.
/// </summary>
public static partial class PbsSyncPairRules
{
    /// <summary>Read account created by wilco on a source (pbs realm, no password: only its tokens are used).</summary>
    public const string SyncUser = "wilco-sync@pbs";

    /// <summary>Minimal PBS role for a remote to read a datastore (reading the backups, nothing else).</summary>
    public const string ReaderRole = "DatastoreReader";

    private const string RemotePrefix = "wilco-";
    private const string TokenPrefix = "to-";

    /// <summary>Length of the suffix taken from the target identifier (hexadecimal), after a dash.</summary>
    private const int TokenSuffixLength = 8;

    /// <summary>ACL paths read on the source to check the rights of the wilco token.</summary>
    public static readonly IReadOnlyList<string> SourcePaths = ["/access/users", "/access/acl"];

    /// <summary>ACL paths read on the target.</summary>
    public static readonly IReadOnlyList<string> TargetPaths = ["/remote"];

    private static readonly (string Path, string Privilege)[] _SourceRights =
        [("/access/users", "Sys.Audit"), ("/access/users", "Permissions.Modify"), ("/access/acl", "Permissions.Modify")];

    private static readonly (string Path, string Privilege)[] _TargetRights = [("/remote", "Remote.Modify")];

    /// <summary>Source and target according to the direction chosen from the page of <paramref name="here" />.</summary>
    public static (T Source, T Target) Ends<T>(T here, T other, PbsSyncDirection direction) =>
        direction == PbsSyncDirection.To ? (here, other) : (other, here);

    /// <summary>Name of the remote set on the target: "wilco-" and the source name, as a PBS safe identifier (32 characters at most).</summary>
    public static string RemoteName(string sourceName) => RemotePrefix + Slug(sourceName, PbsConfigRules.MaxJobIdLength - RemotePrefix.Length);

    /// <summary>
    ///     Name of the token created on the source: one per target ("to-pbs-lyon-1a2b3c4d"), so that a removed remote does not take away that of another
    ///     target. The suffix comes from the wilco identifier of the target: two targets with the same short name (accents, case, long name cut) have two
    ///     tokens.
    /// </summary>
    public static string TokenName(PbsSyncEndpoint target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var suffix = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(target.Id)))[..TokenSuffixLength].ToLowerInvariant();
        return TokenPrefix + Slug(target.Name, PbsConfigRules.MaxJobIdLength - TokenPrefix.Length - TokenSuffixLength - 1) + "-" + suffix;
    }

    /// <summary>
    ///     Name of the token of the syncs set up before the suffix ("to-pbs-lyon"): a remote already in place with it is kept as is (no
    ///     migration), never recreated or removed by wilco.
    /// </summary>
    public static string LegacyTokenName(string targetName) => TokenPrefix + Slug(targetName, PbsConfigRules.MaxJobIdLength - TokenPrefix.Length);

    public static string TokenId(string tokenName) => $"{SyncUser}!{tokenName}";

    /// <summary>ACL path of the read role: the datastore, or only the namespace read.</summary>
    public static string AclPath(string store, string ns) => ns.Length == 0 ? $"/datastore/{store}" : $"/datastore/{store}/{ns}";

    /// <summary>Same server: same wilco page, or same address and same port (a PBS declared twice).</summary>
    public static bool SameServer(PbsSyncEndpoint a, PbsSyncEndpoint b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return a.Id == b.Id || (string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase) && a.Port == b.Port);
    }

    /// <summary>The sync job set on the target (a "pull" from the remote of the source).</summary>
    public static PbsJobRequest Job(PbsSyncPairRequest request, string remoteName)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new PbsJobRequest
        {
            Kind = PbsJobKind.Sync, Id = request.JobId.Trim(), Store = request.TargetStore, Ns = request.TargetNs, Schedule = request.Schedule,
            Remote = remoteName, RemoteStore = request.SourceStore, RemoteNs = request.SourceNs, RemoveVanished = request.RemoveVanished,
            Confirm = request.Confirm
        };
    }

    /// <summary>
    ///     Sync refused (null: valid), before any write: unknown direction, same server on both sides, datastore absent from the source or from
    ///     the target, remote of the same name on the target to another server or another account, then the job as the Jobs tab validates it
    ///     (free name, schedule, namespaces, "remove vanished" confirmed by the job name). <paramref name="known" />: the PBS
    ///     known to wilco (address and port); with them, a remote with a wilco token to an unknown address is refused too.
    /// </summary>
    public static string? Refusal(PbsSyncEndpoint source, PbsSyncEndpoint target, PbsSyncPairRequest request, IReadOnlyCollection<string> sourceStores,
        IReadOnlyCollection<string> targetStores, IReadOnlyCollection<PbsRemoteDto> targetRemotes, IReadOnlyCollection<PbsJobConfigDto> targetJobs,
        IReadOnlyCollection<PbsSyncEndpoint>? known = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(sourceStores);
        ArgumentNullException.ThrowIfNull(targetStores);
        ArgumentNullException.ThrowIfNull(targetRemotes);
        ArgumentNullException.ThrowIfNull(targetJobs);
        if (!Enum.IsDefined(request.Direction))
            return Messages.PbsSync_Direction;
        if (SameServer(source, target))
            return Messages.PbsSync_SameServer;
        if (!sourceStores.Contains(request.SourceStore))
            return F(Messages.PbsSync_StoreMissing, request.SourceStore, source.Name);
        if (!targetStores.Contains(request.TargetStore))
            return F(Messages.PbsSync_StoreMissing, request.TargetStore, target.Name);
        var (remoteName, kept) = Remote(source, target, targetRemotes);
        if (kept is null && targetRemotes.Any(r => r.Name == remoteName))
            return F(Messages.PbsSync_RemoteConflict, remoteName, target.Name);
        if (kept is null && Moved(source, target, targetRemotes) is { } moved)
            return F(Messages.PbsSync_RemoteMoved, moved.Name, target.Name, source.Name, moved.Host);
        if (kept is null && known is not null && Stray(source, target, targetRemotes, known) is { } stray)
            return F(Messages.PbsSync_RemoteUnknown, stray.Name, target.Name, stray.Host, source.Name);
        var remotes = targetRemotes.Select(r => r.Name).Append(remoteName).Distinct(StringComparer.Ordinal).ToList();
        return PbsConfigRules.JobRefusal(Job(request, remoteName), targetStores, remotes, targetJobs);
    }

    /// <summary>
    ///     What must be written (request already validated by <see cref="Refusal" />): a remote already in place to the source with this token is
    ///     kept as is; otherwise the token is created, or replaced if it exists (its secret was only given to a remote that has disappeared).
    /// </summary>
    public static PbsSyncPairPlan Plan(PbsSyncEndpoint source, PbsSyncEndpoint target, PbsSyncPairRequest request, IReadOnlyCollection<PbsRemoteDto> targetRemotes,
        bool userExists, bool tokenExists)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(targetRemotes);
        var (remoteName, kept) = Remote(source, target, targetRemotes);
        var tokenName = kept ?? TokenName(target);
        var createRemote = kept is null;
        return new PbsSyncPairPlan(remoteName, createRemote, !userExists, createRemote && tokenExists, tokenName, TokenId(tokenName),
            AclPath(request.SourceStore, request.SourceNs), Job(request, remoteName));
    }

    /// <summary>
    ///     Remote of the target for this source: a remote already set to the host and port of the source with the wilco token (under the current
    ///     name, or under the name from before the source was renamed: that of the current name first), taken as is with its token; otherwise the name
    ///     wilco gives to the source, and no kept token.
    /// </summary>
    private static (string Name, string? Token) Remote(PbsSyncEndpoint source, PbsSyncEndpoint target, IReadOnlyCollection<PbsRemoteDto> targetRemotes)
    {
        var name = RemoteName(source.Name);
        var ours = targetRemotes.Select(r => (Remote: r, Token: OurToken(r, source, target))).Where(t => t.Token is not null).ToList();
        var found = ours.FirstOrDefault(t => t.Remote.Name == name);
        if (found.Remote is null)
            found = ours.OrderBy(t => t.Remote.Name, StringComparer.Ordinal).FirstOrDefault();
        return found.Remote is null ? (name, null) : (found.Remote.Name, found.Token);
    }

    /// <summary>
    ///     Remote of the target that carries the wilco token but to another address than that of the source, and that pins the same fingerprint: the
    ///     source has changed address, this remote still reads it at the old one. The token cannot be replaced without breaking its sync: refused.
    ///     Without a pinned
    ///     fingerprint on the source side, nothing says it is the same source: null.
    /// </summary>
    private static PbsRemoteDto? Moved(PbsSyncEndpoint source, PbsSyncEndpoint target, IReadOnlyCollection<PbsRemoteDto> targetRemotes)
    {
        if (string.IsNullOrEmpty(source.Fingerprint))
            return null;
        string[] tokenIds = [TokenId(TokenName(target)), TokenId(LegacyTokenName(target.Name))];
        return targetRemotes.FirstOrDefault(r => tokenIds.Contains(r.AuthId, StringComparer.Ordinal) && !Points(r, source, r.AuthId ?? "")
                                                 && string.Equals(r.Fingerprint, source.Fingerprint, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    ///     Remote of the target that carries the wilco token to an address that is neither the source nor a PBS known to wilco, without fingerprints on both
    ///     sides to prove it is another server: it may be the source at an old address, its token is not replaced.
    /// </summary>
    private static PbsRemoteDto? Stray(PbsSyncEndpoint source, PbsSyncEndpoint target, IReadOnlyCollection<PbsRemoteDto> targetRemotes,
        IReadOnlyCollection<PbsSyncEndpoint> known)
    {
        string[] tokenIds = [TokenId(TokenName(target)), TokenId(LegacyTokenName(target.Name))];
        return targetRemotes.FirstOrDefault(r => tokenIds.Contains(r.AuthId, StringComparer.Ordinal) && !Points(r, source, r.AuthId ?? "")
                                                 && (string.IsNullOrEmpty(source.Fingerprint) || string.IsNullOrEmpty(r.Fingerprint))
                                                 && !known.Any(k => string.Equals(k.Host, r.Host, StringComparison.OrdinalIgnoreCase)
                                                                    && k.Port == (r.Port ?? PbsContentRules.DefaultPort)));
    }

    /// <summary>
    ///     Known PBS completed with the addresses of the remotes that target them under another spelling (IP rather than name, or the reverse): same port and
    ///     a resolved address in common. <paramref name="addresses" /> returns the addresses of a name (empty if it does not resolve); a written IP
    ///     stands for itself.
    /// </summary>
    public static IReadOnlyList<PbsSyncEndpoint> WithAliases(IReadOnlyCollection<PbsSyncEndpoint> known, IReadOnlyCollection<PbsRemoteDto> remotes,
        Func<string, IReadOnlyCollection<System.Net.IPAddress>> addresses)
    {
        ArgumentNullException.ThrowIfNull(known);
        ArgumentNullException.ThrowIfNull(remotes);
        ArgumentNullException.ThrowIfNull(addresses);
        IReadOnlyCollection<System.Net.IPAddress> Of(string host) =>
            System.Net.IPAddress.TryParse(host.Trim('[', ']'), out var ip) ? [NetworkAddress.Plain(ip)] : [.. addresses(host).Select(NetworkAddress.Plain)];
        var resolved = known.Select(k => (Server: k, Addresses: Of(k.Host))).ToList();
        var aliases = remotes
            .Where(r => !string.IsNullOrWhiteSpace(r.Host)
                        && !known.Any(k => string.Equals(k.Host, r.Host, StringComparison.OrdinalIgnoreCase) && k.Port == (r.Port ?? PbsContentRules.DefaultPort)))
            .Select(r => (Remote: r, Addresses: Of(r.Host)))
            .Select(r => (r.Remote, Match: resolved.FirstOrDefault(k => k.Server.Port == (r.Remote.Port ?? PbsContentRules.DefaultPort)
                                                                       && k.Addresses.Intersect(r.Addresses).Any()).Server))
            .Where(r => r.Match is not null)
            .Select(r => r.Match! with { Host = r.Remote.Host, Fingerprint = null });
        return [.. known, .. aliases];
    }

    /// <summary>Wilco token with which this remote already points to the source (the name specific to the target, or the old name); otherwise null.</summary>
    private static string? OurToken(PbsRemoteDto remote, PbsSyncEndpoint source, PbsSyncEndpoint target) =>
        new[] { TokenName(target), LegacyTokenName(target.Name) }.FirstOrDefault(name => Points(remote, source, TokenId(name)));

    /// <summary>Does the remote already point to this source with this token?</summary>
    private static bool Points(PbsRemoteDto remote, PbsSyncEndpoint source, string tokenId) =>
        string.Equals(remote.Host, source.Host, StringComparison.OrdinalIgnoreCase) && (remote.Port ?? PbsContentRules.DefaultPort) == source.Port &&
        remote.AuthId == tokenId;

    /// <summary>
    ///     Rights of the wilco token that are missing (empty: all there): on the source, read the accounts and create some (Sys.Audit and
    ///     Permissions.Modify on /access/users), set the read role (Permissions.Modify on /access/acl); on the target, add a
    ///     remote (Remote.Modify on /remote). Each missing one: "privilege on path (server)".
    /// </summary>
    public static IReadOnlyList<string> MissingRights(string sourceName, Func<string, IReadOnlySet<string>> sourceAt, string targetName,
        Func<string, IReadOnlySet<string>> targetAt)
    {
        ArgumentNullException.ThrowIfNull(sourceAt);
        ArgumentNullException.ThrowIfNull(targetAt);
        return
        [
            .. _SourceRights.Where(r => !sourceAt(r.Path).Contains(r.Privilege)).Select(r => F(Messages.PbsSync_RightOn, r.Privilege, r.Path, sourceName)),
            .. _TargetRights.Where(r => !targetAt(r.Path).Contains(r.Privilege)).Select(r => F(Messages.PbsSync_RightOn, r.Privilege, r.Path, targetName))
        ];
    }

    /// <summary>Volume copied by a run, read in its log ("Summary: sync job pulled 1.234 GiB in 300 chunks … "); null if it is not there.</summary>
    public static (long Bytes, int Chunks)? Transferred(IEnumerable<string> log)
    {
        ArgumentNullException.ThrowIfNull(log);
        foreach (var line in log.Reverse())
        {
            var match = SummaryRegex().Match(line);
            if (!match.Success || !double.TryParse(match.Groups["n"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                continue;
            var factor = match.Groups["u"].Value switch
            {
                "B" => 1d,
                "KiB" => 1024d,
                "MiB" => 1024d * 1024,
                "GiB" => 1024d * 1024 * 1024,
                "TiB" => 1024d * 1024 * 1024 * 1024,
                "PiB" => 1024d * 1024 * 1024 * 1024 * 1024,
                "KB" => 1e3,
                "MB" => 1e6,
                "GB" => 1e9,
                "TB" => 1e12,
                _ => 0d
            };
            if (factor > 0 && int.TryParse(match.Groups["c"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var chunks))
                return ((long)Math.Round(number * factor), chunks);
        }

        return null;
    }

    /// <summary>The job of a "syncjob" task: its worker identifier ends with ":id of the job" ("remote:store-distant:store:ns:id").</summary>
    public static bool IsRunOf(string? workerId, string jobId) =>
        workerId is not null && (workerId == jobId || workerId.EndsWith(":" + jobId, StringComparison.Ordinal));

    /// <summary>PBS safe identifier taken from a readable name: lowercase, letters and digits, dashes, at most <paramref name="max" /> characters.</summary>
    public static string Slug(string name, int max)
    {
        var builder = new StringBuilder();
        foreach (var c in (name ?? "").Normalize(NormalizationForm.FormD).ToLowerInvariant())
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;
            if (char.IsAsciiLetterOrDigit(c))
                builder.Append(c);
            else if (builder.Length > 0 && builder[^1] != '-')
                builder.Append('-');
        }

        var slug = builder.ToString();
        slug = slug.Length > max ? slug[..max] : slug;
        slug = slug.Trim('-');
        return slug.Length == 0 ? "pbs" : slug;
    }

    [GeneratedRegex(@"sync job (?:pulled|pushed) (?<n>[0-9]+(?:\.[0-9]+)?) ?(?<u>[KMGTP]i?B|B) in (?<c>[0-9]+) chunks", RegexOptions.CultureInvariant)]
    private static partial Regex SummaryRegex();
}
