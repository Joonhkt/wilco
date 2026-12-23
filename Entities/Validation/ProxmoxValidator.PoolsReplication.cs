using Entities.Models;
using Entities.Resources;

namespace Entities.Validation;

/// <summary>Resource pools, replications and HA rule comments (shared by front end + API).</summary>
public static partial class ProxmoxValidator
{
    /// <summary>Comment of a pool or an HA rule: longest length (Proxmox sets nothing, one line is enough).</summary>
    public const int MaxPveCommentLength = 255;

    /// <summary>Highest throughput of a replication, in MB/s (like the other throughputs: 10,240 MB/s).</summary>
    public const double MaxReplicationRate = 10_240;

    /// <summary>Pool: identifier mandatory (checked at creation only), comment, VMs and storages without duplicates.</summary>
    public static string? Pool(PoolRequest request, bool isCreate)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (isCreate && (string.IsNullOrWhiteSpace(request.Id) || PoolId(request.Id) is not null))
            return Messages.Validation_PoolId;
        if (RuleComment(request.Comment) is { } comment)
            return comment;
        if (request.VmIds is null || request.Storages is null || request.VmIds.Any(v => v <= 0) || request.VmIds.Distinct().Count() != request.VmIds.Count)
            return Messages.Validation_PoolId;
        return request.Storages.Any(s => StorageId(s) is not null) || request.Storages.Distinct(StringComparer.Ordinal).Count() != request.Storages.Count
            ? Messages.Validation_StorageId
            : null;
    }

    /// <summary>Change of a replication: Proxmox calendar, throughput from 1 to 10,240 MB/s or empty, one-line comment.</summary>
    public static string? ReplicationJob(ReplicationJobRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (BackupSchedule(request.Schedule) is { } schedule)
            return schedule;
        if (request.Rate is { } rate && (double.IsNaN(rate) || rate < 1 || rate > MaxReplicationRate))
            return Messages.Validation_ReplicationRate;
        return RuleComment(request.Comment);
    }

    /// <summary>Proxmox comment (pool, HA rule, replication): empty accepted, otherwise one line of 255 characters at most.</summary>
    public static string? RuleComment(string? comment) =>
        comment is null || (comment.Length <= MaxPveCommentLength && !comment.Contains('\n', StringComparison.Ordinal) && !comment.Contains('\r', StringComparison.Ordinal))
            ? null
            : Messages.Validation_PoolComment;
}
