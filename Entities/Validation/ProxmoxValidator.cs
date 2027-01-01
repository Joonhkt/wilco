using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Entities.Validation;

/// <summary>
///     Input rules of Proxmox objects, one method per field or per form: null when the value passes, otherwise the text to show.
///     The same code serves the screen (input help) and the API, which rereads each request before acting: only the API decides.
/// </summary>
public static partial class ProxmoxValidator
{
    public const int MaxDescriptionLength = 500;

    public const int MaxGuestNotesLength = 8192;

    /// <summary>Fallback URLs of an access point: other nodes of the same cluster, tried in order when the first one does not answer.</summary>
    public const int MaxFallbackUrls = 4;

    // Secret of a Proxmox or PBS token: a UUID in practice, loosely bounded.
    private const int MaxTokenSecretLength = 200;

    // ----- Connection of a datacenter (form, connection test, saving) -----

    public static string? DatacenterName(string? value) =>
        value is { } text && RegexPatterns.DatacenterName().IsMatch(text.Trim()) ? null : Messages.Validation_DatacenterName;

    /// <summary>
    ///     API address: scheme, host and port only (no path, query or credentials in the URL); https, http accepted
    ///     only when <paramref name="allowHttp" /> (demo, fake Proxmox).
    /// </summary>
    public static string? ApiUrl(string? value, bool allowHttp = false) =>
        EndpointUri(value, allowHttp) is null ? Messages.Validation_ApiUrl : null;

    /// <summary>
    ///     Fallback URLs: <see cref="MaxFallbackUrls" /> at most (empty lines ignored), each valid like the main URL, of the same
    ///     protocol as it (never a token sent in clear behind an https URL), without duplicates or return to the main URL.
    /// </summary>
    public static string? FallbackUrls(string? apiUrl, IEnumerable<string?>? urls, bool allowHttp = false)
    {
        var list = NormalizeFallbackUrls(urls);
        if (list.Count > MaxFallbackUrls)
            return string.Format(CultureInfo.CurrentCulture, Messages.PointsEntree_Validation_FallbackCount, MaxFallbackUrls);

        var primary = EndpointUri(apiUrl, allowHttp: true);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (primary is not null)
            seen.Add(SameEndpointKey(primary));
        foreach (var url in list)
        {
            if (EndpointUri(url, allowHttp) is not { } uri)
                return string.Format(CultureInfo.CurrentCulture, Messages.PointsEntree_Validation_FallbackUrl, url);
            if (primary is not null && !string.Equals(uri.Scheme, primary.Scheme, StringComparison.OrdinalIgnoreCase))
                return string.Format(CultureInfo.CurrentCulture, Messages.PointsEntree_Validation_FallbackScheme, primary.Scheme);
            if (!seen.Add(SameEndpointKey(uri)))
                return string.Format(CultureInfo.CurrentCulture, Messages.PointsEntree_Validation_FallbackDuplicate, url);
        }

        return null;
    }

    /// <summary>Saved form of a URL: without surrounding spaces or trailing slash.</summary>
    public static string NormalizeUrl(string? value) => (value ?? "").Trim().TrimEnd('/');

    /// <summary>Fallback URLs as saved: normalized, empty lines removed, order kept.</summary>
    public static IReadOnlyList<string> NormalizeFallbackUrls(IEnumerable<string?>? urls) =>
        urls is null ? [] : [.. urls.Select(NormalizeUrl).Where(u => u.Length > 0)];

    /// <summary>Pinned certificate authority (PEM): optional; otherwise a real, readable authority certificate.</summary>
    public static string? TlsCaCertificate(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : CaCertificatePem.Validate(value);

    public static string? TokenId(string? value) =>
        value is { } text && RegexPatterns.TokenId().IsMatch(text.Trim()) ? null : Messages.Validation_TokenId;

    /// <summary>Token secret: mandatory at creation (<paramref name="required" />); empty on change, the saved one remains.</summary>
    public static string? TokenSecret(string? value, bool required)
    {
        if (string.IsNullOrEmpty(value))
            return required ? Messages.Validation_TokenSecretRequired : null;
        return value.Length > MaxTokenSecretLength || value.Any(char.IsWhiteSpace) ? Messages.Validation_TokenSecret : null;
    }

    /// <summary>Pinned SHA-256 fingerprint: optional; 64 hexadecimal digits, with or without ":".</summary>
    public static string? TlsFingerprint(string? value) =>
        string.IsNullOrWhiteSpace(value) || RegexPatterns.Sha256Fingerprint().IsMatch(value.Trim()) ? null : Messages.Validation_Fingerprint;

    /// <summary>
    ///     Fingerprint written as Proxmox displays it ("AB:CD:…", uppercase), however it was typed (case, ":" or not): two
    ///     spellings of the same fingerprint compare this way; null if empty or if these are not hexadecimal bytes.
    /// </summary>
    public static string? NormalizeFingerprint(string? value)
    {
        var hex = (value ?? "").Trim().Replace(":", "", StringComparison.Ordinal).ToUpperInvariant();
        if (hex.Length == 0 || hex.Length % 2 != 0 || !hex.All(char.IsAsciiHexDigit))
            return null;
        return string.Join(':', hex.Chunk(2).Select(pair => new string(pair)));
    }

    /// <summary>Form of a datacenter: the first fault found, field by field in screen order; null if there is none.</summary>
    public static string? Datacenter(DatacenterUpsertRequest request, bool isCreate, bool allowHttp = false)
    {
        Func<string?>[] checks =
        [
            () => DatacenterName(request.Name),
            () => ApiUrl(request.ApiUrl, allowHttp),
            () => FallbackUrls(request.ApiUrl, request.FallbackUrls, allowHttp),
            () => TokenId(request.TokenId),
            () => TokenSecret(request.TokenSecret, isCreate),
            () => TlsFingerprint(request.TlsFingerprint),
            () => TlsCaCertificate(request.TlsCaCertificate),
            () => Description(request.Description)
        ];
        return checks.Select(check => check()).FirstOrDefault(error => error is not null);
    }

    // URL of an access point reduced to scheme + host + port; null if it carries anything else or another scheme.
    private static Uri? EndpointUri(string? value, bool allowHttp)
    {
        if (string.IsNullOrWhiteSpace(value) || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri))
            return null;
        var schemeOk = uri.Scheme == Uri.UriSchemeHttps || (allowHttp && uri.Scheme == Uri.UriSchemeHttp);
        var bare = uri.AbsolutePath == "/" && uri.Query.Length == 0 && uri.Fragment.Length == 0 && uri.UserInfo.Length == 0;
        return schemeOk && bare && uri.Host.Length > 0 ? uri : null;
    }

    private static string SameEndpointKey(Uri uri) => $"{uri.Scheme}://{uri.Host}:{uri.Port}";

    /// <summary>Note of a VM (Proxmox description): free text or Markdown, on several lines, 8192 characters at most.</summary>
    public static string? GuestNotes(string? value) =>
        value is { Length: > MaxGuestNotesLength } ? string.Format(CultureInfo.CurrentCulture, Messages.Validation_GuestNotes, MaxGuestNotesLength) : null;

    public static string? Description(string? value) =>
        value is { Length: > MaxDescriptionLength } ? Messages.Validation_Description : null;

    public static string? SnapshotName(string? value) =>
        string.IsNullOrWhiteSpace(value) || !RegexPatterns.SnapshotName().IsMatch(value) || value == "current"
            ? Messages.Validation_SnapshotName
            : null;

    public static string? StorageId(string? value) =>
        string.IsNullOrWhiteSpace(value) || !RegexPatterns.StorageId().IsMatch(value) ? Messages.Validation_StorageId : null;

    /// <summary>HA group: empty (no group) or Proxmox identifier.</summary>
    public static string? HaGroup(string? value) =>
        !string.IsNullOrEmpty(value) && !RegexPatterns.StorageId().IsMatch(value) ? Messages.Validation_HaGroup : null;

    /// <summary>Ceiling of max_restart and max_relocate of an HA resource (Proxmox schema).</summary>
    public const int MaxHaTries = 10;

    /// <summary>HA restarts or relocations: null (unchanged) or from 0 to 10.</summary>
    public static string? HaTries(int? value) => value is null or >= 0 and <= MaxHaTries ? null : Messages.Validation_HaTries;

    /// <summary>Number of tags at most on a VM (input safeguard).</summary>
    public const int MaxGuestTags = 32;

    /// <summary>A tag: lowercase, digits and "- _ + ." (Proxmox rule), 64 characters at most.</summary>
    public static string? GuestTag(string? value) =>
        string.IsNullOrEmpty(value) || !RegexPatterns.GuestTag().IsMatch(value) ? Messages.Validation_GuestTag : null;

    /// <summary>Tag list: each one valid, without duplicates, 32 at most (empty: no tag).</summary>
    public static string? GuestTags(IEnumerable<string>? values)
    {
        if (values is null)
            return null;
        var list = values.ToList();
        if (list.Count > MaxGuestTags)
            return string.Format(CultureInfo.CurrentCulture, Messages.Validation_GuestTags_Max, MaxGuestTags);
        foreach (var tag in list)
        {
            if (GuestTag(tag) is { } error)
                return error;
        }

        return list.Distinct(StringComparer.Ordinal).Count() != list.Count ? Messages.Validation_GuestTags_Duplicate : null;
    }

    /// <summary>Proxmox pool: empty (no pool) or pool identifier.</summary>
    public static string? PoolId(string? value) =>
        !string.IsNullOrEmpty(value) && !RegexPatterns.PoolId().IsMatch(value) ? Messages.Validation_PoolId : null;

    public static string? NodeName(string? value) =>
        string.IsNullOrWhiteSpace(value) || !RegexPatterns.NodeName().IsMatch(value) ? Messages.Validation_NodeName : null;

    /// <summary>Name of a new VM: like a host name (letters, digits, hyphens, dots between parts), 63 characters at most.</summary>
    public static string? GuestName(string? value) =>
        string.IsNullOrWhiteSpace(value) || !RegexPatterns.GuestName().IsMatch(value) ? Messages.Validation_GuestName : null;

    public static string? CephPoolName(string? value) =>
        string.IsNullOrWhiteSpace(value) || !RegexPatterns.CephPoolName().IsMatch(value) ? Messages.Validation_CephPoolName : null;

    /// <summary>Number of PGs of a pool: a power of 2, from 1 to 32768 (Proxmox API bounds).</summary>
    public static string? CephPgNum(int value) =>
        value is < 1 or > 32768 || (value & (value - 1)) != 0 ? Messages.Validation_CephPgNum : null;

    /// <summary>Name of an uploaded or downloaded ISO: letters, digits, ". _ -", .iso or .img extension.</summary>
    public static string? IsoFileName(string? value) =>
        string.IsNullOrWhiteSpace(value) || !RegexPatterns.IsoFileName().IsMatch(value) ? Messages.Validation_IsoFileName : null;

    /// <summary>Optional SHA-256 checksum of a downloaded ISO: empty, or 64 hexadecimal characters.</summary>
    public static string? IsoChecksum(string? value) =>
        string.IsNullOrWhiteSpace(value) || RegexPatterns.IsoChecksum().IsMatch(value.Trim()) ? null : Messages.Validation_IsoChecksum;

    /// <summary>ISO volume to insert into a CD drive ("local:iso/debian.iso").</summary>
    public static string? IsoVolume(string? value) =>
        string.IsNullOrWhiteSpace(value) || !RegexPatterns.IsoVolume().IsMatch(value) ? Messages.Validation_IsoVolume : null;

    /// <summary>
    ///     Address of an ISO that Proxmox downloads: https, 2,000 characters at most; http only to an internal address (network
    ///     mirror: private IP, name without a dot or in .local, .lan, .internal, .home.arpa). Never the node's loopback or a metadata
    ///     service (<see cref="OutboundAddressRules" />): the downloaded file could then be read from a VM's drive.
    /// </summary>
    public static string? IsoUrl(string? value) =>
        value is not { Length: > 0 and <= 2000 } || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
            ? Messages.Validation_IsoUrl
            : OutboundAddressRules.IsForbiddenHost(uri.Host) ? Messages.Validation_Webhook_Forbidden
            : uri.Scheme == "http" && !IsInternalHost(uri) ? Messages.Validation_IsoUrlHttps
            : null;

    /// <summary>Internal network host: private IP, name without a dot, or local suffix.</summary>
    internal static bool IsInternalHost(Uri uri) => uri.HostNameType switch
    {
        UriHostNameType.IPv4 or UriHostNameType.IPv6 => GuestIpRules.IsPrivate(uri.Host.Trim('[', ']')),
        UriHostNameType.Dns => !uri.Host.Contains('.', StringComparison.Ordinal)
                               || InternalSuffixes.Any(s => uri.Host.EndsWith(s, StringComparison.OrdinalIgnoreCase)),
        _ => false
    };

    private static readonly string[] InternalSuffixes = [".local", ".lan", ".internal", ".home.arpa", ".localdomain"];

    /// <summary>Hardware console of a node (iDRAC, iLO…): empty (none), or http or https, 500 characters at most.</summary>
    public static string? ConsoleUrl(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null
        : value.Trim().Length > 500 || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
            ? Messages.Validation_ConsoleUrl
            : null;

    /// <summary>cloud-init account: a letter or "_", then letters, digits, ". _ -", 32 characters at most ("debian", "Administrator").</summary>
    public static string? CloudInitUser(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Length > 32 || !(char.IsAsciiLetter(value[0]) || value[0] == '_')
        || !value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-')
            ? Messages.Validation_CloudInitUser
            : null;

    /// <summary>OpenSSH public SSH key ("ssh-ed25519 AAAA… nom").</summary>
    public static string? SshPublicKey(string? value) =>
        CloudInitRules.IsPrivateKey(value) ? Messages.SshKey_PrivateKeyPasted : CloudInitRules.ParseKey(value) is null ? Messages.Validation_SshKey : null;

    /// <summary>cloud-init of a VM: account, keys, fixed address and gateway of each card, DNS servers, domain; first message, or null.</summary>
    public static string? CloudInit(CloudInitUpdateRequest request, bool windows)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (CloudInitUser(request.User) is { } user)
            return user;
        if (!windows && request.Keys.Select(SshPublicKey).FirstOrDefault(e => e is not null) is { } key)
            return key;
        foreach (var nic in request.Nics)
        {
            if (!RegexPatterns.NetKey().IsMatch(nic.Key))
                return Messages.Validation_NetKey;
            if (nic.Mode == CloudInitAddressMode.Static && !CloudInitRules.IsCidr(nic.Address))
                return string.Format(CultureInfo.CurrentCulture, Messages.Validation_CloudInitAddress, nic.Key);
            if (nic.Mode == CloudInitAddressMode.Static && !string.IsNullOrWhiteSpace(nic.Gateway) && !CloudInitRules.IsIpv4(nic.Gateway))
                return string.Format(CultureInfo.CurrentCulture, Messages.Validation_CloudInitGateway, nic.Key);
        }

        if (CloudInitRules.Nameservers(request.Dns).Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(d => !CloudInitRules.IsIpv4(d)))
            return Messages.Validation_CloudInitDns;
        return request.SearchDomain.Length > 253 || !request.SearchDomain.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-')
            ? Messages.Validation_CloudInitDomain
            : null;
    }

    /// <summary>Targeted network card (net0 to net31); first error message, or null.</summary>
    public static string? NetKey(string? value) =>
        string.IsNullOrWhiteSpace(value) || !RegexPatterns.NetKey().IsMatch(value) ? Messages.Validation_NetKey : null;

    public static string? DiskKey(string? value) =>
        string.IsNullOrWhiteSpace(value) || !RegexPatterns.DiskKey().IsMatch(value) ? Messages.Validation_DiskKey : null;

    /// <summary>
    ///     Card of a new LXC or VM on a bridge of the node: bridge name, VLAN tag 1 to 4094, "dhcp" address or IPv4
    ///     in CIDR, IPv4 gateway with a fixed address only; null: accepted.
    /// </summary>
    public static string? NewLxcBridge(string? bridge, int? vlanTag, string? ip, string? gateway)
    {
        if (bridge is null || !RegexPatterns.Bridge().IsMatch(bridge))
            return Messages.Validation_Bridge;
        if (VlanTag(vlanTag) is { } vlanError)
            return vlanError;
        var address = string.IsNullOrWhiteSpace(ip) ? "dhcp" : ip.Trim();
        if (address != "dhcp" && !CloudInitRules.IsCidr(address))
            return string.Format(CultureInfo.CurrentCulture, Messages.Validation_CloudInitAddress, "net0");
        if (string.IsNullOrWhiteSpace(gateway))
            return null;
        if (address == "dhcp" || !CloudInitRules.IsIpv4(gateway.Trim()))
            return string.Format(CultureInfo.CurrentCulture, Messages.Validation_CloudInitGateway, "net0");
        // Gateway on the network of the address, and never the address of the machine itself (it would have no route).
        if (CloudInitRules.SameAddress(address, gateway))
            return Messages.NewLxc_Refusal_GatewayIsAddress;
        return CloudInitRules.InNetwork(address, gateway) ? null : Messages.NewLxc_Refusal_GatewayOutside;
    }

    /// <summary>Optional VLAN tag of a card: 1 to 4094, or none (null); otherwise the <c>Validation_Vlan</c> message (shown while typing).</summary>
    public static string? VlanTag(int? tag) => tag is < 1 or > 4094 ? Messages.Validation_Vlan : null;

    /// <summary>Same rule on the typed text: empty means none; negative, out of bounds or not an integer gives the message (never silently ignored).</summary>
    public static string? VlanTagText(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null
        : long.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var tag) && tag is >= 1 and <= 4094 ? null : Messages.Validation_Vlan;

    /// <summary>New network card (bridge, VLAN, model); first error message, or null.</summary>
    public static string? AddNetwork(AddNetworkRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!RegexPatterns.Bridge().IsMatch(request.Bridge ?? ""))
            return Messages.Validation_Bridge;
        if (VlanTag(request.VlanTag) is { } vlanError)
            return vlanError;
        return NicAddRules.Models.Contains(request.Model, StringComparer.Ordinal) ? null : Messages.Validation_NetModel;
    }

    /// <summary>Password of a VM account through the agent: account without spaces or control characters (64 at most), password of 5 to 1024 characters (Proxmox).</summary>
    public static string? GuestPassword(GuestPasswordRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var user = request.Username ?? "";
        if (user.Length is 0 or > 64 || user.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is ':' or '"'))
            return Messages.Validation_GuestUser;
        var password = request.Password ?? "";
        return password.Length is < 5 or > 1024 || password.Any(char.IsControl) ? Messages.Validation_GuestPassword : null;
    }

    /// <summary>Change of the configured resources: first error message met, or null.</summary>
    public static string? GuestConfig(GuestConfigUpdateRequest request)
    {
        if (request.Sockets is < 1 or > 4)
            return Messages.Validation_Sockets;
        if (request.Cores is < 1 or > 256)
            return Messages.Validation_Cores;
        if (CpuShare(request.CpuLimit, request.CpuUnits) is { } share)
            return share;
        if (request.MemoryMb is < 128 or > 8 * 1024 * 1024)
            return Messages.Validation_Memory;
        if (request.MemoryShares is < 0 or > BalloonRules.MaxShares)
            return string.Format(CultureInfo.CurrentCulture, Messages.Balloon_SharesRange, BalloonRules.MaxShares);
        if (request.BalloonMb is { } balloon and not 0 && !BalloonRules.IsValidMinimum(balloon, request.MemoryMb ?? 8 * 1024 * 1024))
            return string.Format(CultureInfo.CurrentCulture, Messages.Balloon_MinimumRange, BalloonRules.MinimumFloorMb, request.MemoryMb ?? 8 * 1024 * 1024);
        if (request.Name is not null && GuestName(request.Name) is { } nameError)
            return nameError;
        foreach (var network in request.Networks)
        {
            if (!RegexPatterns.NetKey().IsMatch(network.Key))
                return Messages.Validation_NetKey;
            if (!RegexPatterns.Bridge().IsMatch(network.Bridge))
                return Messages.Validation_Bridge;
            if (VlanTag(network.VlanTag) is { } vlanError)
                return vlanError;
            // Address of a container: "dhcp" or IPv4 with prefix; IPv4 gateway or empty (removed). Nothing else goes into the netN line.
            if (network.Ip is not null && network.Ip != "dhcp" && !CloudInitRules.IsCidr(network.Ip))
                return string.Format(CultureInfo.CurrentCulture, Messages.Validation_CloudInitAddress, network.Key);
            if (!string.IsNullOrEmpty(network.Gateway) && !CloudInitRules.IsIpv4(network.Gateway))
                return string.Format(CultureInfo.CurrentCulture, Messages.Validation_CloudInitGateway, network.Key);
        }

        foreach (var resize in request.DiskResizes)
        {
            if (DiskKey(resize.Disk) is { } error)
                return error;
            // EFI disk and TPM state: fixed size, Proxmox refuses to grow them.
            if (resize.Disk.StartsWith("efidisk", StringComparison.Ordinal) || resize.Disk.StartsWith("tpmstate", StringComparison.Ordinal))
                return string.Format(CultureInfo.CurrentCulture, Messages.Validation_DiskFixedSize, resize.Disk);
            if (resize.AddGb is < 1 or > 65536)
                return Messages.Validation_DiskGrow;
        }

        return null;
    }

    /// <summary>Datacenter or PBS saved with "do not verify": nothing says yet which certificate is its own.</summary>
    public static bool IsUnverified(bool verifyTls, string? fingerprint, string? ca) =>
        !verifyTls && string.IsNullOrWhiteSpace(fingerprint) && string.IsNullOrWhiteSpace(ca);

    /// <summary>
    ///     The saved secret only goes to the saved destination: same main URL, same fallback URLs (in the same
    ///     order) and same TLS policy (verification, fingerprint, pinned CA), compared once normalized as on saving.
    ///     Otherwise, a newly typed URL (or a relaxed verification) would receive the secret of another server: it must be typed again.
    ///     A datacenter saved with "do not verify" keeps its secret when a check is chosen for the same URLs: accepting its fingerprint is
    ///     enough, Proxmox never shows a secret twice.
    /// </summary>
    public static bool KeepsDestination(DatacenterDto saved, DatacenterUpsertRequest request)
    {
        var ca = CaCertificatePem.Normalize(request.TlsCaCertificate);
        var savedCa = CaCertificatePem.Normalize(saved.TlsCaCertificate);
        return string.Equals(NormalizeUrl(request.ApiUrl), NormalizeUrl(saved.ApiUrl), StringComparison.Ordinal)
               && NormalizeFallbackUrls(request.FallbackUrls).SequenceEqual(NormalizeFallbackUrls(saved.FallbackUrls), StringComparer.Ordinal)
               && (IsUnverified(saved.VerifyTls, saved.TlsFingerprint, savedCa)
                   || string.Equals(ca, savedCa, StringComparison.Ordinal)
                   && (ca is not null || request.VerifyTls) == (savedCa is not null || saved.VerifyTls)
                   && string.Equals(ca is null ? NormalizeFingerprint(request.TlsFingerprint) : null,
                       savedCa is null ? NormalizeFingerprint(saved.TlsFingerprint) : null, StringComparison.Ordinal));
    }

    /// <summary>
    ///     Secret left empty ("keep the saved one") while the destination changes (<see cref="KeepsDestination" />): refused,
    ///     on the connection test as on saving. Null: nothing to object to (new access point, secret typed, destination unchanged).
    /// </summary>
    public static string? StoredSecretDestination(DatacenterDto? saved, DatacenterUpsertRequest request) =>
        saved is not null && string.IsNullOrWhiteSpace(request.TokenSecret) && !KeepsDestination(saved, request)
            ? Messages.Validation_TokenSecretNewDestination
            : null;
}
