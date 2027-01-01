using Wilco.Connecteur.Proxmox;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Approvals of the arming requests of tokens, read by the arming veto (<see cref="ProxmoxClientFactory.CreateWriter" />):
///     a write to Proxmox of a call by token goes through if a current approval of this token, on this datacenter, covers its action and its VM.
///     Never another token, never the person in the interface, never another action: the roles are still checked by the controllers.
/// </summary>
public interface ITokenArmingGrants
{
    Task<bool> AllowsAsync(AppUser user, DatacenterRecord datacenter, ProxmoxWrite write, CancellationToken ct);

    /// <summary>
    ///     Launch of a job by a token (bulk migration, bulk power): is each of the actions announced by its steps covered
    ///     by a current approval of this token on this datacenter? The job's writes then go through the veto again one by one.
    /// </summary>
    Task<bool> CoversAsync(AppUser user, DatacenterRecord datacenter, IReadOnlyCollection<TokenArmingWrite> writes, CancellationToken ct);

    /// <summary>
    ///     True if the call comes from an API key revoked since (or deleted): read again at each write, a job started by this key stops at its
    ///     next one even if it still holds its arming. A renewed key is not a revoked one: the key that replaced it counts. An expired key
    ///     lets its job end. False for the person in the interface.
    /// </summary>
    Task<bool> RevokedAsync(AppUser user, CancellationToken ct);
}

internal sealed class TokenArmingGrants(IDbContextFactory<WilcoDbContext> contexts, TimeProvider time, ILogger<TokenArmingGrants> logger,
    IServiceProvider? services = null) : ITokenArmingGrants
{
    /// <summary>
    ///     Mandates of the keys, read on use only: they read the inventory, which depends on the Proxmox client this veto is part of.
    /// </summary>
    private IApiTokenMandates? Mandates => services?.GetService<IApiTokenMandates>();

    public async Task<bool> AllowsAsync(AppUser user, DatacenterRecord datacenter, ProxmoxWrite write, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(datacenter);
        ArgumentNullException.ThrowIfNull(write);
        if (TokenArmingRules.Match(write.Method, write.Path, write.Form) is not { } matched)
            return false;

        var grant = (await GrantsAsync(user, datacenter, ct)).FirstOrDefault(g => g.Covers(matched));
        if (grant is null)
            // Without approval: a current mandate of the key on this action and this VM (checked again, counted, audited with its number).
            return Mandates is { } mandates && await mandates.UseAsync(user, datacenter, matched.Gesture, matched.VmId, ct) is not null;

        logger.LogInformation("Écriture {Method} {Path} sur {Datacenter} armée par la demande d'armement n° {Request} du jeton n° {Token}",
            write.Method, write.Path, datacenter.Name, grant.Id, user.TokenId);
        return true;
    }

    public async Task<bool> CoversAsync(AppUser user, DatacenterRecord datacenter, IReadOnlyCollection<TokenArmingWrite> writes, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(datacenter);
        ArgumentNullException.ThrowIfNull(writes);
        if (writes.Count == 0)
            return false;

        var grants = await GrantsAsync(user, datacenter, ct);
        foreach (var write in writes.Where(w => !grants.Any(g => g.Covers(w))))
            // Job action without approval: a current mandate of the key that covers it, consulted without being counted; each write of the job then
            // counts it and audits it at the veto (AllowsAsync).
            if (Mandates is not { } mandates || !await mandates.CoversAsync(user, datacenter, write.Gesture, write.VmId, ct))
                return false;

        logger.LogInformation("Job de {Count} geste(s) sur {Datacenter} armé par les demandes d'armement n° {Requests} du jeton n° {Token}",
            writes.Count, datacenter.Name, string.Join(", ", grants.Select(g => g.Id)), user.TokenId);
        return true;
    }

    public async Task<bool> RevokedAsync(AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (user.TokenId is not { } tokenId)
            return false;
        await using var db = await contexts.CreateDbContextAsync(ct);
        while (true)
        {
            var key = await db.ApiTokens.AsNoTracking().Where(t => t.Id == tokenId).Select(t => new { t.RevokedAt, t.RenewedAs }).FirstOrDefaultAsync(ct);
            if (key is { RevokedAt: null })
                return false;
            // A key is always replaced by a newer one: the chain ends.
            if (key?.RenewedAs is not { } next || next <= tokenId)
                return true;
            tokenId = next;
        }
    }

    /// <summary>
    ///     Current approvals of this token on this Proxmox VE datacenter; none for the person in the interface. An approval on a client of this
    ///     datacenter, or given to the call of an MCP tool, only holds in the tool that requested it, never for an API call.
    /// </summary>
    private async Task<IReadOnlyList<Grant>> GrantsAsync(AppUser user, DatacenterRecord datacenter, CancellationToken ct)
    {
        if (user.TokenId is not { } tokenId || datacenter.Kind != EndpointKind.Pve)
            return [];

        var now = time.GetUtcNow();
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.TokenArmingRequests.AsNoTracking()
            .Where(r => r.TokenId == tokenId && r.DatacenterId == datacenter.Id && r.TargetKind == TokenArmingTarget.Datacenter
                        && r.Content == null && r.State == TokenArmingState.Granted && r.GrantedUntil > now)
            .Select(r => new { r.Id, r.Gestures, r.VmIds, r.TargetNode })
            .ToListAsync(ct);
        return [.. rows.Select(r => new Grant(r.Id, TokenArmingRules.SplitText(r.Gestures), TokenArmingRules.SplitIds(r.VmIds), r.TargetNode))];
    }

    private sealed record Grant(long Id, IReadOnlyList<string> Gestures, IReadOnlyList<int> VmIds, string? TargetNode)
    {
        public bool Covers(TokenArmingWrite write) => TokenArmingRules.Covers(Gestures, VmIds, TargetNode, write);
    }
}
