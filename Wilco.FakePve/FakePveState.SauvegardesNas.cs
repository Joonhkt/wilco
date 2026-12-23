namespace Wilco.FakePve;

/// <summary>
///     Note and protection of a backup of a non-PBS storage: PUT /nodes/{node}/storage/{storage}/content/{volume}
///     (<c>notes</c>, <c>protected</c> 0/1), <c>null</c> response like Proxmox; unknown volume: 500 "volume '…' does not exist".
/// </summary>
public sealed partial class FakePveState
{
    internal object? UpdateBackupVolume(string node, string storage, string volume, Dictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            var index = _Backups.FindIndex(b => b.VolId == volume && b.Storage == storage && _Storages.Any(s => s.Id == storage && s.IsOn(node)));
            if (index < 0)
                throw new FakePveException(500, $"volume '{volume}' does not exist");
            var backup = _Backups[index];
            if (form.TryGetValue("notes", out var notes))
                backup = backup with { Notes = notes.Length == 0 ? null : notes };
            if (form.TryGetValue("protected", out var flag))
                backup = backup with { Protected = flag is not ("0" or "") };
            _Backups[index] = backup;
            return null;
        }
    }
}

/// <summary>Route of the note and protection of a backup (FakePveState.SauvegardesNas).</summary>
internal static class FakePveBackupVolumesApi
{
    public static void Map(RouteGroupBuilder api, FakePveState state) =>
        api.MapPut("/nodes/{node}/storage/{storage}/content/{volume}", async (string node, string storage, string volume, HttpRequest request) =>
            FakePveApp.Data(state.UpdateBackupVolume(node, storage, Uri.UnescapeDataString(volume), await FakePveApp.FormAsync(request))));
}
