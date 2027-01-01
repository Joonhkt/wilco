using System.Diagnostics;
using System.Globalization;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Novell.Directory.Ldap;
using Wilco.Api.Exceptions;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Services.Connexion;

/// <summary>Person read from the directory: their DN, their identifier in wilco, and their groups (key, name).</summary>
internal sealed record DirectoryPerson(string Dn, string PrincipalId, string Login, string DisplayName, string? Email, IReadOnlyList<(string Key, string Name)> Groups)
{
    /// <summary>Account disabled in Active Directory (userAccountControl): counted as gone by the presence re-read.</summary>
    public bool Disabled { get; init; }

    /// <summary>False when the directory did not give all their groups (nested groups cut short): none is then taken away from them.</summary>
    public bool GroupsComplete { get; init; } = true;
}

/// <summary>The directory does not answer (no server reachable, certificate refused, read account refused).</summary>
internal sealed class DirectoryUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
///     Active Directory (or OpenLDAP) directory over LDAP: always encrypted (LDAPS, or enforced StartTLS), read account to search,
///     then sign-in of the person with their own password. A refused certificate is described (authority that issued it) so that
///     it can be trusted in one click. Fully managed library (Novell.Directory.Ldap): nothing to install in the image.
/// </summary>
internal interface IDirectoryClient
{
    Task<DirectoryTestResultDto> TestAsync(DirectoryConfig config, CancellationToken ct);

    /// <summary>The person and their groups if the password is right; null if it is refused or if they are unknown.</summary>
    Task<DirectoryPerson?> AuthenticateAsync(DirectoryConfig config, string login, string password, CancellationToken ct);

    /// <summary>The person and their groups ("Test an account"), without their password; null if they are unknown.</summary>
    Task<DirectoryPerson?> FindAsync(DirectoryConfig config, string login, CancellationToken ct);

    Task<IReadOnlyList<(string Key, string Name)>> SearchGroupsAsync(DirectoryConfig config, string text, CancellationToken ct);
}

internal sealed class DirectoryClient(ISettingsService settings, EndpointUrlRules urls, ILogger<DirectoryClient> logger) : IDirectoryClient
{
    private const int InvalidCredentials = 49;
    private const int SizeLimitExceeded = 4;
    private const int CountLimit = 10000;
    private const int MaxGroups = 500;
    private const int Busy = 51;
    private const int Unavailable = 52;
    private const int OtherError = 80;

    private static readonly string[] _PersonAttributes =
        ["objectGUID", "entryUUID", "sAMAccountName", "uid", "userPrincipalName", "mail", "displayName", "cn", "memberOf", "userAccountControl"];

    private static readonly string[] _GroupAttributes = ["cn"];

    public async Task<DirectoryTestResultDto> TestAsync(DirectoryConfig config, CancellationToken ct)
    {
        var watcher = new CertificateWatcher(config.TrustedCertificates);
        try
        {
            using var connection = await ConnectAsync(config, watcher, ct);
            var people = await ReadOrFailAsync(() => CountAsync(connection, config.BaseDn, SignInRules.PersonClass, ct));
            var groups = await ReadOrFailAsync(() => CountAsync(connection, config.BaseDn, SignInRules.GroupClass, ct));
            return new DirectoryTestResultDto
            {
                Ok = true, PeopleCount = people, GroupCount = groups,
                Message = string.Format(CultureInfo.CurrentCulture, Messages.Connexion_Directory_Joined, Count(people), Count(groups))
            };
        }
        catch (DirectoryUnavailableException ex)
        {
            return watcher.Refusal is { } refusal
                ? new DirectoryTestResultDto
                {
                    Message = refusal.Message, UntrustedIssuer = refusal.Issuer, UntrustedNotAfter = refusal.NotAfter, UntrustedCertificatePem = refusal.Pem
                }
                : new DirectoryTestResultDto { Message = ex.Message };
        }
    }

    public async Task<DirectoryPerson?> AuthenticateAsync(DirectoryConfig config, string login, string password, CancellationToken ct)
    {
        // An empty password would make an anonymous bind, accepted by many directories: refused by default.
        if (string.IsNullOrEmpty(password) || string.IsNullOrWhiteSpace(login))
            return null;
        var watcher = new CertificateWatcher(config.TrustedCertificates);
        using var connection = await ConnectAsync(config, watcher, ct);
        var person = await ReadOrFailAsync(() => FindPersonAsync(connection, config, login, ct));
        if (person is null)
            return null;
        try
        {
            await connection.BindAsync(person.Dn, password, ct);
        }
        catch (LdapException ex) when (RefusesPerson(ex.ResultCode))
        {
            return null;
        }
        catch (LdapException ex)
        {
            throw new DirectoryUnavailableException(string.Format(CultureInfo.CurrentCulture, Messages.Connexion_Directory_Refused, ex.ResultCodeToString(CultureInfo.InvariantCulture)), ex);
        }

        return person;
    }

    /// <summary>
    ///     Did the directory judge the person (wrong password, account locked, expired or restricted)? Then the sign-in is refused; otherwise the
    ///     directory itself failed: busy (51), unavailable (52), and codes of the LDAP library from 80 on (cut, timeout, unreadable response).
    /// </summary>
    internal static bool RefusesPerson(int resultCode) => resultCode is not (Busy or Unavailable) and < OtherError;

    public async Task<DirectoryPerson?> FindAsync(DirectoryConfig config, string login, CancellationToken ct)
    {
        var watcher = new CertificateWatcher(config.TrustedCertificates);
        using var connection = await ConnectAsync(config, watcher, ct);
        return await ReadOrFailAsync(() => FindPersonAsync(connection, config, login, ct));
    }

    public async Task<IReadOnlyList<(string Key, string Name)>> SearchGroupsAsync(DirectoryConfig config, string text, CancellationToken ct)
    {
        var watcher = new CertificateWatcher(config.TrustedCertificates);
        using var connection = await ConnectAsync(config, watcher, ct);
        var entries = await ReadOrFailAsync(() => SearchAsync(connection, config.BaseDn, SignInRules.GroupSearchFilter(text), _GroupAttributes, 20, ct));
        return entries.Select(e => (SignInRules.GroupKey(null, SignInRules.DirectorySource, e.Dn), Name(e))).ToList();
    }

    // ------------------------------------------------------------------------------------------- Outils

    private const int NoSuchObject = 32;
    private const int InsufficientAccess = 50;

    /// <summary>Search refused by the directory (base missing or unreadable for the read account): a clear sentence, not a 500 error.</summary>
    private static async Task<T> ReadOrFailAsync<T>(Func<Task<T>> read)
    {
        try
        {
            return await read();
        }
        catch (LdapException ex) when (ex.ResultCode is NoSuchObject or InsufficientAccess)
        {
            throw new DirectoryUnavailableException(Messages.Connexion_Directory_BaseNotFound, ex);
        }
        catch (LdapException ex)
        {
            throw new DirectoryUnavailableException(string.Format(CultureInfo.CurrentCulture, Messages.Connexion_Directory_Refused, ex.ResultCodeToString(CultureInfo.InvariantCulture)), ex);
        }
    }

    /// <summary>First reachable server (then the backup one), encrypted, bound with the read account.</summary>
    private async Task<LdapConnection> ConnectAsync(DirectoryConfig config, CertificateWatcher watcher, CancellationToken ct)
    {
        var timeout = TimeSpan.FromSeconds(settings.GetInteger(ConnexionSettings.ProviderTimeoutSeconds));
        Exception? last = null;
        DirectoryServer? lastServer = null;
        foreach (var server in config.Servers)
        {
            lastServer = server;
            // Immediate refusal (name that first gives an unreachable IPv6 address): new attempt in IPv4 only; a timeout is not
            // retried, the backup server takes over.
            foreach (var ipv4Only in new[] { false, true })
            {
                var (connection, error) = await TryConnectAsync(config, server, ipv4Only, watcher, timeout, ct);
                if (connection is not null)
                    return connection;
                last = error;
                if (watcher.Refusal is not null)
                    throw new DirectoryUnavailableException(watcher.Refusal.Message, last);
                if (error is not SocketException)
                    break;
            }
        }

        var hosts = string.Join(", ", config.Servers.Select(s => s.Host));
        throw new DirectoryUnavailableException(UnreachableReason(last, lastServer?.Port ?? 636, (int)timeout.TotalSeconds) is { } reason
            ? string.Format(CultureInfo.CurrentCulture, Messages.Connexion_Directory_UnreachableBecause, hosts, reason)
            : string.Format(CultureInfo.CurrentCulture, Messages.Connexion_Directory_Unreachable, hosts), last);
    }

    /// <summary>
    ///     Why the directory does not answer, in plain terms (unknown name, closed port, no response within N s, no route); null if unknown.
    ///     <paramref name="timeoutSeconds" />: the expected delay, stated with the refusal (0: "timed out").
    /// </summary>
    internal static string? UnreachableReason(Exception? error, int port, int timeoutSeconds = 0) => error switch
    {
        SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain } => Messages.Connexion_Directory_Reason_UnknownName,
        SocketException { SocketErrorCode: SocketError.ConnectionRefused } => string.Format(CultureInfo.CurrentCulture, Messages.Connexion_Directory_Reason_PortClosed, port),
        SocketException { SocketErrorCode: SocketError.TimedOut } or OperationCanceledException or TimeoutException => timeoutSeconds > 0
            ? string.Format(CultureInfo.CurrentCulture, Messages.Connexion_Directory_Reason_TimeoutAfter, timeoutSeconds)
            : Messages.Connexion_Directory_Reason_Timeout,
        SocketException { SocketErrorCode: SocketError.NetworkUnreachable or SocketError.HostUnreachable } => Messages.Connexion_Directory_Reason_NoRoute,
        { InnerException: { } inner } => UnreachableReason(inner, port, timeoutSeconds),
        _ => null
    };

    /// <summary>Encrypted connection to the server, with the read account; null and the error if it does not answer.</summary>
    private async Task<(LdapConnection? Connection, Exception? Error)> TryConnectAsync(DirectoryConfig config, DirectoryServer server, bool ipv4Only,
        CertificateWatcher watcher, TimeSpan timeout, CancellationToken ct)
    {
        var options = new LdapConnectionOptions().ConfigureRemoteCertificateValidationCallback(watcher.Validate);
        options = options.ConfigureIpAddressFilter(ip => (!ipv4Only || ip.AddressFamily == AddressFamily.InterNetwork) && urls.IsAllowed(ip));
        if (server.Ldaps)
            options = options.UseSsl();
        var connection = new LdapConnection(options) { ConnectionTimeout = (int)timeout.TotalMilliseconds };
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var started = Stopwatch.GetTimestamp();
        try
        {
            timer.CancelAfter(timeout);
            await urls.EnsureHostAllowedAsync(server.Host, timer.Token);
            await connection.ConnectAsync(server.Host, server.Port, timer.Token);
            if (!server.Ldaps)
                await connection.StartTlsAsync(timer.Token);
            await connection.BindAsync(config.BindUser, config.Password, timer.Token);
            return (connection, null);
        }
        catch (LdapException ex) when (ex.ResultCode == InvalidCredentials)
        {
            connection.Dispose();
            throw new DirectoryUnavailableException(Messages.Connexion_Directory_BindRefused, ex);
        }
        catch (ApiException ex)
        {
            // Name that now leads to this machine or its link-local network: the read account does not go there.
            connection.Dispose();
            logger.LogWarning("Annuaire {Host}:{Port} non contacté : {Error}", server.Host, server.Port, ex.Message);
            return (null, new DirectoryUnavailableException(ex.Message, ex));
        }
        catch (Exception ex) when (ex is LdapException or IOException or SocketException or System.Security.Authentication.AuthenticationException
                                       or OperationCanceledException && !ct.IsCancellationRequested)
        {
            connection.Dispose();
            // Silent address: the timeout of the LDAP library (the same) or ours cut it off, with no network error to say so.
            var silent = timer.IsCancellationRequested || Stopwatch.GetElapsedTime(started) >= timeout * 0.9;
            var error = ex.InnerException is SocketException socket ? socket : silent ? new TimeoutException(ex.Message, ex) : ex;
            // Immediate refusal of a first address (IPv6): retried in IPv4, not a warning.
            logger.Log(!ipv4Only && error is SocketException ? LogLevel.Debug : LogLevel.Warning, "Annuaire {Host}:{Port} injoignable{Family} : {Error}",
                server.Host, server.Port, ipv4Only ? " (IPv4)" : "", ex.Message);
            return (null, error);
        }
    }

    private static async Task<DirectoryPerson?> FindPersonAsync(LdapConnection connection, DirectoryConfig config, string login, CancellationToken ct)
    {
        var found = await SearchAsync(connection, config.BaseDn, SignInRules.PersonFilter(config.LoginWith, login, config.UserFilter), _PersonAttributes, 2, ct);
        // Two people for the same identifier: refuse rather than guess which one.
        if (found.Count != 1)
            return null;
        var entry = found[0];
        var uid = Value(entry, "sAMAccountName") ?? Value(entry, "uid");
        var groups = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dn in Values(entry, "memberOf"))
            groups.TryAdd(dn, SignInRules.CommonName(dn));
        var (members, complete) = await MemberGroupsAsync(connection, config.BaseDn, entry.Dn, uid, ct);
        foreach (var group in members)
            groups.TryAdd(group.Dn, Name(group));

        var objectId = SignInRules.ObjectGuid(entry.GetBytesValueOrDefault("objectGUID", null!)) ?? Value(entry, "entryUUID");
        var mail = Value(entry, "mail") ?? Value(entry, "userPrincipalName");
        return new DirectoryPerson(entry.Dn, SignInRules.DirectoryPrincipal(objectId, entry.Dn), uid ?? mail ?? login.Trim(),
            Value(entry, "displayName") ?? Value(entry, "cn") ?? uid ?? login.Trim(), Value(entry, "mail"),
            groups.Select(g => (SignInRules.GroupKey(null, SignInRules.DirectorySource, g.Key), g.Value)).ToList())
        {
            Disabled = SignInRules.AccountDisabled(Value(entry, "userAccountControl")),
            GroupsComplete = complete
        };
    }

    /// <summary>The person's groups: Active Directory nested groups ("in chain" rule), otherwise direct membership (OpenLDAP); false if some may be missing.</summary>
    private static async Task<(IReadOnlyList<LdapEntry> Groups, bool Complete)> MemberGroupsAsync(LdapConnection connection, string baseDn, string dn, string? uid, CancellationToken ct)
    {
        var complete = true;
        try
        {
            var nested = await SearchAsync(connection, baseDn, $"(&{SignInRules.GroupClass}(member:1.2.840.113556.1.4.1941:={SignInRules.EscapeFilter(dn)}))",
                _GroupAttributes, MaxGroups, ct);
            // OpenLDAP ignores the Active Directory rule (no result, no error): direct membership then.
            if (nested.Count > 0)
                return (nested, nested.Count < MaxGroups);
        }
        catch (LdapException ex)
        {
            // Rule refused by the directory: direct membership. Directory busy or cut: the nested groups are missing.
            complete = RefusesPerson(ex.ResultCode);
        }

        var direct = await SearchAsync(connection, baseDn, SignInRules.MemberGroupsFilter(dn, uid), _GroupAttributes, MaxGroups, ct);
        return (direct, complete && direct.Count < MaxGroups);
    }

    private static async Task<List<LdapEntry>> SearchAsync(LdapConnection connection, string baseDn, string filter, string[] attributes, int max, CancellationToken ct)
    {
        var constraints = new LdapSearchConstraints { MaxResults = max };
        var results = await connection.SearchAsync(baseDn, LdapConnection.ScopeSub, filter, attributes, false, constraints, ct);
        var entries = new List<LdapEntry>();
        try
        {
            while (await results.HasMoreAsync(ct))
            {
                try
                {
                    entries.Add(await results.NextAsync(ct));
                }
                catch (LdapReferralException)
                {
                    // Referral to another directory (forest): ignored.
                }
            }
        }
        catch (LdapException ex) when (ex.ResultCode == SizeLimitExceeded)
        {
            // More results than requested: those received are enough.
        }

        return entries;
    }

    private static async Task<int> CountAsync(LdapConnection connection, string baseDn, string filter, CancellationToken ct) =>
        (await SearchAsync(connection, baseDn, filter, [LdapConnection.NoAttrs], CountLimit, ct)).Count;

    private static string Count(int value) => value >= CountLimit ? $"{CountLimit}+" : value.ToString(CultureInfo.CurrentCulture);

    private static string Name(LdapEntry entry) => Value(entry, "cn") ?? SignInRules.CommonName(entry.Dn);

    private static string? Value(LdapEntry entry, string attribute) =>
        entry.GetAttributeSet().ContainsKey(attribute) && entry.Get(attribute).StringValue is { Length: > 0 } value ? value : null;

    private static IEnumerable<string> Values(LdapEntry entry, string attribute) =>
        entry.GetAttributeSet().ContainsKey(attribute) ? entry.Get(attribute).StringValueArray : [];

    /// <summary>Refusal of the server certificate: the sentence to display, and the authority to trust, if the server sent it.</summary>
    internal sealed record CertificateRefusal(string Message, string? Issuer, DateTimeOffset? NotAfter, string? Pem);

    /// <summary>
    ///     Checks the server certificate: the system one, or a chain that goes through an authority added to the trust (certificate
    ///     dates valid, server name correct); otherwise describes the refusal.
    /// </summary>
    internal sealed class CertificateWatcher(string? trustedPem)
    {
        private readonly HashSet<string> _Trusted = CaCertificatePem.Describe(trustedPem).Select(c => c.Fingerprint).ToHashSet(StringComparer.OrdinalIgnoreCase);

        private readonly X509Certificate2Collection _Pinned = CaCertificatePem.TryRead(trustedPem, out var pinned, out _) ? pinned : [];

        public CertificateRefusal? Refusal { get; private set; }

        public bool Validate(object? sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
        {
            _ = sender;
            if (errors == SslPolicyErrors.None)
                return true;
            if (certificate is null)
            {
                Refusal = new CertificateRefusal(Messages.Connexion_Directory_NoCertificate, null, null, null);
                return false;
            }

            using var leaf = new X509Certificate2(certificate);
            if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
            {
                Refusal = new CertificateRefusal(string.Format(CultureInfo.CurrentCulture, Messages.Connexion_Directory_NameMismatch, leaf.GetNameInfo(X509NameType.DnsName, false)),
                    null, null, null);
                return false;
            }

            var elements = chain?.ChainElements.Select(e => e.Certificate).ToList() ?? [leaf];
            var now = DateTime.Now;
            // Trust: the server certificate itself, or a chain SIGNED up to an added authority (its mere presence in the chain
            // sent proves nothing: a third party can attach it to a certificate they made themselves).
            if (_Trusted.Count > 0 && now >= leaf.NotBefore && now <= leaf.NotAfter
                && (_Trusted.Contains(CaCertificatePem.Fingerprint(leaf)) || TlsTrust.ChainsToPinnedCa(leaf, TlsTrust.Presented(chain), _Pinned)))
                return true;

            var top = elements[^1];
            var authority = CaCertificatePem.IsAuthority(top) ? top : null;
            var issuer = authority is not null ? authority.GetNameInfo(X509NameType.SimpleName, false) : leaf.GetNameInfo(X509NameType.SimpleName, true);
            Refusal = new CertificateRefusal(
                now > leaf.NotAfter
                    ? string.Format(CultureInfo.CurrentCulture, Messages.Connexion_Directory_Expired, leaf.NotAfter.ToString("d", CultureInfo.CurrentCulture))
                    : string.Format(CultureInfo.CurrentCulture, Messages.Connexion_Directory_Untrusted, issuer),
                issuer, authority is null ? null : new DateTimeOffset(authority.NotAfter.ToUniversalTime(), TimeSpan.Zero), authority?.ExportCertificatePem());
            return false;
        }
    }
}
