namespace Wilco.Services;

/// <summary>Filters of the Docker page kept when leaving it: datacenter tab, search, Status, Stack, Host, Image.</summary>
internal sealed record DockerListSnapshot(string DatacenterId, string Search, IReadOnlySet<string> States, IReadOnlySet<string> Hosts,
    IReadOnlySet<string> StackNames, IReadOnlySet<string> Images);

/// <summary>
///     Back to the Docker page from the page of a stack or a host ("‹ Docker"): the list comes back with its filters, like
///     the inventory from the VM page (<see cref="InventoryReturnState" />). An ordinary opening of the Docker page starts from scratch.
/// </summary>
internal sealed class DockerReturnState
{
    private DockerListSnapshot? _Saved;
    private bool _RestoreRequested;

    public void Save(DockerListSnapshot snapshot) => _Saved = snapshot;

    /// <summary>The next display of the Docker page takes back the kept filters.</summary>
    public void RequestRestore() => _RestoreRequested = _Saved is not null;

    /// <summary>Filters to take back, only once; null for an ordinary opening.</summary>
    public DockerListSnapshot? TakeRestore()
    {
        if (!_RestoreRequested)
            return null;
        _RestoreRequested = false;
        return _Saved;
    }
}
