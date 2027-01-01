using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Content of a datastore: groups and backups of each namespace, matched against the VMs of the datacenters (<see cref="PbsContentRules" />),
///     inconsistent owner, last vzdump failure, VMID collisions. Nothing is modified.
/// </summary>
internal sealed partial class PbsService
{
    private async Task<PbsDatastoreContentDto> ReadContentAsync(DatacenterRecord server, string store, bool refresh, CancellationToken ct)
    {
        var reader = clients.CreateReader(server);
        var warnings = new List<string>();

        var (namespaces, isPartial) = await NamespacesAsync(reader, store, ct);
        // The root is always read, even if the list of namespaces does not mention it.
        var nsList = (namespaces ?? []).Select(n => PbsContentRules.Namespace(n.Ns)).Prepend("").Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).ToList();
        if (namespaces is null)
            warnings.Add(F(Messages.Pbs_Content_NamespacesUnreadable, store));
        if (isPartial)
            warnings.Add(F(Messages.Pbs_Content_NamespacesNotAll, store));

        var readSnapshots = settings.GetBoolean(PbsSettings.ReadSnapshots);
        var perNamespace = await PerNamespaceAsync(nsList, ReadNamespaceAsync, ct);
        warnings.AddRange(perNamespace.Select(p => p.Warning).OfType<string>());

        async Task<(IReadOnlyList<PbsGroupDto> Groups, IReadOnlyList<PbsSnapshot>? Snapshots, string? Warning)> ReadNamespaceAsync(string ns)
        {
            try
            {
                var (groups, isPartial) = await ReadGroupsAsync(reader, store, ns, ct);
                var warning = isPartial ? F(Messages.Pbs_Content_NamespaceUnreadable, PbsContentRules.NamespaceLabel(ns), Messages.PbsOps_GroupNotWhole) : null;
                if (!readSnapshots || groups.Count == 0)
                    return (groups, null, warning);
                try
                {
                    var (snapshots, isCut) = await SnapshotsAsync(reader, store, NsQuery(ns), ct);
                    if (!isCut)
                        return (groups, snapshots, warning);
                    // Sizes, verifications and protections are only drawn from a group whose backups are all there.
                    var read = snapshots.ToLookup(s => (s.BackupType, s.BackupId));
                    return (groups, [.. groups.Where(g => g.Count > 0 && read[(g.BackupType, g.BackupId)].Count() >= g.Count).SelectMany(g => read[(g.BackupType, g.BackupId)])],
                        warning ?? F(Messages.Pbs_Content_SnapshotsUnreadable, PbsContentRules.NamespaceLabel(ns), Messages.PbsOps_GroupNotWhole));
                }
                catch (ApiException ex)
                {
                    return (groups, null, F(Messages.Pbs_Content_SnapshotsUnreadable, PbsContentRules.NamespaceLabel(ns),
                        ex.Message));
                }
            }
            catch (ApiException ex)
            {
                return ([], null, F(Messages.Pbs_Content_NamespaceUnreadable, PbsContentRules.NamespaceLabel(ns), ex.Message));
            }
        }

        var writerSet = await writers.GetWritersAsync(refresh, ct);
        warnings.AddRange(writerSet.Warnings);
        var storeWriters = writerSet.For(server).Where(w => w.Datastore == store).ToList();
        var unread = new HashSet<string>(StringComparer.Ordinal);
        var guests = await GuestsAsync(warnings, unread, ct);
        var failures = await FailuresAsync(refresh, ct);
        var (repositoryServer, repositoryPort) = RepositoryServer(server, null);

        var raw = perNamespace.SelectMany(p => p.Groups.Select(g => (Group: g, Snapshots: p.Snapshots)))
            .Select(g => (Group: g.Group, g.Snapshots, Match: PbsContentRules.Match(g.Group.BackupType, g.Group.BackupId, g.Group.Namespace, storeWriters, guests, unread))).ToList();
        var births = await BirthsAsync(raw.Where(r => r.Match.Kind is PbsMatchKind.Matched or PbsMatchKind.Probable).Select(r => r.Match.DatacenterId!), ct);
        var margin = TimeSpan.FromSeconds(settings.GetInteger(PbsSettings.EarlierGuestMarginSeconds));
        var groups = raw.Select(r =>
        {
            var g = r.Snapshots is null ? r.Group : Enrich(r.Group, r.Snapshots, null);
            // Group of a former VM with the same number: marked as such, never orphaned.
            var creation = Creation(births, r.Match);
            var match = PbsContentRules.MarkEarlierGuest(r.Match, g.Comment, g.LastBackup, creation, margin);
            // Number reused: the backups of the previous VM count neither in the sizes nor in the restore test (N1).
            var ownSince = match.OfEarlierGuest ? null : GuestCreationRules.OwnSince(creation, margin);
            if (r.Snapshots is not null && ownSince is not null)
                g = Enrich(r.Group, r.Snapshots, ownSince);
            var alert = PbsContentRules.OwnerAlert(g.BackupType, g.BackupId, g.Namespace, g.Owner, match, storeWriters, repositoryServer,
                repositoryPort, unread);
            var failure = match is { Kind: PbsMatchKind.Matched or PbsMatchKind.Probable }
                ? PbsContentRules.OpenFailure(failures, match.DatacenterId, match.VmId, g.LastBackup)
                : null;
            if (failure is { OwnerCheck: true })
                alert = alert is not null ? alert with { ConfirmedByTask = true } : AlertFromTask(g, failure, repositoryServer, repositoryPort, store)
                    ?.WithContested(PbsContentRules.Contested(g.BackupType, g.BackupId, g.Namespace, g.Owner ?? "", failure.DatacenterId, match, storeWriters, unread));
            // Storages of another datacenter that could not be read or told apart: it may write the same number here.
            if (alert is { Contested: null } && writerSet.MayWrite(alert.DatacenterId, alert.Storage) is { Count: > 0 } maybe)
                alert = alert.WithContested(F(Messages.Pbs_Owner_Contested, $"{g.BackupType}/{g.BackupId}", ObjectList.Block(maybe)));
            return g with { Match = match, OwnerAlert = alert, LastFailure = failure, OwnSince = ownSince };
        }).ToList();

        var access = await ReadAccessAsync(server, reader, [store], refresh, ct);
        return new PbsDatastoreContentDto
        {
            Store = store,
            Namespaces = nsList,
            Groups = groups,
            Writers = storeWriters,
            Warnings = warnings,
            AccessLimited = access.PermissionsRead && access.Checks.Any(c => c is { Privilege: PbsPrivileges.DatastoreAudit, Granted: false }),
            ReadAt = time.GetUtcNow()
        };
    }

    /// <summary>
    ///     Births from the wilco log of the given datacenters (database, no Proxmox read): along with the creation kept in memory
    ///     (<see cref="Proxmox.GuestCreationCache" />), they date the current VM of each number for <see cref="PbsContentRules.MarkEarlierGuest" />.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, IReadOnlyList<GuestCreationRow>>> BirthsAsync(IEnumerable<string> datacenterIds, CancellationToken ct)
    {
        var ids = datacenterIds.Distinct(StringComparer.Ordinal).ToList();
        var rows = await Task.WhenAll(ids.Select(id => Proxmox.GuestCreationReader.JournalAsync(auditLog, id, settings, ct)));
        return ids.Zip(rows).ToDictionary(p => p.First, p => p.Second, StringComparer.Ordinal);
    }

    /// <summary>Known creation of the matched VM: the most recent of the log and memory (kept "meta: ctime" included); null without any trace.</summary>
    private GuestCreation? Creation(IReadOnlyDictionary<string, IReadOnlyList<GuestCreationRow>> births, PbsGuestMatchDto match)
    {
        if (match is not { DatacenterId: { } dc, VmId: { } vmId })
            return null;
        var known = creations?.Known(dc, vmId);
        var journal = births.TryGetValue(dc, out var rows) ? GuestCreationRules.FromAudit(rows, vmId) : null;
        var creation = new GuestCreation(GuestCreationRules.CreatedAt(journal, known?.Exact), known?.Meta);
        return creation.Unknown ? null : creation;
    }

    /// <summary>
    ///     Alert drawn from the vzdump log alone ("backup owner check failed (bkp@pbs != root@pam)") when no known storage let it be
    ///     foreseen: the owner quoted must be that of the group.
    /// </summary>
    private static PbsOwnerAlertDto? AlertFromTask(PbsGroupDto group, PbsBackupFailureDto failure, string repositoryServer, int? repositoryPort,
        string store) =>
        PbsContentRules.OwnerCheckFailure(failure.Message) is { } refused && refused.Owner == group.Owner
            ? new PbsOwnerAlertDto
            {
                Owner = refused.Owner, ExpectedOwner = refused.Writer, DatacenterId = failure.DatacenterId, DatacenterName = failure.DatacenterName,
                ChangeOwnerCommand = PbsContentRules.ChangeOwnerCommand($"{group.BackupType}/{group.BackupId}", refused.Writer, group.Namespace,
                    repositoryServer, store, repositoryPort),
                ConfirmedByTask = true
            }
            : null;

    /// <summary>
    ///     VMs and CTs of all datacenters (cached inventory); an unreachable datacenter is reported and noted in
    ///     <paramref name="unread" /> (its groups are not called orphaned), the others are used.
    /// </summary>
    private async Task<IReadOnlyList<GuestSummary>> GuestsAsync(List<string> warnings, HashSet<string> unread, CancellationToken ct)
    {
        var all = await datacenters.GetAllAsync(ct);
        var perDatacenter = await Task.WhenAll(all.Select(async dc =>
        {
            try
            {
                return (Guests: await inventory.GetGuestsAsync(dc, ct), Warning: (string?)null);
            }
            catch (ApiException ex)
            {
                lock (unread)
                    unread.Add(dc.Id);
                return ([], F(Messages.Pbs_Content_GuestsUnreadable, dc.Name, ex.Message));
            }
        }));
        warnings.AddRange(perDatacenter.Select(p => p.Warning).OfType<string>());
        return perDatacenter.SelectMany(p => p.Guests).ToList();
    }

    private async Task<IReadOnlyList<PbsBackupFailureDto>> FailuresAsync(bool refresh, CancellationToken ct)
    {
        try
        {
            return await writers.GetVzdumpFailuresAsync(refresh, ct);
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Échecs vzdump illisibles : {Message}", ex.Message);
            return [];
        }
    }

    /// <summary>
    ///     Other datacenters that write to the same datastore and namespace of the same PBS, and have there a VM with the same VMID and type:
    ///     their backups fall into the same group.
    /// </summary>
    private async Task<IReadOnlyList<string>> CollisionsAsync(PbsWriterSet set, PbsWriterSource source, DatacenterRecord? server, GuestSummary guest,
        CancellationToken ct)
    {
        if (server is null)
            return [];
        var others = set.Writers
            .Where(w => w.Dto.DatacenterId != source.Dto.DatacenterId && w.Dto.Datastore == source.Dto.Datastore && w.Dto.Namespace == source.Dto.Namespace
                        && PbsWriterMatcher.Matches(server, w.Dto.Server, w.Port, w.Fingerprint))
            .Select(w => w.Dto.DatacenterId)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var collisions = new List<string>();
        foreach (var id in others)
        {
            if (await datacenters.GetAsync(id, ct) is not { } dc)
                continue;
            try
            {
                if ((await inventory.GetGuestsAsync(dc, ct)).FirstOrDefault(g => g.VmId == guest.VmId && g.Type == guest.Type && !g.IsTemplate) is { } other)
                    collisions.Add(Words.Labeled(dc.Name, other.Name));
            }
            catch (ApiException ex)
            {
                // Inventory unreadable: a VM with the same number may exist there; when in doubt, collision (the group is not deleted with the VM).
                logger.LogInformation("Inventaire de {Datacenter} illisible : {Message}", dc.Name, ex.Message);
                collisions.Add(F(Messages.Pbs_Collision_Unread, dc.Name));
            }
        }

        return collisions;
    }

    /// <summary>Address and port of the PBS for the change-owner command: those of the PVE storage, otherwise those of the server's URL.</summary>
    private static (string Host, int? Port) RepositoryServer(DatacenterRecord server, PbsWriterDto? writer)
    {
        if (writer is { Server.Length: > 0 })
            return (writer.Server, writer.Port);
        return Uri.TryCreate(server.ApiUrl, UriKind.Absolute, out var uri) ? (uri.Host.Trim('[', ']'), uri.Port) : (server.ApiUrl, null);
    }

    /// <summary>Namespaces of a datastore (null: unreadable), and whether some may be missing.</summary>
    private static async Task<(List<PbsNamespaceItem>? List, bool IsPartial)> NamespacesAsync(ProxmoxClient reader, string store, CancellationToken ct)
    {
        try
        {
            return await reader.GetListAsync<List<PbsNamespaceItem>>(DatastorePath(store) + "/namespace", null, null, ct);
        }
        catch (ApiException)
        {
            return (null, false);
        }
    }

    private static async Task<(IReadOnlyList<PbsGroupDto> Groups, bool IsPartial)> ReadGroupsAsync(ProxmoxClient reader, string store, string ns, CancellationToken ct)
    {
        var (groups, isPartial) = await reader.GetListAsync<List<PbsGroup>>(DatastorePath(store) + "/groups", NsQuery(ns), null, ct);
        return (groups
            .Select(g => GroupDto(g, ns))
            .OrderBy(g => g.BackupType, StringComparer.Ordinal)
            .ThenBy(g => int.TryParse(g.BackupId, CultureInfo.InvariantCulture, out var id) ? id : int.MaxValue)
            .ThenBy(g => g.BackupId, StringComparer.Ordinal)
            .ToList(), isPartial);
    }

    internal static PbsGroupDto GroupDto(PbsGroup group, string ns) => new()
    {
        BackupType = group.BackupType,
        BackupId = group.BackupId,
        Namespace = ns,
        // An empty group carries 0, not a missing field: never saved, not "in 1970".
        LastBackup = group.LastBackup is { } last and > 0 ? PbsUnixTime.FromSeconds(last) : null,
        Count = group.BackupCount ?? 0,
        Owner = group.Owner,
        Comment = group.Comment
    };

    /// <summary>Sizes and verifications of a group, from the snapshots of its namespace; those before <paramref name="ownSince" /> (previous VM with the same number) are discarded.</summary>
    private static PbsGroupDto Enrich(PbsGroupDto g, IReadOnlyList<PbsSnapshot> snapshots, DateTimeOffset? ownSince)
    {
        var list = snapshots.Where(s => s.BackupType == g.BackupType && s.BackupId == g.BackupId
                                        && (ownSince is not { } since || PbsUnixTime.FromSeconds(s.BackupTime) >= since))
            .OrderByDescending(s => s.BackupTime).ToList();
        if (list.Count == 0)
            return g;
        var last = list[0];
        return g with
        {
            SnapshotsRead = true,
            LastSize = last.Size,
            PreviousSize = list.Count > 1 ? list[1].Size : null,
            TotalSize = list.Sum(s => s.Size ?? 0),
            LastVerification = VerificationState(last.Verification),
            FailedVerifications = list.Count(s => VerificationState(s.Verification) == "failed"),
            ProtectedCount = list.Count(s => s.Protected == true),
            Comment = g.Comment ?? last.Comment
        };
    }
}
