using System.Security.Cryptography;
using System.Text.Json;
using Entities.Interfaces;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>How a person approved a schedule when they saved it.</summary>
public enum ScheduleArmedBy
{
    /// <summary>Under the usual arming (click or code), or where none is asked.</summary>
    Code,

    /// <summary>With a passkey: its proof is kept beside (<see cref="IPasskeyJobScopeStore" />).</summary>
    Passkey
}

/// <summary>
///     Arming of its own that a schedule carries, for as long as it exists: given when a person saves it, sealed with the master key together with what they
///     approved (all but its name). A row changed in any other way, or sealed under another key, has none: it waits to be saved again.
/// </summary>
internal sealed class ScheduleSeals(IEncryptionService encryption)
{
    public void Seal(ActionScheduleRow row, ScheduleArmedBy by) => row.Arming = Sealed(by, Content(row));

    public void Seal(ScheduledMaintenanceRow row, ScheduleArmedBy by) => row.Arming = Sealed(by, Content(row));

    /// <summary>Deletion of a snapshot, approved with the operation that took it.</summary>
    public void Seal(SnapshotExpiryRow row) => row.Arming = Sealed(ScheduleArmedBy.Code, Content(row));

    /// <summary>Null: not approved as it is.</summary>
    public ScheduleArmedBy? Read(ActionScheduleRow row) => Read(row.Arming, Content(row));

    /// <inheritdoc cref="Read(ActionScheduleRow)" />
    public ScheduleArmedBy? Read(ScheduledMaintenanceRow row) => Read(row.Arming, Content(row));

    /// <inheritdoc cref="Read(ActionScheduleRow)" />
    public ScheduleArmedBy? Read(SnapshotExpiryRow row) => Read(row.Arming, Content(row));

    private string? Sealed(ScheduleArmedBy by, string content) => encryption.Encrypt(Text(by, content));

    private ScheduleArmedBy? Read(string? arming, string content)
    {
        if (!encryption.IsEncrypted(arming))
            return null;
        string text;
        try
        {
            text = encryption.Decrypt(arming!);
        }
        catch (ArgumentException)
        {
            // Another master key (database put back on another machine), or altered.
            return null;
        }

        foreach (var by in Enum.GetValues<ScheduleArmedBy>())
            if (text == Text(by, content))
                return by;
        return null;
    }

    private static string Text(ScheduleArmedBy by, string content) => $"{by}:{content}";

    private static string Content(ActionScheduleRow row) => Digest("plan", row.Id, row.UserId, row.AccessJson, row.DatacenterId, row.Protection.ToString(),
        row.TargetKind.ToString(), row.TargetId, row.VmIdsJson, row.NodeNamesJson, row.StepsJson, row.WhenJson, Kept(row.TargetsSetAt), row.PbsArmed);

    private static string Content(ScheduledMaintenanceRow row) => Digest("maintenance", row.Id, row.UserId, row.AccessJson, row.DatacenterId, row.Protection.ToString(),
        row.Node, row.RequestJson, Kept(row.RunAt));

    private static string Content(SnapshotExpiryRow row) => Digest("snapshot", row.Id, row.UserId, row.AccessJson, row.DatacenterId, row.Protection.ToString(),
        row.VmId, row.VmType.ToString(), row.JobId, row.Snapshot, Kept(row.CreatedAt), Kept(row.DueAt));

    // PostgreSQL keeps microseconds.
    private static long? Kept(DateTimeOffset? at) => at?.UtcTicks / TimeSpan.TicksPerMicrosecond;

    private static string Digest(params object?[] content) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(content)));
}
