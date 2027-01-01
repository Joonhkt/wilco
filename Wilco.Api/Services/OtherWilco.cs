using System.Collections.Concurrent;
using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.LinkedModules;
using Wilco.Api.Proxmox;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Another {app} on the Proxmox that a person adds (<see cref="OtherWilcoRules" />): read before the addition, nothing is written there. A warning, not
///     a protection.
/// </summary>
internal sealed class OtherWilco(
    IProxmoxClientFactory clients,
    EndpointUrlRules urls,
    ISettingsService settings,
    IAuditRepository audit,
    IJobRepository jobs,
    IDatacenterRepository datacenters,
    IArmingService arming,
    SignedChanges signatures,
    TimeProvider time)
{
    private const int _NodesAtOnce = 8;

    /// <summary>Tasks read for one account on one node, the most recent first.</summary>
    private const string _Tasks = "50";

    private readonly Lock _Lock = new();
    private readonly Dictionary<string, Code> _Codes = new(StringComparer.Ordinal);

    /// <summary>What the other one left. Partial: something could not be read, "nobody" is not proven.</summary>
    private sealed record Traces(ProxmoxAct? Last, bool IsPartial);

    private sealed record Code(string Url, string Value, DateTimeOffset Until);

    /// <summary>What the person reads before the addition; nothing: nobody was there.</summary>
    public async Task<IReadOnlyList<string>> WarningsAsync(ProxmoxConnection connection, CancellationToken ct)
    {
        var traces = await ReadAsync(connection, ct);
        if (IsRecent(traces.Last))
            return [Text(Messages.Datacenter_OtherWilco_Active, traces.Last!.By)];
        List<string> warnings = [];
        if (traces.Last is { } last)
            warnings.Add(Text(Messages.Datacenter_OtherWilco_Before, last.At.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)));
        if (traces.IsPartial)
            warnings.Add(Messages.Datacenter_OtherWilco_Unread);
        return warnings;
    }

    /// <summary>
    ///     Another {app} at work: a person confirms the addition of this address, in the interface, as they arm production; with a code to copy
    ///     (<paramref name="typed" />) while there is no production. Never an API key: it would use what its person confirmed.
    /// </summary>
    public async Task EnsureConfirmedAsync(ProxmoxConnection connection, string? typed, AppUser user, CancellationToken ct)
    {
        if ((await ReadAsync(connection, ct)).Last is not { } last || !IsRecent(last))
            return;
        if (user.TokenId is not null)
            throw ApiException.Forbidden(Text(Messages.Datacenter_OtherWilco_Key, last.By));
        var url = connection.ApiUrl;
        if (settings.GetBoolean(ZoneSettings.ProductionPasskey))
        {
            try
            {
                signatures.Require(user, $"add {url}");
            }
            catch (ApiException refused) when (refused.Code == ApiErrorCodes.PasskeySignatureRequired)
            {
                throw new ApiException(refused.Code, Text(Messages.Datacenter_OtherWilco_Active, last.By), refused.StatusCode, context: refused.Context);
            }
        }
        else if ((await datacenters.GetAllAsync(ct)).Any(d => d.Protection == DatacenterProtection.Production))
        {
            if (!await arming.IsArmedOnProductionAsync(datacenters, user.ArmingId, ct))
                throw ApiException.Locked(Text(Messages.Datacenter_OtherWilco_Arm, last.By), url);
        }
        else if (NewCode(user, url, typed) is { } code)
        {
            throw new ApiException(ApiErrorCodes.ArmingCodeRequired, Text(Messages.Datacenter_OtherWilco_Copy, last.By), StatusCodes.Status400BadRequest,
                context: code);
        }
    }

    private static string Text(string message, string value) => string.Format(CultureInfo.CurrentCulture, message, value);

    private bool IsRecent(ProxmoxAct? act) => act?.At > time.GetUtcNow() - TimeSpan.FromHours(settings.GetInteger(ProxmoxSettings.OtherWilcoHours));

    /// <summary>Uses up the code of the last refusal, for this person and this address. Not the one typed: a new code to copy.</summary>
    private string? NewCode(AppUser user, string url, string? typed)
    {
        var now = time.GetUtcNow();
        lock (_Lock)
        {
            if (_Codes.Remove(user.Id, out var asked) && asked.Url == url && asked.Value == ArmingCode.Normalize(typed) && now < asked.Until)
                return null;
            foreach (var old in _Codes.Where(c => c.Value.Until <= now).Select(c => c.Key).ToList())
                _Codes.Remove(old);
            var code = ArmingCode.Generate();
            _Codes[user.Id] = new Code(url, code, now.AddSeconds(settings.GetInteger(SecuritySettings.ArmingCodeSeconds)));
            return code;
        }
    }

    private async Task<Traces> ReadAsync(ProxmoxConnection connection, CancellationToken ct)
    {
        var client = clients.CreateForTest(connection, new CertificateCapture(), urls.ConnectGuard);
        var users = await UsersAsync(client, ct);
        string[] names = [AppIdentity.Name, AppIdentity.Slug(AppIdentity.Name), AppIdentity.DefaultName];
        var watched = OtherWilcoRules.Watched(users ?? [], connection.TokenId, names);
        var status = await ReadableAsync(client.GetAsync<List<PveClusterStatusItem>>("cluster/status", ct: ct));
        var tasks = new ConcurrentBag<PveTaskListItem>();
        var isPartial = users is null || status is null;
        await Parallel.ForEachAsync((status ?? []).Where(i => i.Type == "node"),
            new ParallelOptions { MaxDegreeOfParallelism = _NodesAtOnce, CancellationToken = ct }, async (node, token) =>
            {
                if (!await AddTasksAsync(client, node, watched, tasks, token))
                    Volatile.Write(ref isPartial, true);
            });
        // What this installation launched itself: a datacenter removed, then added again.
        var upids = tasks.Select(t => t.Upid).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var audited = await audit.FindLaunchesByUpidsAsync(upids, ct);
        var steps = await jobs.FindByUpidsAsync(upids, ct);
        var others = tasks.Where(t => t.Upid is null || (!audited.ContainsKey(t.Upid) && !steps.ContainsKey(t.Upid)));
        return new Traces(OtherWilcoRules.LastAct(others.Select(t => (t.User!, t.EndTime)), time.GetUtcNow()), isPartial);
    }

    /// <summary>Tasks of the watched accounts on a node; false: some could not be read.</summary>
    private static async Task<bool> AddTasksAsync(ProxmoxClient client, PveClusterStatusItem node, IReadOnlySet<string> watched, ConcurrentBag<PveTaskListItem> tasks,
        CancellationToken ct)
    {
        if (node.Online == 0)
            return false;
        var isWhole = await HoldsAsync(client, $"/nodes/{node.Name}", ["Sys.Audit"], ct);
        foreach (var who in watched)
        {
            // Proxmox looks for this text anywhere in the account: the rule judges.
            var query = new Dictionary<string, string?> { ["source"] = "all", ["limit"] = _Tasks, ["userfilter"] = who };
            var read = await ReadableAsync(client.GetAsync<List<PveTaskListItem>>($"nodes/{Uri.EscapeDataString(node.Name ?? "")}/tasks", query, ct: ct));
            isWhole &= read is not null;
            foreach (var task in (read ?? []).Where(t => t.User is { } user && OtherWilcoRules.IsBy(user, who)))
                tasks.Add(task);
        }

        return isWhole;
    }

    private static async Task<List<PveUser>?> UsersAsync(ProxmoxClient client, CancellationToken ct) =>
        await HoldsAsync(client, "/access/groups", ["Sys.Audit", "User.Modify"], ct)
            ? await ReadableAsync(client.GetAsync<List<PveUser>>("access/users", new Dictionary<string, string?> { ["full"] = "1" }, ct: ct))
            : null;

    /// <summary>Without one of these rights, Proxmox leaves out what it does not show, without a word.</summary>
    private static async Task<bool> HoldsAsync(ProxmoxClient client, string path, string[] rights, CancellationToken ct) =>
        await ReadableAsync(TokenPrivileges.ReadAsync(client, path, ct)) is { } held && rights.Any(held.Contains);

    /// <summary>What Proxmox refuses, or a node that does not answer: null, never "nothing".</summary>
    private static async Task<T?> ReadableAsync<T>(Task<T> read) where T : class
    {
        try
        {
            return await read;
        }
        catch (ProxmoxApiException)
        {
            return null;
        }
    }
}
