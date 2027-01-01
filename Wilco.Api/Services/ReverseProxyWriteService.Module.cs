using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.LinkedModules;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>The same by the module of the proxy: its rehearsal is the preview, and what is applied is the very order that was shown.</summary>
internal sealed partial class ReverseProxyWriteService
{
    /// <summary>An order of the module, and how many items of the preview it writes.</summary>
    private sealed record ModuleOrder(ModuleCallRequest Request, int Items);

    private async Task<ReverseProxyEditOptionsDto> ModuleOptionsAsync(ReverseProxyDto proxy, string place, string? site, string? wilcoHost, AppUser user, CancellationToken ct)
    {
        var state = await modules.StateAsync(user, place, ct);
        if (!state.Writable)
            return new ReverseProxyEditOptionsDto { WhyNot = Messages.Error_ProxySite_ModuleReadsOnly, WilcoHost = wilcoHost };
        return new ReverseProxyEditOptionsDto
        {
            Writable = true, WilcoHost = wilcoHost, EntryPoints = state.EntryPoints ?? [], Resolvers = state.CertResolvers ?? [], Middlewares = state.Middlewares ?? [],
            Current = site is null || !ReverseProxySiteValidator.IsSiteKey(site) ? null : await modules.SiteAsync(user, proxy, place, site, ct)
        };
    }

    /// <summary>Its text stays with the module.</summary>
    private static Item ModuleItem(ReverseProxyDto proxy, params IReadOnlyList<SiteRef> sites) => new(new ReverseProxyWritePlan(proxy.Kind, sites[0].Site,
        proxy.Kind == ReverseProxyKind.HaProxy ? ConfigPath(proxy) : ReverseProxyEditRules.TraefikFile("", sites[0].Site).TrimStart('/'), null, null, null), "", sites);

    private async Task<ReverseProxySitePreviewDto> PreviewOneByModuleAsync(ReverseProxyTarget target, string place, ReverseProxySiteRequest request, IReadOnlyList<string> hosts,
        SiteRef site, string? pageHost, AppUser user, CancellationToken ct)
    {
        IReadOnlyList<Item> items = [ModuleItem(target.Proxy, site)];
        try
        {
            var (order, files) = await modules.RehearseAsync(user, ProxyModules.Write(target.Proxy.Kind, place, request, hosts, await WatchAsync(items, ct)), ConfigPath(target.Proxy), ct);
            return await KeepAsync(target, user, items, pageHost, ct, [new ModuleOrder(order, 1)], files);
        }
        catch (ApiException ex) when (ex.ModuleCode is not null)
        {
            throw NotRehearsed(target.Proxy, ex);
        }
    }

    /// <summary>The fewest orders that the halves give: a module that awaits each site refuses more than it has the time to write.</summary>
    private async Task<ReverseProxySitePreviewDto> PreviewManyByModuleAsync(ReverseProxyTarget target, string place, ReverseProxySiteBatchRequest request,
        IReadOnlyList<SiteRef> sites, string? pageHost, AppUser user, CancellationToken ct)
    {
        // A single file, or one for each site: as the audit and the result tell them.
        IReadOnlyList<Item> items = target.Proxy.Kind == ReverseProxyKind.HaProxy ? [ModuleItem(target.Proxy, sites)] : [.. sites.Select(s => ModuleItem(target.Proxy, s))];
        var (orders, files) = (new List<ModuleOrder>(), new List<ReverseProxySiteFileDto>());
        for (int at = 0, size = items.Count; at < items.Count;)
        {
            var some = items.Skip(at).Take(size).ToList();
            try
            {
                var asked = ProxyModules.WriteAll(target.Proxy.Kind, place, request, some.SelectMany(i => i.Sites).Select(s => s.Site), await WatchAsync(some, ct));
                var (order, lines) = await modules.RehearseAsync(user, asked, ConfigPath(target.Proxy), ct);
                orders.Add(new ModuleOrder(order, some.Count));
                files.AddRange(lines);
                at += some.Count;
            }
            catch (ApiException ex) when (ex.ModuleCode == "too-many" && some.Count > 1)
            {
                size = (some.Count + 1) / 2;
            }
            catch (ApiException ex) when (ex.ModuleCode is not null)
            {
                throw NotRehearsed(target.Proxy, ex);
            }
        }

        await modules.EnsureSignableAsync(user, target.Proxy, orders.Count, ct);
        return await KeepAsync(target, user, items, pageHost, ct, orders, files);
    }

    private static ApiException NotRehearsed(ReverseProxyDto proxy, ApiException error) =>
        ApiException.InvalidState(F(Messages.Error_ProxySite_Write, proxy.Name, ModuleErrors.Said(error)));

    /// <summary>
    ///     Seconds that the module leaves to confirm a change before it puts the old file back: when the site is to go on serving wilco, and answers now by its
    ///     name. 0: nothing to confirm.
    /// </summary>
    private async Task<int> WatchAsync(IReadOnlyList<Item> items, CancellationToken ct)
    {
        var own = await WilcoHostAsync(ct);
        var isWatched = items.SelectMany(i => i.Sites).Any(s => s.Change != ReverseProxySiteChange.Remove && ReverseProxyEditRules.ServesWilco(s.Claims ?? s.Hosts, own));
        return isWatched && await AnswersByItsNameAsync(ct) ? (int)Math.Clamp(ApplyWait.TotalSeconds * 2, 30, 600) : 0;
    }

    /// <summary>wilco reached through its own address, as its users do.</summary>
    private async Task<bool> AnswersByItsNameAsync(CancellationToken ct)
    {
        try
        {
            return (await publicAddress.TestAsync(null, ct)).SameInstance;
        }
        catch (ApiException)
        {
            return false;
        }
    }

    /// <summary>
    ///     The orders that were shown, one after the other. Refused before anything is written: an error. After that, the first one that does not write all its
    ///     sites is the last: the sites of the others are told as not done.
    /// </summary>
    private async Task OrderItemsAsync(ReverseProxyTarget target, Pending pending, AppUser user, List<(Item Item, ReverseProxyWriteOutcome Outcome)> outcomes, CancellationToken ct)
    {
        await modules.EnsureSignableAsync(user, target.Proxy, pending.Orders.Count, ct);
        foreach (var (order, count) in pending.Orders)
        {
            var items = pending.Items.Skip(outcomes.Count).Take(count).ToList();
            try
            {
                outcomes.AddRange(await OrderAsync(target.Proxy, order, items, user, ct));
            }
            catch (ApiException ex) when (outcomes.Count > 0)
            {
                // Perhaps done: to check, never "nothing was written".
                outcomes.AddRange(items.Select(i => (i, ex.AnswerLost ? ReverseProxyWriteOutcome.ToCheck(ex.Message) : ReverseProxyWriteOutcome.NotDone(ex.Message))));
            }
            catch (ApiException ex) when (!IsHeld(ex))
            {
                await AuditAllAsync(user, target, pending.Items, false, ex.Message);
                await RefreshAsync(target.Proxy.Id, ct);
                throw;
            }

            if (outcomes.All(o => o.Outcome.Applied))
                continue;
            outcomes.AddRange(pending.Items.Skip(outcomes.Count).ToList().Select(i => (i, ReverseProxyWriteOutcome.NotDone(Messages.ProxySite_StoppedBefore))));
            return;
        }
    }

    /// <summary>What an order did to its sites; an error if it did nothing, or if nobody knows.</summary>
    private async Task<IReadOnlyList<(Item Item, ReverseProxyWriteOutcome Outcome)>> OrderAsync(ReverseProxyDto proxy, ModuleCallRequest order, IReadOnlyList<Item> items,
        AppUser user, CancellationToken ct)
    {
        ProxyWritten written;
        try
        {
            written = await modules.WriteAsync(user, order, ct);
        }
        catch (ApiException ex) when (ex.Code == ModuleErrorCodes.Failed)
        {
            if (ex.ModuleCode == "changed")
                throw ApiException.Conflict(Messages.Error_ProxySite_Changed);
            var told = OfModule(ex.ModuleCode, ex.Context) ?? throw ApiException.BadRequest(F(Messages.Error_ProxySite_Write, proxy.Name, ModuleErrors.Said(ex)));
            return [.. items.Select(i => (i, told))];
        }

        // Null: nothing to confirm, or wilco answered; otherwise, whether the old file is back.
        var isBack = written.Change is { } change
            ? await modules.SettleAsync(user, order.Place, change, ApplyWait, TimeSpan.FromSeconds(order.Arguments["confirm-seconds"].GetInt32()), AnswersByItsNameAsync, ct)
            : null;
        return
        [
            .. items.Select(item => (item, written.NotApplied?.FirstOrDefault(r => item.Sites.Any(s => ProxyModules.ServiceOf(proxy.Kind, s.Site) == r.Site)) is { } refused
                ? OfModule(refused.Code, refused.Reason) ?? ReverseProxyWriteOutcome.PutBack(refused.Reason)
                : isBack switch
                {
                    null => ReverseProxyWriteOutcome.Done, true => ReverseProxyWriteOutcome.PutBack(Messages.ProxySite_WilcoSilent),
                    _ => ReverseProxyWriteOutcome.ToCheck(Messages.ProxySite_WilcoSilent)
                }))
        ];
    }

    /// <summary>What the code of a module says of the old file; null: nothing was written.</summary>
    private static ReverseProxyWriteOutcome? OfModule(string? code, string? reason) => code switch
    {
        "rolled-back" => ReverseProxyWriteOutcome.PutBack(reason), "to-check" => ReverseProxyWriteOutcome.ToCheck(reason), _ => null
    };

    /// <summary>The order waits for a passkey or for the arming: its module was asked nothing, and the same preview serves again.</summary>
    private static bool IsHeld(ApiException error) => error.Code is ApiErrorCodes.PasskeySignatureRequired or ApiErrorCodes.DatacenterLocked;
}
