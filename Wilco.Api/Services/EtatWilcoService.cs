using System.Diagnostics;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;
using Wilco.Api.Hubs;
using Wilco.Api.Portail;
using Wilco.Api.Tunnel;

namespace Wilco.Api.Services;

/// <summary>State of wilco: the flow diagram, its measures and its alerts; Health takes over the alerts.</summary>
public interface IEtatWilcoService
{
    /// <summary>Current measures: core, database, portal if configured, known connectors, sessions, audit chain (cached).</summary>
    Task<EtatWilcoDto> GetAsync(CancellationToken ct);

    /// <summary>Audit chain re-read from the genesis at the next read (key put back through the recovery code).</summary>
    void RelireChaine()
    {
    }
}

/// <summary>
///     Gathers the measures (reads only: no write, no Proxmox) and has them judged by <see cref="EtatWilcoRules" />. The database
///     is probed at each read (one query), the audit chain at most as often as its configured cache (Settings).
/// </summary>
internal sealed class EtatWilcoService(
    IDbContextFactory<WilcoDbContext> contexts,
    RegistreConnecteurs registre,
    ServiceEnrolement enrolements,
    EtatLienPortail portail,
    ConnexionsActives connexions,
    IDatacenterRepository datacenters,
    IAuditRepository audit,
    AuditChainVault chainVault,
    ISettingsService settings,
    Wilco.Api.Diagnostics.RequestTimings timings,
    PublicAddress.IPublicAddress publicAddress,
    TimeProvider time,
    ILogger<EtatWilcoService> logger) : IEtatWilcoService
{
    private const string CoreId = "core";
    private const string LocalConnectorId = "connector:local";
    private readonly AsyncTtlCache<ChaineLue> _Chaine = new(time);

    /// <summary>Last intact check: the next one starts from its heads (no. 51); null: from the genesis (startup, break).</summary>
    private AuditChainVerification? _Reprise;

    /// <summary>Goes up at each <see cref="RelireChaine" />: a check started before (previous key) keeps neither its resume point nor its heads.</summary>
    private int _Generation;

    private readonly Lock _RepriseLock = new();

    public void RelireChaine()
    {
        lock (_RepriseLock)
        {
            _Generation++;
            _Reprise = null;
        }

        _Chaine.Invalidate("chaine");
    }

    public async Task<EtatWilcoDto> GetAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var slowMs = settings.GetInteger(EtatWilcoSettings.SlowPingMs);
        var version = BuildVersion.Of(typeof(EtatWilcoService).Assembly);
        using var process = Process.GetCurrentProcess();
        var coreUptime = (long)(now - process.StartTime.ToUniversalTime()).TotalSeconds;

        var pieces = new List<EtatPieceDto>
        {
            new() { Id = "admins", Kind = EtatPieceKind.Admins, Name = "admins", Sessions = connexions.Nombre },
            new() { Id = CoreId, Kind = EtatPieceKind.Core, Name = "core", Version = version, UptimeSeconds = coreUptime },
            await ReadDatabaseAsync(slowMs, ct)
        };

        var link = portail.Lire();
        if (link.Configure)
            pieces.Add(PortalPiece(link, now, slowMs, version));

        // The connector of the core's stack: the one all writes currently go through (all-in-one).
        pieces.Add(new EtatPieceDto
        {
            Id = LocalConnectorId, Kind = EtatPieceKind.Connector, Name = "local", Local = true, Version = version, UptimeSeconds = coreUptime
        });
        pieces.AddRange(EtatWilcoSchema.ConnectorPieces(RemoteConnectors(), now));

        var chain = await ReadChainAsync(ct);
        var prod = (await datacenters.GetAllAsync(ct)).Where(d => d.Protection == DatacenterProtection.Production).Select(d => d.Name).ToList();
        var push = portail.DernierePoussee();
        var alerts = EtatWilcoRules.Alerts(pieces, prod, chain.Bilan, now, TimeSpan.FromSeconds(settings.GetInteger(EtatWilcoSettings.MuteAfterSeconds)),
            settings.GetInteger(EtatWilcoSettings.CertificateDays), push.Allegees, push.Ecartees,
            TimeSpan.FromMinutes(settings.GetInteger(EtatWilcoSettings.PortalMuteAfterMinutes)), now - TimeSpan.FromSeconds(coreUptime),
            Entities.Services.OutboundAddressRules.LoopbackAllowed, chainVault.LastFailure);
        return new EtatWilcoDto
        {
            At = now, Pieces = pieces, Alerts = alerts, PortalConfigured = link.Configure,
            RefreshSeconds = (int)settings.GetInteger(EtatWilcoSettings.RefreshSeconds), ChainCheckedAt = chain.Bilan is null ? null : chain.At,
            ChainBreaks = chain.Breaks, ChainBreakCount = chain.BreakCount,
            PublicUrl = publicAddress.Url,
            SlowRoutes = [.. timings.Slowest(10).Select(r => new EtatRouteLenteDto { Route = r.Route, Count = r.Count, P50 = r.P50, P95 = r.P95 })]
        };
    }

    private async Task<EtatPieceDto> ReadDatabaseAsync(long slowMs, CancellationToken ct)
    {
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            var start = time.GetTimestamp();
            var banner = await db.Database.SqlQueryRaw<string>("SELECT version() AS \"Value\"").FirstOrDefaultAsync(ct);
            var ping = (long)time.GetElapsedTime(start).TotalMilliseconds;
            var since = await db.Database.SqlQueryRaw<DateTimeOffset>("SELECT pg_postmaster_start_time() AS \"Value\"").FirstOrDefaultAsync(ct);
            return new EtatPieceDto
            {
                Id = "database", Kind = EtatPieceKind.Database, Name = "database", Level = EtatWilcoRules.LinkLevel(true, ping, slowMs), PingMs = ping,
                Version = EtatWilcoRules.PostgresVersion(banner), UptimeSeconds = (long)(time.GetUtcNow() - since).TotalSeconds
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("État de Wilco : base injoignable ({Message})", ex.Message);
            return new EtatPieceDto { Id = "database", Kind = EtatPieceKind.Database, Name = "database", Level = EtatNiveau.Down };
        }
    }

    private static EtatPieceDto PortalPiece((bool Configure, bool Connecte, DateTimeOffset? Depuis, DateTimeOffset? DernierEchange, DateTimeOffset? Echeance,
        TimeSpan? Ping, string? Hote) link, DateTimeOffset now, long slowMs, string coreVersion)
    {
        long? ping = link.Ping is { } p ? (long)p.TotalMilliseconds : null;
        return new EtatPieceDto
        {
            Id = "portal", Kind = EtatPieceKind.Portal, Name = "portal", Level = EtatWilcoRules.LinkLevel(link.Connecte, ping, slowMs), PingMs = link.Connecte ? ping : null,
            // The link does not carry the portal version: that of the core, which pushes the view (the same version shipped together).
            Version = coreVersion, UptimeSeconds = link.Connecte && link.Depuis is { } since ? (long)(now - since).TotalSeconds : null,
            LastContact = link.DernierEchange, CertificateExpires = link.Echeance, Address = link.Hote
        };
    }

    /// <summary>
    ///     Each linked remote connector (even if it has never connected since startup: "never seen"), plus those the tunnel knows
    ///     without enrollment; a cancelled, revoked or pending enrollment has no document.
    /// </summary>
    private List<EtatConnecteurFaits> RemoteConnectors()
    {
        var enrolled = enrolements.Tous.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var ids = enrolled.Values.Where(e => e.Etat == EtatEnrolement.Lie).Select(e => e.Id)
            .Union(registre.Tous.Select(c => c.Id).Where(id => !enrolled.ContainsKey(id)), StringComparer.Ordinal);
        var facts = new List<EtatConnecteurFaits>();
        foreach (var id in ids)
        {
            var connector = registre.Obtenir(id);
            enrolled.TryGetValue(id, out var enrolment);
            facts.Add(new EtatConnecteurFaits(id, enrolment?.Nom ?? id, enrolment?.Datacenters ?? [], connector.Connecte, connector.Bonjour?.VersionImage,
                connector.ConnecteDepuis, connector.DernierContact, connector.CertificatExpire, connector.Adresse,
                connector.MiseAJour is { } maj
                    ? new EtatMiseAJourDto
                    {
                        Window = maj.Fenetre, Pending = maj.Demandee, LastIssue = maj.Issue, LastCode = maj.Code, LastVersion = maj.Version, LastAt = maj.Le
                    }
                    : null));
        }

        return facts;
    }

    /// <summary>Head to be seen again during a resumed check: the last row written if it is not before the resume point.</summary>
    internal static byte[]? Required((long Id, byte[] Hash)? written, AuditChainResume? from) =>
        written is { } head && (from is null || head.Id >= from.Id) ? head.Hash : null;

    internal async Task<ChaineLue> ReadChainAsync(CancellationToken ct)
    {
        var ttl = TimeSpan.FromMinutes(settings.GetInteger(EtatWilcoSettings.ChainCacheMinutes));
        return await _Chaine.GetOrAddAsync("chaine", ttl, async token =>
        {
            try
            {
                // From the genesis at startup (heads kept in the vault: an end deleted while stopped shows), then from
                // the last intact check: only the new rows are re-read.
                // Last rows written by the API: noted BEFORE the read, they must be seen again; an end of the
                // log deleted after the last check therefore shows too.
                chainVault.SaveEvery = (int)settings.GetInteger(AuditSettings.HeadSaveEvery);
                // Read to the end: all the breaks (at most the configured number listed); a resumed read adds the new ones to them.
                var maxListed = (int)settings.GetInteger(AuditSettings.ChainBreaksListed);
                AuditChainVerification? previous;
                int generation;
                lock (_RepriseLock)
                {
                    previous = _Reprise;
                    generation = _Generation;
                }

                var heads = chainVault.KnownHeads;
                var written = chainVault.WrittenHeads;
                // End erased, noted at a write: read from the genesis, the missing row is required; nothing to resume until it is accepted or found again.
                var missing = chainVault.MissingHeads;
                if (missing != default)
                    previous = null;
                var pass = previous is null
                    ? await audit.VerifyChainAsync(missing.Entries ?? written.Entries?.Hash ?? heads.Entries, missing.Outcomes ?? written.Outcomes?.Hash ?? heads.Outcomes,
                        null, null, token, maxListed)
                    : await audit.VerifyChainAsync(Required(written.Entries, previous.Entries.Resume), Required(written.Outcomes, previous.Outcomes.Resume),
                        previous.Entries.Resume, previous.Outcomes.Resume, token, maxListed);
                var result = previous is null ? pass : previous.Then(pass, maxListed);
                // Re-read requested during this check: it carries the previous key, nothing of it is kept (neither resume point nor heads).
                lock (_RepriseLock)
                {
                    if (generation == _Generation)
                    {
                        _Reprise = pass.Resumable && (missing == default || pass.Intact) ? result : null;
                        if (pass.Intact)
                        {
                            chainVault.Remember(pass.Entries.Head, pass.Outcomes.Head);
                            if (missing != default)
                                chainVault.ClearMissing();
                        }
                    }
                }

                return new ChaineLue(Bilan(result), Ruptures(result, maxListed), result.Entries.BreakCount + result.Outcomes.BreakCount, time.GetUtcNow());
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Unreadable: no alert on a doubt (the unreachable database already has its own).
                logger.LogWarning("État de Wilco : chaîne d'audit non vérifiée ({Message})", ex.Message);
                return new ChaineLue(null, [], 0, time.GetUtcNow());
            }
        }, ct);
    }

    /// <summary>Page summary: changed key apart, first break of another kind (its row) for the broken chain alert.</summary>
    internal static EtatChaine Bilan(AuditChainVerification result)
    {
        var keyChanged = result.Entries.KeyChangedCount + result.Outcomes.KeyChangedCount;
        var others = result.Entries.BreakCount + result.Outcomes.BreakCount - keyChanged;
        var first = result.Entries.Breaks.Concat(result.Outcomes.Breaks).FirstOrDefault(b => b.Kind != AuditChainBreak.KeyChanged);
        return new EtatChaine(result.Intact, first?.Id, keyChanged > 0, others > 0);
    }

    /// <summary>Breaks of the two tables, log first, at most <paramref name="maxListed" /> in total.</summary>
    internal static IReadOnlyList<EtatRuptureDto> Ruptures(AuditChainVerification result, int maxListed) =>
    [
        .. result.Entries.Breaks.Select(b => (Outcomes: false, Break: b)).Concat(result.Outcomes.Breaks.Select(b => (Outcomes: true, Break: b)))
            .Take(maxListed)
            .Select(x => new EtatRuptureDto { Outcomes = x.Outcomes, Kind = x.Break.Kind, Line = x.Break.Id, At = x.Break.At, Count = x.Break.Count })
    ];

    internal sealed record ChaineLue(EtatChaine? Bilan, IReadOnlyList<EtatRuptureDto> Breaks, long BreakCount, DateTimeOffset At);
}
