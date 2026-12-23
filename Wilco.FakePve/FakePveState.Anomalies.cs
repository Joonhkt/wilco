namespace Wilco.FakePve;

/// <summary>
///     Unexpected Proxmox responses, for the tests: an API endpoint that answers 200 with a "data" field of a shape other than the
///     expected one (object instead of a list), like a newer Proxmox version or a proxy that rewrites the response. Disabled
///     by default: the demo never has any.
/// </summary>
public sealed partial class FakePveState
{
    private bool _MalformedBackupListings;

    /// <summary>
    ///     Test: backup listings (<c>GET /nodes/{node}/storage/{storage}/content?content=backup</c>) answer 200 with
    ///     <c>{"data":{"x":1}}</c> instead of the list of backups. <c>false</c>: the real response comes back.
    /// </summary>
    public void MalformBackupListings(bool malformed)
    {
        lock (_Lock)
            _MalformedBackupListings = malformed;
    }

    /// <summary>
    ///     Content of a storage, or the non-conforming response set by <see cref="MalformBackupListings" />; <paramref name="pbs" />: the
    ///     backups read from the fake PBS for the linked "pbs" storage (<see cref="FakePbsLink" />).
    /// </summary>
    internal object StorageContentData(string node, string storage, string? content, int? vmId, IReadOnlyList<FakeBackup>? pbs = null)
    {
        bool malformed;
        lock (_Lock)
            malformed = _MalformedBackupListings && content is null or "backup";
        return malformed ? new Dictionary<string, object?> { ["x"] = 1 } : StorageContent(node, storage, content, vmId, pbs);
    }
}
