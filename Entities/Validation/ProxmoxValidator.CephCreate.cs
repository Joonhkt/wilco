using System.Globalization;
using System.Numerics;
using Entities.Models;
using Entities.Resources;

namespace Entities.Validation;

/// <summary>
///     "New pool" and "New CephFS" (Ceph page): shape of each field, shared by the window (while typing) and the API
///     (revalidated). What depends on Ceph (name already taken, nodes with OSDs, metadata servers): <see cref="Services.CephCreateRules" />.
/// </summary>
public static partial class ProxmoxValidator
{
    /// <summary>Copies of a pool at most (Proxmox bounds for size and min_size).</summary>
    public const int MaxCephCopies = 7;

    /// <summary>PGs of a pool at most (Proxmox bound).</summary>
    public const int MaxCephPgNum = 32768;

    /// <summary>PGs of the data pool of a CephFS at least (Proxmox bound).</summary>
    public const int MinCephFsPgNum = 8;

    /// <summary>Target size of a pool at most, in GiB (1 PiB).</summary>
    public const long MaxCephTargetGib = 1L << 20;

    /// <summary>Uses of a pool, as Proxmox writes them.</summary>
    public static readonly IReadOnlyList<string> CephApplications = ["rbd", "cephfs", "rgw"];

    /// <summary>Name of a new pool: message, or null if it is fine.</summary>
    public static string? CephNewPoolName(string? value) =>
        value is not null && RegexPatterns.CephNewPoolName().IsMatch(value) ? null : Messages.CephCreate_PoolName;

    /// <summary>Name of a new CephFS: message, or null if it is fine.</summary>
    public static string? CephFsName(string? value) =>
        value is not null && RegexPatterns.CephFsName().IsMatch(value) ? null : Messages.CephCreate_FsName;

    /// <summary>Copies (size) from 1 to <see cref="MaxCephCopies" />.</summary>
    public static string? CephCopies(int size) => size is >= 1 and <= MaxCephCopies
        ? null
        : string.Format(CultureInfo.CurrentCulture, Messages.CephCreate_Size, MaxCephCopies);

    /// <summary>Minimum of copies to write (min_size): from 1 to <see cref="MaxCephCopies" />, never above the copies.</summary>
    public static string? CephMinCopies(int minSize, int size) =>
        minSize is < 1 or > MaxCephCopies ? string.Format(CultureInfo.CurrentCulture, Messages.CephCreate_MinRange, MaxCephCopies)
        : minSize > size ? string.Format(CultureInfo.CurrentCulture, Messages.CephCreate_MinAboveSize, minSize, size)
        : null;

    /// <summary>PG: a power of 2 from <paramref name="min" /> to <see cref="MaxCephPgNum" />; null (Proxmox default) is fine.</summary>
    public static string? CephPgNum(int? pgNum, int min = 1) =>
        pgNum is null || pgNum >= min && pgNum <= MaxCephPgNum && BitOperations.IsPow2(pgNum.Value)
            ? null
            : string.Format(CultureInfo.CurrentCulture, Messages.CephCreate_PgNum, min, MaxCephPgNum);

    /// <summary>Target size in whole GiB, from 1 to <see cref="MaxCephTargetGib" />; null (none) is fine.</summary>
    public static string? CephTargetGib(long? gib) => gib is null or >= 1 and <= MaxCephTargetGib
        ? null
        : string.Format(CultureInfo.CurrentCulture, Messages.CephCreate_TargetSize, MaxCephTargetGib.ToString("N0", CultureInfo.CurrentCulture));

    /// <summary>"New pool", shape only: first message, or null.</summary>
    public static string? CephPoolCreate(CephPoolCreateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return CephNewPoolName(request.Name)
               ?? CephCopies(request.Size)
               ?? CephMinCopies(request.MinSize, request.Size)
               ?? CephPgNum(request.PgNum)
               ?? CephTargetGib(request.TargetGib)
               ?? (CephApplications.Contains(request.Application, StringComparer.Ordinal) ? null : Messages.CephCreate_Application)
               ?? (request.Autoscale is "on" or "warn" or "off" ? null : Messages.CephCreate_Autoscale)
               ?? (request.CrushRule is null || RegexPatterns.CephPoolName().IsMatch(request.CrushRule) ? null : Messages.CephCreate_Rule);
    }

    /// <summary>"New CephFS", shape only: first message, or null.</summary>
    public static string? CephFsCreate(CephFsCreateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return CephFsName(request.Name)
               ?? CephPgNum(request.PgNum, MinCephFsPgNum)
               ?? (request.MdsNodes is null || request.MdsNodes.All(n => n is not null && RegexPatterns.NodeName().IsMatch(n)) ? null : Messages.CephCreate_MdsNodeInvalid);
    }
}
