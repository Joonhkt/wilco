using System.Globalization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>What the lab planner must do with an environment at a given moment.</summary>
[Flags]
public enum LaboScheduledAction
{
    None = 0,

    /// <summary>Evening shutdown (once a day, at the configured time).</summary>
    Shutdown = 1,

    /// <summary>Nightly return to the clean state (once a night, if requested).</summary>
    NightlyReset = 2,

    /// <summary>Expiry date passed: power off and mark expired.</summary>
    Expire = 4,

    /// <summary>Grace period elapsed after expiry: delete.</summary>
    Delete = 8,

    /// <summary>Nightly return whose hour is too long past: noted as passed, never done during the day.</summary>
    MissNightlyReset = 16
}

/// <summary>State of an environment as seen by the planner.</summary>
public sealed record LaboScheduleState(
    LaboState State,
    bool AutoShutdown,
    bool NightlyReset,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? LastAutoShutdownAt,
    DateTimeOffset? LastNightlyResetAt,
    bool AnyRunning,
    DateTimeOffset? ExpiredNoticeAt = null);

/// <summary>Pure cores of the lab: quotas, machine names, planner decisions.</summary>
public static class LaboRules
{
    /// <summary>
    ///     Key of a kept IP address: datacenter, number, node and name; a VM migrated, renamed or recreated under the same number is read again.
    /// </summary>
    public static string AddressKey(string datacenterId, int vmId, string node, string name) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{datacenterId}|{vmId}|{node}|{name}");

    /// <summary>
    ///     The reply of an action (snapshot with RAM, frozen VM) may arrive without an address; a VM that is still running, same
    ///     number and same node, keeps the address already displayed, however long the page has been idle. A stopped or moved VM loses it.
    /// </summary>
    public static LaboEnvironmentDto KeepAddresses(LaboEnvironmentDto? before, LaboEnvironmentDto after)
    {
        ArgumentNullException.ThrowIfNull(after);
        if (before is null || before.Id != after.Id || after.Vms.All(v => v.Ip is not null))
            return after;
        var known = before.Vms.Where(v => v.Ip is not null).ToDictionary(v => v.VmId);
        return after with
        {
            Vms = [.. after.Vms.Select(v => v.Ip is null && v.Status == GuestStatuses.Running && known.TryGetValue(v.VmId, out var old) && old.Node == v.Node
                ? v with { Ip = old.Ip } : v)]
        };
    }

    public const string CleanSnapshot = "etat-propre";
    public const string PersonalPrefix = "perso-";

    /// <summary>Proxmox tag set on each lab VM.</summary>
    public const string Tag = "labo";

    /// <summary>
    ///     Name of a snapshot as it is displayed: on a lab VM ("labo" tag), the personal snapshot "perso-x" is called "x",
    ///     as in the list of the environment page. Any other snapshot keeps its name.
    /// </summary>
    public static string ShownSnapshotName(string snapshot, IEnumerable<string>? guestTags) =>
        snapshot.Length > PersonalPrefix.Length && snapshot.StartsWith(PersonalPrefix, StringComparison.Ordinal)
        && guestTags is not null && guestTags.Contains(Tag, StringComparer.OrdinalIgnoreCase)
            ? snapshot[PersonalPrefix.Length..]
            : snapshot;

    /// <summary>
    ///     Widest quota among those of the profiles of the person (a consultant who is also a developer keeps the best of both);
    ///     null if none of their profiles has a quota (no lab).
    /// </summary>
    public static LaboQuotaDto? EffectiveQuota(IEnumerable<LaboQuotaDto> quotas, IEnumerable<string> profiles)
    {
        var mine = quotas.Where(q => profiles.Contains(q.Profile)).ToList();
        return mine.Count == 0
            ? null
            : new LaboQuotaDto
            {
                Profile = string.Join(",", mine.Select(q => q.Profile)),
                MaxEnvironments = mine.Max(q => q.MaxEnvironments),
                MaxMemoryMb = mine.Max(q => q.MaxMemoryMb),
                MaxDays = mine.Max(q => q.MaxDays)
            };
    }

    /// <summary>
    ///     Configured quotas, plus the default quota (<paramref name="unset" />, marked <see cref="LaboQuotaDto.IsDefault" />) for each
    ///     lab role that does not have one: a configured quota always prevails, even at 0. Configured roles keep their order, the others follow.
    /// </summary>
    /// <param name="quotas">Configured quotas (one per role).</param>
    /// <param name="laboRoles">Roles that give "Use the lab" (built-in and custom).</param>
    /// <param name="unset">Values of the "Default quota of a role without a set quota" parameters.</param>
    public static IReadOnlyList<LaboQuotaDto> WithDefaults(IReadOnlyList<LaboQuotaDto> quotas, IEnumerable<string> laboRoles, LaboQuotaDto unset)
    {
        var set = quotas.Select(q => q.Profile).ToHashSet(StringComparer.Ordinal);
        return
        [
            .. quotas.Select(q => q with { IsDefault = false }),
            .. laboRoles.Distinct(StringComparer.Ordinal).Where(r => !set.Contains(r)).Select(r => unset with { Profile = r, RoleName = null, IsDefault = true })
        ];
    }

    /// <summary>Error message if the creation exceeds the quota, otherwise null. Deleted environments do not count.</summary>
    public static string? CheckQuota(LaboQuotaDto quota, int usedEnvironments, long usedMemoryMb, long newMemoryMb, int days)
    {
        // A model bigger than the whole quota will never fit: say so, rather than "delete an environment".
        if (newMemoryMb > quota.MaxMemoryMb)
            return string.Format(CultureInfo.CurrentCulture, Messages.Error_Labo_ModelTooLarge, newMemoryMb / 1024.0, quota.MaxMemoryMb / 1024.0);
        if (usedEnvironments + 1 > quota.MaxEnvironments)
            return string.Format(CultureInfo.CurrentCulture, Messages.Error_Labo_QuotaEnvironments, quota.MaxEnvironments);
        if (usedMemoryMb + newMemoryMb > quota.MaxMemoryMb)
        {
            return string.Format(CultureInfo.CurrentCulture, Messages.Error_Labo_QuotaMemory, newMemoryMb / 1024.0,
                Math.Max(0, quota.MaxMemoryMb - usedMemoryMb) / 1024.0);
        }

        return days < 1 || days > quota.MaxDays ? string.Format(CultureInfo.CurrentCulture, Messages.Error_Labo_QuotaDays, quota.MaxDays) : null;
    }

    /// <summary>
    ///     Name of a lab VM, which also serves as the Windows machine name (cloudbase-init): 15 characters at most, letters, digits
    ///     and hyphens. Initials of the owner (3), name of the environment (all the room left), number of the VM.
    /// </summary>
    public static string VmName(string ownerName, string environment, int index) => VmName(ownerName, environment, index, 1);

    /// <summary>
    ///     Names of the <paramref name="count" /> VMs of a new environment, free on the lab network (Windows machine name):
    ///     those of <see cref="VmName(string, string, int)" />, or, if one is already taken ("combo-sso" and "combo-sso2", two "ab"),
    ///     a number after the environment name: ab-combo-1 → ab-combo2-1.
    /// </summary>
    /// <param name="ownerName">Name of the owner (initials).</param>
    /// <param name="environment">Name of the environment.</param>
    /// <param name="count">Number of VMs.</param>
    /// <param name="taken">Names already used (to be compared ignoring case, like Windows).</param>
    public static IReadOnlyList<string> VmNames(string ownerName, string environment, int count, IReadOnlySet<string> taken) =>
        VmNames(ownerName, environment, count, taken, null);

    /// <summary>
    ///     Like <see cref="VmNames(string, string, int, IReadOnlySet{string})" />, with the prefix of the person given by
    ///     <see cref="OwnerPrefix" /> ("ab", or "ab2" if another "A. B." already has their own); null: the initials alone.
    /// </summary>
    public static IReadOnlyList<string> VmNames(string ownerName, string environment, int count, IReadOnlySet<string> taken, string? prefix)
    {
        // Each variant gives names different from the previous ones: at most taken.Count + 1 attempts.
        for (var variant = 1;; variant++)
        {
            var names = Enumerable.Range(1, count).Select(index => VmName(ownerName, environment, index, variant, prefix)).ToList();
            if (!names.Any(taken.Contains))
                return names;
        }
    }

    /// <summary>Maximum number of VMs in the name preview (a model counts a few).</summary>
    public const int MaxPreviewVms = 20;

    /// <summary>Is the environment name cut in the VM names (15 characters at most)? The window says so under the Name field.</summary>
    public static bool NameIsCut(string ownerName, string environment) =>
        !VmName(ownerName, environment, 1).Contains(EnvironmentPart(environment), StringComparison.Ordinal);

    /// <summary>Initials of the person for the name of their VMs: those used everywhere else (PersonInitials), in lowercase without accents; "lab" without any letter.</summary>
    private static string Initials(string ownerName)
    {
        // ASCII only: "ø", "ß" remain after Ascii() and Proxmox refuses the name ("sø-demo-1").
        var initials = new string([.. Ascii(PersonInitials.Of(ownerName)).ToLowerInvariant().Where(char.IsAsciiLetterOrDigit)]);
        return initials.Length == 0 ? "lab" : initials;
    }

    /// <summary>
    ///     Prefix of the VMs of a person, unique: their initials, or initials + number ("ab2") when another one already has the same (two "T. T.").
    ///     A prefix that the person already uses never changes; the first one to arrive keeps the initials alone.
    /// </summary>
    /// <param name="ownerName">Name of the person.</param>
    /// <param name="ownPrefixes">Prefixes of their existing VMs (before the first hyphen).</param>
    /// <param name="otherPrefixes">Prefixes of the existing VMs of the other people.</param>
    public static string OwnerPrefix(string ownerName, IEnumerable<string> ownPrefixes, IEnumerable<string> otherPrefixes)
    {
        var initials = Initials(ownerName);
        var own = ownPrefixes.Where(p => IsVariantOf(p, initials)).ToList();
        if (own.Count > 0)
            return own.Contains(initials, StringComparer.OrdinalIgnoreCase) ? initials : own.Order(StringComparer.Ordinal).First();
        var others = otherPrefixes.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidate = initials;
        for (var number = 2; others.Contains(candidate); number++)
            candidate = initials + number.ToString(CultureInfo.InvariantCulture);
        return candidate;
    }

    private static bool IsVariantOf(string prefix, string initials) =>
        prefix.StartsWith(initials, StringComparison.OrdinalIgnoreCase) && prefix.Skip(initials.Length).All(char.IsDigit);

    private static string VmName(string ownerName, string environment, int index, int variant, string? prefix = null)
    {
        var initials = prefix is { Length: > 0 } ? prefix : Initials(ownerName);
        var suffix = index.ToString(CultureInfo.InvariantCulture);
        var mark = variant > 1 ? variant.ToString(CultureInfo.InvariantCulture) : "";
        // 15 characters at most (NetBIOS name): initials-environment[number]-index. The hyphens of the name stay ("alma9-1"
        // gives "cl-alma9-1-1", not "cl-alma91-1"); a word cut along the way is removed if a whole word remains.
        // The environment takes all the free room: "essai-php8" gives "de-essai-php8-1", not "de-essai-1".
        var env = EnvironmentPart(environment);
        var room = Math.Clamp(15 - initials.Length - suffix.Length - 2 - mark.Length, 0, env.Length);
        var cut = env[..room];
        if (room < env.Length && env[room] != '-' && cut.LastIndexOf('-') is > 0 and var hyphen)
            cut = cut[..hyphen];
        cut = cut.TrimEnd('-');
        // Variant stuck to a name that ends with a digit ("alma9-1" + 2 = "alma9-12"): separated by a hyphen ("alma9-1-2"), 15 characters
        // at most, even if it means shortening the name.
        if (mark.Length > 0 && cut.Length > 0 && char.IsDigit(cut[^1]))
        {
            mark = "-" + mark;
            if (initials.Length + cut.Length + mark.Length + suffix.Length + 2 > 15)
                cut = cut[..^1].TrimEnd('-');
        }

        return $"{initials}-{cut}{mark}-{suffix}";
    }

    /// <summary>Environment name in lowercase without accents: letters, digits and single hyphens, without a trailing hyphen.</summary>
    private static string EnvironmentPart(string environment)
    {
        var text = new string([.. Ascii(environment).ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')]);
        while (text.Contains("--", StringComparison.Ordinal))
            text = text.Replace("--", "-", StringComparison.Ordinal);
        return text.Trim('-');
    }

    /// <summary>
    ///     Name suggested for a new environment: the first word of the model or of the template (without "tpl"), in lowercase without accents,
    ///     followed by the first free number among the environments of the person ("Combo client / server" → "combo", then "combo-2").
    /// </summary>
    /// <summary>Linux template (Proxmox OS type l24, l26): its VM is reached by SSH, with the keys set by cloud-init.</summary>
    public static bool IsLinux(string? osType) => osType is { Length: > 1 } && osType[0] == 'l' && char.IsDigit(osType[1]);

    /// <summary>
    ///     SSH account of a lab Linux VM: that of the template (ciuser) if it has one, otherwise that of the Settings ("Cloud-init: proposed
    ///     user"); an AlmaLinux template thus keeps its account instead of announcing "debian".
    /// </summary>
    public static string LinuxUser(string? templateUser, string fallback) =>
        string.IsNullOrWhiteSpace(templateUser) ? fallback : templateUser.Trim();

    /// <summary>Connection command of a Linux VM ("ssh debian@10.0.140.12"); null without an account or without an address.</summary>
    public static string? SshCommand(string? user, string? ip) =>
        string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(ip) ? null : $"ssh {user}@{ip}";

    /// <summary>
    ///     Ansible inventory (YAML) of the powered-on Linux VMs of an environment: name, <c>ansible_host</c>, <c>ansible_user</c>;
    ///     a VM without an SSH account (Windows) or without an address is not in it. Null if there is none.
    /// </summary>
    public static string? AnsibleInventory(IEnumerable<(string Name, string? Ip, string? SshUser)> vms)
    {
        var lines = vms.Where(v => !string.IsNullOrWhiteSpace(v.SshUser) && !string.IsNullOrWhiteSpace(v.Ip) && !string.IsNullOrWhiteSpace(v.Name))
            .SelectMany(v => new[] { $"    {v.Name.Trim()}:", $"      ansible_host: {v.Ip!.Trim()}", $"      ansible_user: {v.SshUser!.Trim()}" }).ToList();
        return lines.Count == 0 ? null : "all:\n  hosts:\n" + string.Join('\n', lines) + "\n";
    }

    /// <summary>S, M, L sizes of a single VM, from the Settings (RAM in GB).</summary>
    public static IReadOnlyList<LaboSizeDto> Sizes(int smallCores, int smallGb, int mediumCores, int mediumGb, int largeCores, int largeGb) =>
    [
        new(LaboSize.Small, "S", smallCores, smallGb * 1024L),
        new(LaboSize.Medium, "M", mediumCores, mediumGb * 1024L),
        new(LaboSize.Large, "L", largeCores, largeGb * 1024L)
    ];

    /// <summary>Retained size for a single VM; null for that of the template.</summary>
    public static LaboSizeDto? Size(IReadOnlyList<LaboSizeDto> sizes, LaboSize size) =>
        size == LaboSize.Template ? null : sizes.FirstOrDefault(s => s.Size == size);

    /// <summary>The name is already that of an environment of the person (other than the one the creation replaces): same rule as the API, said at input.</summary>
    public static bool NameTaken(IEnumerable<string> names, string name, string? replacedName = null)
    {
        ArgumentNullException.ThrowIfNull(names);
        return !string.IsNullOrWhiteSpace(name) && names.Any(n => string.Equals(n, name, StringComparison.Ordinal) && !string.Equals(n, replacedName, StringComparison.Ordinal));
    }

    /// <summary>Typed name, cleaned: spaces removed and lowercase (the name only counts lowercase letters, digits and hyphens).</summary>
    public static string NormalizeName(string? name) => (name ?? "").Trim().ToLowerInvariant();

    public static string SuggestName(string source, IEnumerable<string> taken)
    {
        ArgumentNullException.ThrowIfNull(taken);
        var words = new string([.. Ascii(source ?? "").ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : ' ')])
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var stem = words.FirstOrDefault(w => w != "tpl") ?? "env";
        stem = stem[..Math.Min(stem.Length, 20)];
        var used = taken.ToHashSet(StringComparer.OrdinalIgnoreCase);
        // A single number in the VM names: "alma9" gives "tx-alma9-1", no longer "tx-alma9-1-1"; the number only appears on a duplicate.
        for (var n = 1;; n++)
        {
            var name = n == 1 ? stem : string.Create(CultureInfo.InvariantCulture, $"{stem}-{n}");
            if (!used.Contains(name))
                return name;
        }
    }

    /// <summary>Cap of the personal SSH keys of a person reached ("labo.cles.perso-max"): one more is refused.</summary>
    public static bool TooManyKeys(int stored, int max) => stored >= Math.Max(1, max);

    /// <summary>Scheduled deletion to be run: never tried, or last (failed) attempt older than the retry delay.</summary>
    public static bool DeletionDue(DateTimeOffset? lastAttempt, DateTimeOffset now, TimeSpan retryAfter) =>
        lastAttempt is not { } last || now - last >= retryAfter;

    /// <summary>
    ///     Decisions of the planner. Each daily event only triggers once (an environment powered on again at 21:00 is not
    ///     powered off again before the next evening). <paramref name="now" /> is the local time of the lab, in <paramref name="zone" /> (that of the
    ///     server by default).
    /// </summary>
    public static LaboScheduledAction Decide(DateTimeOffset now, LaboSettingsDto settings, LaboScheduleState env, TimeZoneInfo? zone = null)
    {
        if (env.State is LaboState.Creating or LaboState.Deleting)
            return LaboScheduledAction.None;

        // A failed environment is never powered off nor reset, but does not keep its VM, its RAM and its quota beyond its date + grace period.
        // The days of grace are promised by the notice of expiry, failed or not: as long as it has not left, nothing is deleted.
        if (env.State is LaboState.Expired or LaboState.Failed)
            return env.ExpiredNoticeAt is { } notice && now >= LaboLifetime.DeleteAt(env.ExpiresAt, notice, settings.GraceDays)
                ? LaboScheduledAction.Delete
                : LaboScheduledAction.None;
        if (now >= env.ExpiresAt)
            return LaboScheduledAction.Expire;

        var actions = LaboScheduledAction.None;
        if (env.AutoShutdown && env.AnyRunning && Lateness(now, settings.ShutdownHour, env.LastAutoShutdownAt, zone) is not null)
            actions |= LaboScheduledAction.Shutdown;

        // wilco stopped at that hour, hour changed, environment extended: the return would erase the work of the day.
        if (env.NightlyReset && Lateness(now, settings.NightlyResetHour, env.LastNightlyResetAt, zone) is { } late)
            actions |= late <= _MaxResetLateness ? LaboScheduledAction.NightlyReset : LaboScheduledAction.MissNightlyReset;

        return actions;
    }

    /// <summary>Beyond this delay, the return of the night is noted as passed instead of being done.</summary>
    private static readonly TimeSpan _MaxResetLateness = TimeSpan.FromHours(1);

    /// <summary>
    ///     Time since today's <paramref name="hour" />, null if it has not come or if <paramref name="last" /> is already of today. Read on the clock of
    ///     the wall: an hour that exists twice (change to winter time) counts once, one that does not exist is the next one.
    /// </summary>
    private static TimeSpan? Lateness(DateTimeOffset now, int hour, DateTimeOffset? last, TimeZoneInfo? zone)
    {
        zone ??= TimeZoneInfo.Local;
        var sameZone = zone.GetUtcOffset(now) == now.Offset;
        var due = now.Date.AddHours(hour);
        if (sameZone && zone.IsInvalidTime(due))
            due = due.AddHours(1);
        if (now.DateTime < due)
            return null;
        return last is { } done && (sameZone ? TimeZoneInfo.ConvertTime(done, zone) : done.ToOffset(now.Offset)).DateTime >= due ? null : now.DateTime - due;
    }

    /// <summary>
    ///     Environment left "being created" or "being deleted" by a stopped process (API restart in the middle of an operation):
    ///     no job of this process moves it forward. An environment being created added since startup (its job is about to start) is not one.
    /// </summary>
    /// <param name="state">Recorded state.</param>
    /// <param name="jobRunning">Its job is running in this process.</param>
    /// <param name="createdAt">Creation of the environment.</param>
    /// <param name="processStartedAt">Start of this process.</param>
    public static bool Interrupted(LaboState state, bool jobRunning, DateTimeOffset createdAt, DateTimeOffset processStartedAt) =>
        !jobRunning && (state == LaboState.Deleting || (state == LaboState.Creating && createdAt < processStartedAt));

    /// <summary>Status of a VM of the environment missing from the datacenter (deleted by hand, number reused).</summary>
    public const string AbsentVmStatus = "absente";

    /// <summary>
    ///     Days left before expiry, in calendar days of <paramref name="zone" /> (local time zone by default): 0 on the very day
    ///     of the deadline, whatever the time; 0 too if it has passed.
    /// </summary>
    public static int DaysLeft(DateTimeOffset now, DateTimeOffset expiresAt, TimeZoneInfo? zone = null)
    {
        if (expiresAt <= now)
            return 0;
        zone ??= TimeZoneInfo.Local;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var last = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(expiresAt, zone).DateTime);
        return Math.Max(0, last.DayNumber - today.DayNumber);
    }

    /// <summary>
    ///     Keep the already displayed page when reading it again fails: only an absence or a refusal (404, 403, 401) removes it; a network
    ///     outage, a timeout or a server error leave the display and show the error separately.
    /// </summary>
    public static bool KeepsEnvironmentOnError(string? errorCode) =>
        errorCode is not (ApiErrorCodes.NotFound or ApiErrorCodes.Forbidden or ApiErrorCodes.Unauthorized);

    /// <summary>
    ///     "Not tonight": date to put in <c>LastAutoShutdownAt</c> so that <see cref="Decide" /> skips tonight's shutdown;
    ///     tomorrow the shutdown time is later than this date, the shutdown resumes by itself. No migration.
    /// </summary>
    public static DateTimeOffset SkipShutdownStamp(DateTimeOffset now, int shutdownHour) =>
        now > Today(now, shutdownHour) ? now : Today(now, shutdownHour);

    /// <summary>Tonight's shutdown is skipped: before the shutdown time, and the last shutdown is dated at least that time.</summary>
    public static bool ShutdownSkipped(DateTimeOffset now, int shutdownHour, DateTimeOffset? lastAutoShutdownAt) =>
        now < Today(now, shutdownHour) && lastAutoShutdownAt is { } last && last >= Today(now, shutdownHour);

    /// <summary>
    ///     "Not tonight" offered: automatic shutdown checked, before the shutdown time (afterwards, today's has already passed
    ///     or been skipped), and without a nightly return to the clean state (it would power off the VMs anyway, "Not tonight" does not skip it).
    /// </summary>
    public static bool CanSkipShutdown(DateTimeOffset now, int shutdownHour, bool autoShutdown, bool nightlyReset) =>
        autoShutdown && !nightlyReset && now < Today(now, shutdownHour);

    private static DateTimeOffset Today(DateTimeOffset now, int hour) => new(now.Year, now.Month, now.Day, hour, 0, 0, now.Offset);

    private static string Ascii(string value) => TextFold.Strip(value);
}
