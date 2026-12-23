using System.Collections.Concurrent;
using Entities.Settings;

namespace Entities.Services;

/// <summary>
///     Anti-bruteforce for local accounts: after <see cref="MaxFailures" /> failures for the same account, or <see cref="IpMaxFailures" />
///     from the same IP address (separate threshold, never lower than that of an account: an address shared behind a NAT does not block
///     everyone at the first faulty account), any attempt is refused for <see cref="LockDuration" /> (even with the right
///     password). State in memory. Thresholds and duration adjustable (Settings › Security, <see cref="Configure(int, TimeSpan, int?)" />),
///     5 failures per account, 20 per address and 5 minutes by default. Address threshold at 0: only the account locks (testers behind a
///     same proxy); the account counter itself is never turned off. A lockout is never extended by attempts made while
///     it is running: locking someone else's account remotely only lasts one "Lockout duration" at a time.
///     Unknown IP address (null or empty: proxy that does not forward it, request without a connection): only the account counter applies.
///     A counter shared by all unknown addresses would let a single person block the login of all the others (denial of
///     service); each account remains protected by its own.
///     Memory bounded against anonymous login: identifier cut to <see cref="MaxUserLength" /> characters, and expired counters
///     (lockout over, or last failure older than <see cref="LockDuration" />) forgotten beyond <see cref="PurgeAbove" /> counters.
/// </summary>
public sealed class LoginThrottle(TimeProvider time)
{
    /// <summary>Failures that lock ("securite.connexion.echecs").</summary>
    public int MaxFailures { get; private set; } = (int)SettingRules.AsInteger(SecuritySettings.LoginMaxFailures, SecuritySettings.LoginMaxFailures.Default);

    /// <summary>
    ///     Failures that block an address, all accounts combined ("securite.connexion.echecs-ip"): at least <see cref="MaxFailures" />,
    ///     or 0: no blocking by address.
    /// </summary>
    public int IpMaxFailures { get; private set; } = Math.Max(
        (int)SettingRules.AsInteger(SecuritySettings.LoginIpMaxFailures, SecuritySettings.LoginIpMaxFailures.Default),
        (int)SettingRules.AsInteger(SecuritySettings.LoginMaxFailures, SecuritySettings.LoginMaxFailures.Default));

    /// <summary>Lockout duration ("securite.connexion.blocage").</summary>
    public TimeSpan LockDuration { get; private set; } =
        TimeSpan.FromMinutes(SettingRules.AsInteger(SecuritySettings.LoginLockMinutes, SecuritySettings.LoginLockMinutes.Default));

    /// <summary>Beyond this, the entered identifier is cut (a valid identifier has at most 50).</summary>
    public const int MaxUserLength = 256;

    /// <summary>Beyond this, expired counters are forgotten on each new failure.</summary>
    public const int PurgeAbove = 10_000;

    private readonly ConcurrentDictionary<string, Entry> _Entries = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Counters kept in memory.</summary>
    public int Count => _Entries.Count;

    /// <summary>
    ///     Identifier as it is checked and counted: invisible characters removed (control, format such as the zero-width space or the
    ///     soft hyphen, which the database collation ignores: otherwise "alice" + an invisible one finds the same account with a
    ///     fresh counter), NFC form, leading and trailing spaces removed, cut to <see cref="MaxUserLength" /> characters.
    /// </summary>
    public static string NormalizeUser(string? user)
    {
        var raw = user ?? "";
        if (raw.Length > MaxUserLength * 4)
            raw = raw[..(MaxUserLength * 4)];
        var kept = new System.Text.StringBuilder(raw.Length);
        foreach (var c in raw)
        {
            if (!Invisible(c))
                kept.Append(c);
        }

        var text = kept.ToString();
        try
        {
            text = text.Normalize(System.Text.NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            // Surrogate half: text kept as is (no account is named that way).
        }

        var trimmed = text.Trim();
        return trimmed.Length > MaxUserLength ? trimmed[..MaxUserLength] : trimmed;
    }

    /// <summary>Character ignored by the case-insensitive collation of the database: control, format, grapheme joiner, variation selector.</summary>
    private static bool Invisible(char c) =>
        char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format
        || c is '\u034F' or (>= '\u180B' and <= '\u180D') or (>= '\uFE00' and <= '\uFE0F');

    /// <summary>
    ///     Thresholds and duration read from Settings: apply to subsequent failures; a lockout already set keeps its end. Bounded to at least
    ///     one failure and one minute; the address threshold never below that of an account, 0 (or less) turns it off (absent: the default).
    /// </summary>
    public void Configure(int maxFailures, TimeSpan lockDuration, int? ipMaxFailures = null)
    {
        MaxFailures = Math.Max(1, maxFailures);
        var ip = ipMaxFailures ?? (int)SettingRules.AsInteger(SecuritySettings.LoginIpMaxFailures, SecuritySettings.LoginIpMaxFailures.Default);
        IpMaxFailures = ip <= 0 ? 0 : Math.Max(MaxFailures, ip);
        LockDuration = lockDuration < TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : lockDuration;
    }

    /// <summary>Threshold and duration as given by these Settings values (key → value; absent or unreadable: the defaults).</summary>
    public void Configure(IReadOnlyDictionary<string, string>? values)
    {
        string Value(SettingDefinition setting) => values is not null && values.TryGetValue(setting.Key, out var value) ? value : setting.Default;
        Configure((int)SettingRules.AsInteger(SecuritySettings.LoginMaxFailures, Value(SecuritySettings.LoginMaxFailures)),
            TimeSpan.FromMinutes(SettingRules.AsInteger(SecuritySettings.LoginLockMinutes, Value(SecuritySettings.LoginLockMinutes))),
            (int)SettingRules.AsInteger(SecuritySettings.LoginIpMaxFailures, Value(SecuritySettings.LoginIpMaxFailures)));
    }

    /// <summary>End of the lockout if the account or address is locked, otherwise null.</summary>
    public DateTimeOffset? LockedUntil(string user, string? ip) => Lock(user, ip)?.Until;

    /// <summary>
    ///     Current lockout and its cause, otherwise null: <see cref="LoginLock.ByAddress" /> when the address is blocked (changing account
    ///     does not help, the message says so), otherwise the account.
    /// </summary>
    public LoginLock? Lock(string user, string? ip)
    {
        var now = time.GetUtcNow();
        DateTimeOffset? Active(string key) => _Entries.TryGetValue(key, out var e) && e.LockedUntil > now ? e.LockedUntil : null;
        var keys = Keys(user, ip);
        var account = Active(keys[0]);
        var address = keys.Length > 1 ? Active(keys[1]) : null;
        if (address is { } byAddress)
            return new LoginLock(account is { } a && a > byAddress ? a : byAddress, true);
        return account is { } byAccount ? new LoginLock(byAccount, false) : null;
    }

    public void RegisterFailure(string user, string? ip)
    {
        var now = time.GetUtcNow();
        if (_Entries.Count >= PurgeAbove)
            Purge(now);
        var lockDuration = LockDuration;
        var keys = Keys(user, ip);
        for (var i = 0; i < keys.Length; i++)
        {
            var maxFailures = i == 0 ? MaxFailures : IpMaxFailures;
            _Entries.AddOrUpdate(keys[i], _ => new Entry(1, maxFailures <= 1 ? now + lockDuration : null, now), (_, e) =>
            {
                // Lockout in progress: neither extended nor recounted (locking an account remotely stays bounded to one duration at a time).
                if (e.LockedUntil is { } running && running > now)
                    return e;
                // Lockout expired, or no failure for one "Lockout duration" (which the purge also forgets): the counter restarts from zero.
                var failures = (e.LockedUntil is { } until && until <= now) || now - e.LastFailure > lockDuration ? 1 : e.Failures + 1;
                return new Entry(failures, failures >= maxFailures ? now + lockDuration : null, now);
            });
        }
    }

    /// <summary>
    ///     Successful login: the account counter restarts from zero, never that of the address: otherwise a person who has an
    ///     account would erase the failures of their address by logging in between two series of attempts on other people's accounts, and the address
    ///     threshold would no longer bound anything. The failures of an address are forgotten by themselves after one "Lockout duration" without failure.
    /// </summary>
    public void RegisterSuccess(string user, string? ip) => _Entries.TryRemove(Keys(user, ip)[0], out _);

    /// <summary>Forgets expired counters: lockout over, or no failure for <see cref="LockDuration" />.</summary>
    private void Purge(DateTimeOffset now)
    {
        foreach (var (key, entry) in _Entries)
        {
            if (entry.LockedUntil is { } until ? until <= now : now - entry.LastFailure > LockDuration)
                _Entries.TryRemove(key, out _);
        }
    }

    /// <summary>Counters concerned: that of the account, and that of the IP address when it is known and its blocking is not turned off.</summary>
    private string[] Keys(string user, string? ip)
    {
        var account = $"u:{NormalizeUser(user)}";
        return string.IsNullOrWhiteSpace(ip) || IpMaxFailures == 0 ? [account] : [account, $"ip:{ip}"];
    }

    private sealed record Entry(int Failures, DateTimeOffset? LockedUntil, DateTimeOffset LastFailure);
}

/// <summary>Login lockout in progress: its end, and whether it comes from the IP address (otherwise from the account).</summary>
public sealed record LoginLock(DateTimeOffset Until, bool ByAddress);
