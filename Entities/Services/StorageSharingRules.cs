namespace Entities.Services;

/// <summary>
///     Same network share declared by two datacenters (NFS: server and export; CIFS: server, share and subfolder): an archive read
///     on this storage may have been written by the other datacenter. A same server written as a name on one side and as an address on the other is not
///     recognized. Pure core, tested.
/// </summary>
public static class StorageSharingRules
{
    /// <summary>Key of the share; null for another type or a missing field (never "shared").</summary>
    public static string? ShareKey(string? type, string? server, string? export, string? share, string? subdir)
    {
        if (server?.Trim().ToLowerInvariant() is not { Length: > 0 } host)
            return null;
        return type switch
        {
            "nfs" when Path(export) is { } path => $"nfs|{host}|{path}",
            "cifs" when share?.Trim() is { Length: > 0 } name => $"cifs|{host}|{name.ToLowerInvariant()}|{(Path(subdir) ?? "/").ToLowerInvariant()}",
            _ => null
        };
    }

    /// <summary>Path without trailing "/", always with a leading "/"; null if it is empty.</summary>
    private static string? Path(string? value) => value?.Trim() is { Length: > 0 } path ? "/" + path.Trim('/') : null;
}
