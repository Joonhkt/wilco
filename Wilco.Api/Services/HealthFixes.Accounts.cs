using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

// Health, actions of the "accounts and capacity" family: root by wilco and
// disabling of inactive accounts, nothing else. capacity-n1-configured remains an information, without a dialog (HealthSolutionRules).

/// <summary>What the action on accounts without 2FA would do: the accounts to disable, those that stay without 2FA, and whether root@pam is among them.</summary>
public sealed record AccountDisablePlan(IReadOnlyList<string> Disable, IReadOnlyList<string> Kept, bool Root);

/// <summary>Pure core of the "Disable the accounts" action: pvedaemon log read, accounts never touched set aside.</summary>
public static partial class AccountFixRules
{
    /// <summary>root@pam: never disabled (its 2FA, on the other hand, can be set up).</summary>
    public const string Root = "root@pam";

    [GeneratedRegex(@"successful auth for user '(?<user>[^']+)'", RegexOptions.CultureInvariant)]
    private static partial Regex AuthLine();

    private static IEnumerable<string> Lines(JsonElement syslog) =>
        syslog.ValueKind != JsonValueKind.Array
            ? []
            : syslog.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).Select(e => NodeParsers.Text(e, "t")).OfType<string>();

    /// <summary>Accounts that logged in according to the pvedaemon log ("successful auth for user 'x@pve'").</summary>
    public static IReadOnlySet<string> LoggedIn(JsonElement syslog) =>
        Lines(syslog).Select(l => AuthLine().Match(l)).Where(m => m.Success).Select(m => m.Groups["user"].Value).ToHashSet(StringComparer.Ordinal);

    /// <summary>Actual lines of the log (Proxmox's "no content" set aside).</summary>
    public static int Count(JsonElement syslog) => Lines(syslog).Count(l => l.Contains("pvedaemon[", StringComparison.Ordinal));

    /// <summary>Margin ahead of the cutoff date when the node time zone is not read: the westernmost of the time zones (UTC-12).</summary>
    private static readonly TimeSpan _SyslogMargin = TimeSpan.FromHours(12);

    /// <summary>Margin for a clock change: the offset read today may differ by one hour from that of the cutoff date.</summary>
    private static readonly TimeSpan _DstMargin = TimeSpan.FromHours(1);

    /// <summary>
    ///     Time zone offset of a node from GET nodes/{n}/time ("localtime" minus "time", seconds); null if the response lacks these two fields.
    /// </summary>
    public static TimeSpan? NodeOffset(JsonElement time) =>
        time.ValueKind == JsonValueKind.Object && time.TryGetProperty("time", out var utc) && time.TryGetProperty("localtime", out var local)
        && utc.TryGetInt64(out var u) && local.TryGetInt64(out var l)
            ? TimeSpan.FromSeconds(l - u)
            : null;

    /// <summary>
    ///     Cutoff date written for a node's log: Proxmox reads "since" and "until" in the node's local time, without a time zone. With the node
    ///     offset, the date is expressed in its time, moved back by one hour (clock change since the cutoff); without it, it moves back by 12 h
    ///     (never later than the intended cutoff, an active account does not pass
    ///     for inactive).
    /// </summary>
    public static string SyslogCutoff(DateTimeOffset utcCutoff, TimeSpan? nodeOffset) =>
        (utcCutoff.UtcDateTime + (nodeOffset is { } offset ? offset - _DstMargin : -_SyslogMargin)).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>Accounts that carry an API token (GET /access/users?full=1, "tokens" field): a token can be used without logging in.</summary>
    public static IReadOnlySet<string> WithTokens(JsonElement users) =>
        users.ValueKind != JsonValueKind.Array
            ? new HashSet<string>(StringComparer.Ordinal)
            : users.EnumerateArray()
                .Where(u => u.ValueKind == JsonValueKind.Object && u.TryGetProperty("tokens", out var t) && t.ValueKind == JsonValueKind.Array && t.GetArrayLength() > 0)
                .Select(u => NodeParsers.Text(u, "userid")).OfType<string>().ToHashSet(StringComparer.Ordinal);

    /// <summary>Accounts the action may touch: neither root@pam, nor the account of wilco's token, nor an account with a token.</summary>
    public static IReadOnlyList<string> Touchable(IReadOnlyList<string> missing, string? tokenUser, IReadOnlySet<string> withTokens) =>
        missing.Where(id => id != Root && !string.Equals(id, tokenUser, StringComparison.Ordinal) && !withTokens.Contains(id)).ToList();

    /// <summary>Plan: the touchable accounts without a login over the period are disabled; the others remain without 2FA.</summary>
    public static AccountDisablePlan Plan(IReadOnlyList<string> missing, string? tokenUser, IReadOnlySet<string> withTokens, IReadOnlySet<string> loggedIn)
    {
        var disable = Touchable(missing, tokenUser, withTokens).Where(id => !loggedIn.Contains(id)).Order(StringComparer.Ordinal).ToList();
        return new AccountDisablePlan(disable, missing.Except(disable, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(), missing.Contains(Root));
    }

    /// <summary>List seen by the admin, compared at apply time (only the seen accounts get disabled).</summary>
    public static string Shown(IEnumerable<string> users) => string.Join(", ", users);

    /// <summary>
    ///     "Set up root 2FA": the code entered is that of the otpauth:// address shown (current moment, previous or next period), checked
    ///     before any write; malformed address or code: false.
    /// </summary>
    public static bool CodeMatches(string? uri, string? code, DateTimeOffset now) =>
        NodeSshRules.IsTotpUri(uri) && NodeSshRules.TotpCodeArgument(code?.Trim()) is { } typed && TotpRules.SecretOf(uri) is { } secret
        && TotpRules.Accepts(secret, typed, now);

    /// <summary>Choice "Enforce 2FA on the realm": "realm" opens the dialog, "realm:pve" targets a realm.</summary>
    public const string RealmChoice = "realm";

    /// <summary>Part of what the dialog showed that states the never-logged-in accounts to disable along with the realm 2FA.</summary>
    private const string NeverPart = "|never:";

    /// <summary>"realm:pve": what the dialog shows for a realm.</summary>
    public static string RealmShown(string realm) => $"{RealmChoice}:{realm}";

    /// <summary>What goes with the action: the realm, then the never-logged-in accounts if the box is ticked.</summary>
    public static string RealmShown(string realm, IReadOnlyCollection<string> never) =>
        never.Count == 0 ? RealmShown(realm) : RealmShown(realm) + NeverPart + string.Join(',', never);

    /// <summary>The choice targets the realm action ("realm" or "realm:…").</summary>
    public static bool IsRealm(string? shown) =>
        shown is not null && (shown == RealmChoice || shown.StartsWith(RealmChoice + ":", StringComparison.Ordinal));

    /// <summary>Targeted realm ("realm:pve|never:a" → "pve"); null with no realm chosen.</summary>
    public static string? RealmOf(string? shown) =>
        IsRealm(shown) && shown!.Length > RealmChoice.Length + 1 ? shown[(RealmChoice.Length + 1)..].Split('|')[0] : null;

    /// <summary>Ticked never-logged-in accounts ("realm:pve|never:a,b" → a, b); empty without the box.</summary>
    public static IReadOnlyList<string> NeverOf(string? shown) =>
        shown?.IndexOf(NeverPart, StringComparison.Ordinal) is >= 0 and var at
            ? [.. shown[(at + NeverPart.Length)..].Split(',', StringSplitOptions.RemoveEmptyEntries)]
            : [];

    /// <summary>
    ///     What prevents enforcing 2FA on the realm: OpenID (2FA is at the provider), 2FA already enforced, or pam as long as root@pam has
    ///     no second factor (Proxmox would then refuse any root login to the interface); null: the action can go.
    /// </summary>
    public static string? RealmBlocker(string realm, string? type, string? tfa, bool rootMissing) =>
        type == "openid" ? Messages.Sante_Fix_Realm_OpenId
        : tfa is { Length: > 0 } ? string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Realm_Already, realm)
        : realm == "pam" && rootMissing ? Messages.Sante_Fix_Realm_RootFirst
        : null;

    /// <summary>Node where to set up root 2FA: the first online one (name order) reached by the SSH key; null without one.</summary>
    public static string? RootNode(IEnumerable<string> online, IReadOnlyDictionary<string, int?> joined) =>
        online.Where(joined.ContainsKey).Order(StringComparer.Ordinal).FirstOrDefault();
}

/// <summary>
///     account-2fa: disable (<c>PUT /access/users/{id}</c>, <c>enable=0</c>) the accounts without 2FA that have not logged in for
///     <see cref="HealthSettings.InactiveAccountDays" /> days, with the pvedaemon log of each node read and covering the period. Never root@pam,
///     the account of wilco's token nor an account with a token; infra admin only, armed (<c>SendAsync</c> veto), success and failure audited (2278).
///     Never done on its own. root@pam without 2FA comes first: "Set up root 2FA" (three-step dialog, <c>api/health/root-totp</c>):
///     secret drawn by the API, code checked before writing, TOTP set up by "tfa-root", recovery codes by "tfa-recovery",
///     armed (SSH key veto), success and failure audited (2252) without the secret or the codes.
/// </summary>
internal sealed class AccountTwoFactorFix(IDatacenterRepository datacenters, IProxmoxClientFactory clients, ISettingsService settings, IAuditService audit,
    TimeProvider time, NodeSshService ssh, IInventoryService inventory) : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.TwoFactor];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    private sealed record Reading(HealthFixDiagnosis Diagnosis, DatacenterRecord? Datacenter, IReadOnlyList<string> Disable, int Days, bool Root = false);

    private static bool IsAdminInfra(AppUser user) => user.Roles.Contains(UserRoles.DevOps, StringComparer.Ordinal);

    private static Reading Blocked(HealthFixContext context, string blocker, int days, DatacenterRecord? datacenter = null) =>
        new(new HealthFixDiagnosis(HealthFixService.CauseOf(context.Finding), Blocker: blocker), datacenter, [], days);

    /// <summary>Reading of the "Enforce 2FA on the realm" action: the chosen realm and the never-logged-in accounts it can disable.</summary>
    private sealed record RealmReading(HealthFixDiagnosis Diagnosis, DatacenterRecord? Datacenter = null, string? Realm = null, IReadOnlyList<string>? Never = null);

    /// <summary>
    ///     "Enforce 2FA on the realm": realms of the accounts without 2FA (pam last), the chosen realm (the first
    ///     without a choice), its accounts without 2FA and, with the pvedaemon log read on all nodes without requiring the period, those it never
    ///     shows as logged in (touchable ones only: neither root@pam, nor the token account, nor an account with a token).
    /// </summary>
    private async Task<RealmReading> ReadRealmAsync(HealthFixContext context, CancellationToken ct)
    {
        var cause = HealthFixService.CauseOf(context.Finding);
        if (await datacenters.GetAsync(context.TargetId, ct) is not { } datacenter)
            return new RealmReading(new HealthFixDiagnosis(cause, Blocker: Messages.Sante_Fix_Accounts_Gone));
        var reader = clients.CreateReader(datacenter);
        try
        {
            var users = await reader.GetAsync<JsonElement>("access/users", new Dictionary<string, string?> { ["full"] = "1" }, ct);
            var tfa = await reader.GetAsync<JsonElement>("access/tfa", ct: ct);
            var domains = await reader.GetAsync<JsonElement>("access/domains", ct: ct);
            var tokenUser = HostRules.TokenUser(datacenter.TokenId);
            var missing = HostRules.UsersWithoutTwoFactor(users, tfa, domains, tokenUser, time.GetUtcNow());
            var realms = missing.Select(HostRules.Realm).ToHashSet(StringComparer.Ordinal);
            var choices = (domains.ValueKind == JsonValueKind.Array ? domains.EnumerateArray() : [])
                .Select(d => (Realm: NodeParsers.Text(d, "realm"), Type: NodeParsers.Text(d, "type"), Comment: NodeParsers.Text(d, "comment"), Tfa: NodeParsers.Text(d, "tfa")))
                .Where(d => d.Realm is not null && realms.Contains(d.Realm))
                .OrderBy(d => d.Realm == "pam").ThenBy(d => d.Realm, StringComparer.Ordinal).ToList();
            if (choices.Count == 0)
                return new RealmReading(new HealthFixDiagnosis(cause, Blocker: Messages.Sante_Fix_Accounts_Gone), datacenter);
            var asked = AccountFixRules.RealmOf(context.Shown);
            if (asked is not null && choices.All(c => c.Realm != asked))
                return new RealmReading(new HealthFixDiagnosis(cause, Blocker: F(Messages.Sante_Fix_Realm_Unknown, asked)), datacenter);
            var chosen = choices.First(c => asked is null || c.Realm == asked);
            var realm = chosen.Realm!;
            var accounts = missing.Where(id => HostRules.Realm(id) == realm).ToList();
            var blocker = !IsAdminInfra(context.User) ? Messages.Sante_Fix_Accounts_AdminOnly
                : AccountFixRules.RealmBlocker(realm, chosen.Type, chosen.Tfa, missing.Contains(AccountFixRules.Root));
            IReadOnlyList<string> never = [];
            if (blocker is null && AccountFixRules.Touchable(accounts, tokenUser, AccountFixRules.WithTokens(users)) is { Count: > 0 } touchable
                && (await LoggedInAsync(reader, (int)settings.GetInteger(HealthSettings.InactiveAccountDays), ct, cover: false)).Users is { } logged)
                never = [.. touchable.Where(id => !logged.Contains(id)).Order(StringComparer.Ordinal)];
            var dto = new HealthFixRealmDto(realm, [.. choices.Select(c => new HealthFixRealmChoiceDto(c.Realm!, c.Type ?? "", c.Comment))], accounts, never);
            return new RealmReading(new HealthFixDiagnosis(F(Messages.Sante_Fix_Realm_Cause, realm, ObjectList.Block(accounts)), Messages.Sante_Fix_Realm_Gesture,
                "bi-shield-lock", F(Messages.Sante_Fix_Realm_Target, realm), blocker, Shown: AccountFixRules.RealmShown(realm), Realm: dto), datacenter, realm, never);
        }
        catch (ApiException ex)
        {
            return new RealmReading(new HealthFixDiagnosis(cause, Blocker: F(Messages.Sante_Fix_Accounts_Unread, ex.Message)), datacenter);
        }
    }

    /// <summary>
    ///     Enforces 2FA on the realm (<c>PUT /access/domains/{realm}</c>, <c>tfa=type=oath</c>, <c>SendAsync</c> arming veto), reads the
    ///     realm again, then disables the ticked never-logged-in accounts (seen in the dialog, read again identical). Success and failure audited
    ///     (2257, 2278).
    /// </summary>
    private async Task<OperationResult> ApplyRealmAsync(HealthFixContext context, CancellationToken ct)
    {
        if (!IsAdminInfra(context.User))
            throw ApiException.Forbidden(Messages.Sante_Fix_Accounts_AdminOnly);
        var reading = await ReadRealmAsync(context, ct);
        if (reading.Diagnosis.Blocker is { } blocker)
            throw ApiException.InvalidState(blocker);
        if (reading is not { Datacenter: { } datacenter, Realm: { } realm, Never: { } never })
            throw ApiException.InvalidState(Messages.Sante_Fix_Accounts_Gone);
        var asked = AccountFixRules.NeverOf(context.Shown);
        // Only the realm and accounts seen in the dialog: a choice changed since is refused, nothing is written.
        if (AccountFixRules.RealmOf(context.Shown) != realm || (asked.Count > 0 && !asked.SequenceEqual(never, StringComparer.Ordinal)))
            throw ApiException.Conflict(Messages.Sante_Fix_Changed);
        var writer = clients.CreateWriter(datacenter, context.User);
        var path = $"access/domains/{Uri.EscapeDataString(realm)}";
        var detail = new AuditContext
        {
            Datacenter = datacenter, EntityName = realm,
            Detail = AuditDetail.Of(nameof(Messages.Sante_Fix_Realm_Audit), realm, reading.Diagnosis.Realm?.Accounts.Count ?? 0)
        };
        try
        {
            await writer.PutAsync(path, [new("tfa", "type=oath")], ct);
            var domain = await clients.CreateReader(datacenter).GetAsync<JsonElement>(path, ct: ct);
            if (NodeParsers.Text(domain, "tfa") is not { Length: > 0 })
                throw ApiException.InvalidState(F(Messages.Sante_Fix_Realm_NotKept, realm));
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(context.User, AuditActions.ProxmoxRealmTfa, AuditEntityTypes.Datacenter, datacenter.Id, detail.Failed(ex.Message));
            throw;
        }

        await audit.LogAsync(context.User, AuditActions.ProxmoxRealmTfa, AuditEntityTypes.Datacenter, datacenter.Id, detail);
        foreach (var user in asked)
        {
            var disable = new AuditContext { Datacenter = datacenter, EntityName = user, Detail = AuditDetail.Of(nameof(Messages.Sante_Fix_Realm_AuditNever), user) };
            try
            {
                await writer.PutAsync($"access/users/{Uri.EscapeDataString(user)}", [new("enable", "0")], ct);
                await audit.LogAsync(context.User, AuditActions.ProxmoxUserDisable, AuditEntityTypes.Datacenter, datacenter.Id, disable);
            }
            catch (ApiException ex)
            {
                await audit.LogAsync(context.User, AuditActions.ProxmoxUserDisable, AuditEntityTypes.Datacenter, datacenter.Id, disable.Failed(ex.Message));
                throw;
            }
        }

        return new OperationResult();
    }

    private async Task<Reading> ReadAsync(HealthFixContext context, CancellationToken ct)
    {
        var days = (int)settings.GetInteger(HealthSettings.InactiveAccountDays);
        if (await datacenters.GetAsync(context.TargetId, ct) is not { } datacenter)
            return Blocked(context, Messages.Sante_Fix_Accounts_Gone, days);
        var reader = clients.CreateReader(datacenter);
        AccountDisablePlan plan;
        try
        {
            var users = await reader.GetAsync<JsonElement>("access/users", new Dictionary<string, string?> { ["full"] = "1" }, ct);
            var tfa = await reader.GetAsync<JsonElement>("access/tfa", ct: ct);
            var domains = await reader.GetAsync<JsonElement>("access/domains", ct: ct);
            var tokenUser = HostRules.TokenUser(datacenter.TokenId);
            var missing = HostRules.UsersWithoutTwoFactor(users, tfa, domains, tokenUser, time.GetUtcNow());
            if (missing.Count == 0)
                return Blocked(context, Messages.Sante_Fix_Accounts_Gone, days, datacenter);
            var withTokens = AccountFixRules.WithTokens(users);
            // root@pam first: its 2FA gets set up. Without a choice (Shown empty) only: the dialog also offers, if there are any, to disable the
            // other accounts; this choice rediagnoses with Shown filled in and the action follows the account plan, root remaining without 2FA.
            if (missing.Contains(AccountFixRules.Root) && string.IsNullOrEmpty(context.Shown))
                return new Reading(new HealthFixDiagnosis(Messages.Sante_Fix_RootTotp_Cause, Messages.Sante_Fix_RootTotp_Gesture, "bi-shield-lock",
                    Messages.Sante_Fix_RootTotp_Target, IsAdminInfra(context.User) ? null : Messages.Sante_Fix_Accounts_AdminOnly, RootTotp: true,
                    OtherAccounts: AccountFixRules.Touchable(missing, tokenUser, withTokens).Count > 0, OtherAccountsCount: missing.Count(account => account != AccountFixRules.Root),
                    NoMaintenanceKey: await NoRootNodeAsync(datacenter, ct)),
                    datacenter, [], days, Root: true);
            if (AccountFixRules.Touchable(missing, tokenUser, withTokens).Count == 0)
                return Blocked(context, F(Messages.Sante_Fix_Accounts_Active, days), days, datacenter);
            // The light reading does not read the pvedaemon logs; the row keeps the verb of the item, the dialog reads them.
            // The right is checked anyway: "infra admin only" greys the verb of the row.
            if (context.Light)
                return new Reading(new HealthFixDiagnosis(HealthFixService.CauseOf(context.Finding), Messages.Sante_Fix_Accounts_Gesture, "bi-person-x",
                    Blocker: IsAdminInfra(context.User) ? null : Messages.Sante_Fix_Accounts_AdminOnly), datacenter, [], days);
            var (logged, logBlocker) = await LoggedInAsync(reader, days, ct);
            if (logged is null)
                return Blocked(context, logBlocker ?? Messages.Sante_Fix_Accounts_Gone, days, datacenter);
            plan = AccountFixRules.Plan(missing, tokenUser, withTokens, logged);
            if (plan.Disable.Count == 0)
                return Blocked(context, F(Messages.Sante_Fix_Accounts_Active, days), days, datacenter);
        }
        catch (ApiException ex)
        {
            return Blocked(context, F(Messages.Sante_Fix_Accounts_Unread, ex.Message), days, datacenter);
        }

        var list = AccountFixRules.Shown(plan.Disable);
        var cause = F(Messages.Sante_Fix_Accounts_Cause, list, days);
        if (plan.Kept.Count > 0)
            cause += " " + F(Messages.Sante_Fix_Accounts_Kept, AccountFixRules.Shown(plan.Kept));
        return new Reading(new HealthFixDiagnosis(cause, Messages.Sante_Fix_Accounts_Gesture, "bi-person-x", list,
            IsAdminInfra(context.User) ? null : Messages.Sante_Fix_Accounts_AdminOnly, Shown: list), datacenter, plan.Disable, days);
    }

    /// <summary>Time zone offset of the node (local time minus UTC); null if Proxmox does not give it.</summary>
    private static async Task<TimeSpan?> NodeOffsetAsync(ProxmoxClient reader, string node, CancellationToken ct)
    {
        try
        {
            return AccountFixRules.NodeOffset(await reader.GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(node)}/time", ct: ct));
        }
        catch (ApiException)
        {
            // Unreadable time zone: the safety margin of the cutoff applies.
            return null;
        }
    }

    /// <summary>
    ///     Accounts that logged in over the period, according to the pvedaemon log of EACH node (a login goes through the node that receives it).
    ///     No list (with the reason) as soon as a node is off, its log is shorter than the period or exceeds the limit.
    /// </summary>
    /// <remarks><paramref name="cover" /> false (realm 2FA): the log does not have to go back to the start of the period.</remarks>
    private async Task<(IReadOnlySet<string>? Users, string? Blocker)> LoggedInAsync(ProxmoxClient reader, int days, CancellationToken ct, bool cover = true)
    {
        var limit = settings.GetInteger(HealthSettings.InactiveAccountLogLines);
        var utcCutoff = time.GetUtcNow().AddDays(-days);
        var nodes = await reader.GetAsync<JsonElement>("nodes", ct: ct);
        var logged = new HashSet<string>(StringComparer.Ordinal);
        var count = 0;
        foreach (var node in nodes.ValueKind == JsonValueKind.Array ? nodes.EnumerateArray() : [])
        {
            if (NodeParsers.Text(node, "node") is not { } name)
                continue;
            if (NodeParsers.Text(node, "status") != "online")
            {
                return (null, F(Messages.Sante_Fix_Accounts_NodeOffline, name));
            }

            // Proxmox reads the date in the node's local time: the cutoff is written in its time (moved back by 12 h if its time zone is not read).
            var cutoff = AccountFixRules.SyslogCutoff(utcCutoff, await NodeOffsetAsync(reader, name, ct));
            var path = $"nodes/{Uri.EscapeDataString(name)}/syslog";
            // Does the log go back beyond the period? A pvedaemon line before the limit date proves it.
            var older = await reader.GetAsync<JsonElement>(path, new Dictionary<string, string?> { ["until"] = cutoff, ["service"] = "pvedaemon", ["limit"] = "1" }, ct);
            if (cover && AccountFixRules.Count(older) == 0)
            {
                return (null, F(Messages.Sante_Fix_Accounts_LogShort, name, days));
            }

            var recent = await reader.GetAsync<JsonElement>(path,
                new Dictionary<string, string?> { ["since"] = cover ? cutoff : null, ["service"] = "pvedaemon", ["limit"] = limit.ToString(CultureInfo.InvariantCulture) }, ct);
            if (recent.ValueKind == JsonValueKind.Array && recent.GetArrayLength() >= limit)
            {
                return (null, F(Messages.Sante_Fix_Accounts_LogFull, name, limit));
            }

            logged.UnionWith(AccountFixRules.LoggedIn(recent));
            count++;
        }

        if (count == 0)
        {
            return (null, Messages.Sante_Fix_Accounts_Gone);
        }

        return (logged, null);
    }

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        return AccountFixRules.IsRealm(context.Shown) ? (await ReadRealmAsync(context, ct)).Diagnosis : (await ReadAsync(context, ct)).Diagnosis;
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (AccountFixRules.IsRealm(context.Shown))
            return await ApplyRealmAsync(context, ct);
        if (!IsAdminInfra(context.User))
            throw ApiException.Forbidden(Messages.Sante_Fix_Accounts_AdminOnly);
        var reading = await ReadAsync(context, ct);
        if (reading.Diagnosis.Blocker is { } blocker)
            throw ApiException.InvalidState(blocker);
        if (reading.Root)
            throw ApiException.InvalidState(Messages.Sante_Fix_RootTotp_UseWindow);
        if (reading is not { Datacenter: { } datacenter, Disable.Count: > 0 })
            throw ApiException.InvalidState(Messages.Sante_Fix_Accounts_Gone);
        // Only the accounts the admin saw get disabled: a list changed since the dialog was opened is refused.
        if (!string.Equals(context.Shown, AccountFixRules.Shown(reading.Disable), StringComparison.Ordinal))
            throw ApiException.Conflict(Messages.Sante_Fix_Changed);

        // Write through SendAsync: the datacenter arming veto applies.
        var writer = clients.CreateWriter(datacenter, context.User);
        foreach (var user in reading.Disable)
        {
            var detail = new AuditContext { Datacenter = datacenter, EntityName = user, Detail = AuditDetail.Of(nameof(Messages.Sante_Fix_Accounts_Audit), user, reading.Days) };
            try
            {
                await writer.PutAsync($"access/users/{Uri.EscapeDataString(user)}", [new("enable", "0")], ct);
                await audit.LogAsync(context.User, AuditActions.ProxmoxUserDisable, AuditEntityTypes.Datacenter, datacenter.Id,
                    detail);
            }
            catch (ApiException ex)
            {
                await audit.LogAsync(context.User, AuditActions.ProxmoxUserDisable, AuditEntityTypes.Datacenter, datacenter.Id,
                    detail.Failed(ex.Message));
                throw;
            }
        }

        return new OperationResult();
    }

    // ------------------------------------------------------------------ "Set up root 2FA"

    /// <summary>Step 1: root@pam read again without 2FA, node chosen, secret drawn (shown once, kept nowhere). Nothing is written.</summary>
    internal async Task<RootTotpSecretDto> StartRootTotpAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var datacenter = await RootWithoutTwoFactorAsync(context, ct);
        var node = await RootNodeAsync(datacenter, ct);
        var secret = TotpRules.NewSecret();
        return new RootTotpSecretDto { Secret = secret, Uri = TotpRules.Uri($"{AppIdentity.Name} {datacenter.Name}", AccountFixRules.Root, secret), Node = node };
    }

    /// <summary>
    ///     Step 2: code checked again (nothing is written if it is wrong), root@pam read again without 2FA, TOTP set up by "tfa-root" (address
    ///     on standard input), then recovery codes by "tfa-recovery"; script too old: 2FA is set up, the reason is returned at step 3.
    /// </summary>
    internal async Task<RootTotpResultDto> ApplyRootTotpAsync(HealthFixContext context, RootTotpRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        if (!IsAdminInfra(context.User))
            throw ApiException.Forbidden(Messages.Sante_Fix_Accounts_AdminOnly);
        if (!AccountFixRules.CodeMatches(request.Uri, request.Code, time.GetUtcNow()))
            throw ApiException.Validation(Messages.Sante_Fix_RootTotp_BadCode);
        var datacenter = await RootWithoutTwoFactorAsync(context, ct);
        var node = await RootNodeAsync(datacenter, ct);
        // The secret (the address) on standard input only: neither as an argument, nor in the audit, nor in a log; arming veto by the SSH key.
        var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.TfaRoot, context.User, static _ => Task.CompletedTask, ct, request.Code.Trim(), null,
            request.Uri + "\n", F(Messages.Sante_Fix_RootTotp_Audit, node));
        if (!run.Success)
            throw ApiException.InvalidState(F(Messages.Sante_Fix_Ssh_Failed, node, run.Tail is { Length: > 0 } tail ? $"{run.Error} {tail}" : run.Error));
        // Recovery codes already present (they do not count as 2FA): pvesh would refuse, and the advice "paste the script again" would be wrong.
        if (await HasRecoveryCodesAsync(datacenter, ct))
            return new RootTotpResultDto { Node = node, RecoveryCodes = [], RecoveryError = Messages.Sante_Fix_RootTotp_RecoveryKept };
        var recovery = await ssh.RunAsync(datacenter, node, NodeSshCommand.TfaRecovery, context.User, static _ => Task.CompletedTask, ct,
            auditDetails: F(Messages.Sante_Fix_RootTotp_AuditRecovery, node));
        var codes = recovery.Success ? NodeSshRules.AnswerValues(recovery.Output ?? "", "recovery") : [];
        return new RootTotpResultDto
        {
            Node = node, RecoveryCodes = codes,
            RecoveryError = codes.Count > 0 ? null : F(Messages.Sante_Fix_RootTotp_NoRecovery, recovery.Error ?? "", NodeSshRules.TfaRecoverySince, node)
        };
    }

    private async Task<bool> HasRecoveryCodesAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        try
        {
            return HostRules.HasRecoveryCodes(await clients.CreateReader(datacenter).GetAsync<JsonElement>("access/tfa", ct: ct), AccountFixRules.Root);
        }
        catch (ApiException)
        {
            return false;
        }
    }

    /// <summary>Infra admin only; root@pam read again at the time of the action: refusal if it already has 2FA.</summary>
    private async Task<DatacenterRecord> RootWithoutTwoFactorAsync(HealthFixContext context, CancellationToken ct)
    {
        if (!IsAdminInfra(context.User))
            throw ApiException.Forbidden(Messages.Sante_Fix_Accounts_AdminOnly);
        if (await datacenters.GetAsync(context.TargetId, ct) is not { } datacenter)
            throw ApiException.InvalidState(Messages.Sante_Fix_Accounts_Gone);
        var reader = clients.CreateReader(datacenter);
        var users = await reader.GetAsync<JsonElement>("access/users", new Dictionary<string, string?> { ["full"] = "1" }, ct);
        var tfa = await reader.GetAsync<JsonElement>("access/tfa", ct: ct);
        var domains = await reader.GetAsync<JsonElement>("access/domains", ct: ct);
        if (!HostRules.UsersWithoutTwoFactor(users, tfa, domains, HostRules.TokenUser(datacenter.TokenId), time.GetUtcNow()).Contains(AccountFixRules.Root))
            throw ApiException.Conflict(Messages.Sante_Fix_RootTotp_Already);
        return datacenter;
    }

    /// <summary>No online node has the maintenance SSH key (root 2FA cannot be set up); false if the inventory is not readable.</summary>
    private async Task<bool> NoRootNodeAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        // Unit tests of the diagnosis: without SSH service or inventory (covered by RootTotpIntegrationTests).
        if (ssh is null || inventory is null)
            return false;
        try
        {
            await RootNodeAsync(datacenter, ct);
            return false;
        }
        catch (ApiException ex) when (ex.Message == Messages.Sante_Fix_RootTotp_NoNode)
        {
            return true;
        }
        catch (ApiException)
        {
            return false;
        }
    }

    private async Task<string> RootNodeAsync(DatacenterRecord datacenter, CancellationToken ct) =>
        AccountFixRules.RootNode((await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online).Select(n => n.Name), await ssh.JoinedAsync(datacenter.Id, ct))
        ?? throw ApiException.InvalidState(Messages.Sante_Fix_RootTotp_NoNode);
}
