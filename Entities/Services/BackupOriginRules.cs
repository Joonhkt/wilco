namespace Entities.Services;

/// <summary>
///     Is a backup that of the machine that carries its number now? Asked when its storage is, or may be, written by another datacenter: the
///     number alone then proves nothing. The only proof is the SMBIOS uuid kept in the configuration of the backup, equal to that of the machine:
///     drawn at random at creation, whereas a name or a MAC address is chosen by whoever may edit the machine. Without a proof the answer is no.
/// </summary>
public static class BackupOriginRules
{
    /// <summary>
    ///     Same SMBIOS uuid on both sides. A configuration that could not be read (null), a machine without a uuid (every container): false.
    /// </summary>
    public static bool ProvenOwn(string? archiveConfig, IReadOnlyDictionary<string, string> current)
    {
        ArgumentNullException.ThrowIfNull(current);
        var archive = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in BackupConfigLines.Head(archiveConfig).Where(l => !l.StartsWith('#')))
        {
            if (line.Split(':', 2) is [var key, var value])
                archive[key.Trim()] = value.Trim();
        }

        return Uuid(archive) is { } uuid && uuid == Uuid(current);
    }

    private static string? Uuid(IReadOnlyDictionary<string, string> config) =>
        (GuestIdentityRules.Fingerprint(config) ?? "").Split(';').FirstOrDefault(p => p.StartsWith("uuid=", StringComparison.Ordinal));
}
