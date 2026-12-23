using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Pure core of the creator of a VM (Reports › Vulnerabilities, "My VMs"): read from the audit journal, never guessed. A VM created in
///     Proxmox, or before the journal starts, has no known creator.
/// </summary>
public static partial class GuestCreatorRules
{
    /// <summary>Actions that create a VM (or make it disappear): New VM, Clone (the Lab clones), Restore as a new VM, Delete.</summary>
    public static readonly IReadOnlyList<string> Actions = [AuditActions.VmCreate, AuditActions.Clone, AuditActions.Restore, AuditActions.Destroy];

    /// <summary>Number of the VM that this entry gave birth to; null if it creates none (deletion, restore of an existing VM).</summary>
    public static int? CreatedVmId(GuestCreationRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var text = row.Action switch
        {
            // New VM: the entry carries the VM being born.
            AuditActions.VmCreate => row.EntityId,
            // Clone: the entry carries the source; "100 → 130 "nom"" gives the copy.
            AuditActions.Clone => Clone().Match(row.Details ?? "") is { Success: true } clone ? clone.Groups["id"].Value : null,
            // Restore as a new VM: "…; nouvelle machine=130; …"; without this mention, it is an in-place restore.
            AuditActions.Restore => Restore().Match(row.Details ?? "") is { Success: true } restore ? restore.Groups["id"].Value : null,
            _ => null
        };
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;
    }

    /// <summary>
    ///     VMs (datacenter, number) that <paramref name="userId" /> created: the last creation of each number is theirs, and the VM has not
    ///     been deleted since (the number may be reused by another one).
    /// </summary>
    public static IReadOnlySet<(string DatacenterId, int VmId)> CreatedBy(IEnumerable<GuestCreationRow> rows, string userId)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var last = new Dictionary<(string, int), (long Id, string UserId)>();
        var destroyed = new Dictionary<(string, int), long>();
        foreach (var row in rows)
        {
            if (row.Action == AuditActions.Destroy)
            {
                if (int.TryParse(row.EntityId, NumberStyles.None, CultureInfo.InvariantCulture, out var gone))
                    destroyed[(row.DatacenterId, gone)] = Math.Max(destroyed.GetValueOrDefault((row.DatacenterId, gone)), row.Id);
            }
            else if (CreatedVmId(row) is { } id && (!last.TryGetValue((row.DatacenterId, id), out var known) || known.Id < row.Id))
                last[(row.DatacenterId, id)] = (row.Id, row.UserId);
        }

        return last.Where(x => x.Value.UserId == userId && destroyed.GetValueOrDefault(x.Key) < x.Value.Id).Select(x => x.Key).ToHashSet();
    }

    [GeneratedRegex(@"^\s*\d+\s*→\s*(?<id>\d+)\b")]
    private static partial Regex Clone();

    [GeneratedRegex(@"nouvelle machine=(?<id>\d+)\b")]
    private static partial Regex Restore();
}
