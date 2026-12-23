using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;

namespace Entities.Services;

/// <summary>
///     "Add a mount point" (CT page): free mpN number, valid container path, configuration line
///     (<c>stockage:taille,mp=/chemin,backup=1,…</c>). Only a new volume of a storage is offered: a host folder (bind) would give
///     access to the host, it does not exist here. Pure core, tested.
/// </summary>
public static class MountPointRules
{
    /// <summary>Largest mpN number of a Proxmox container (mp0 to mp255).</summary>
    public const int MaxIndex = 255;

    public const int MaxSizeGb = 65536;

    /// <summary>System folders of the container: neither they nor their contents receive a mount.</summary>
    public static readonly IReadOnlyList<string> SystemPaths = ["/bin", "/boot", "/dev", "/etc", "/lib", "/lib32", "/lib64", "/libx32", "/proc", "/run", "/sbin", "/sys", "/usr"];

    /// <summary>First free mpN according to the configuration keys; null: all 256 are taken.</summary>
    public static string? NextKey(IEnumerable<string> keys)
    {
        var taken = keys.ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i <= MaxIndex; i++)
        {
            var key = "mp" + i.ToString(CultureInfo.InvariantCulture);
            if (!taken.Contains(key))
                return key;
        }

        return null;
    }

    /// <summary>True for "mp0" to "mp255".</summary>
    public static bool IsKey(string? key) =>
        key is { Length: > 2 } && key.StartsWith("mp", StringComparison.Ordinal)
        && int.TryParse(key.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index <= MaxIndex
        && key == "mp" + index.ToString(CultureInfo.InvariantCulture);

    /// <summary>Refused path (message, with the reason), or null if it is valid; <paramref name="used" />: paths already mounted.</summary>
    public static string? PathRefusal(string? path, IEnumerable<string?> used)
    {
        var value = (path ?? "").Trim();
        if (value.Length == 0 || !value.StartsWith('/') || value.Length > 255)
            return Messages.Validation_MountPath;
        // A single safe character set: no comma (separates the options), no semicolon, no "..", no double slash.
        if (value.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '/' or '.' or '_' or '-')) || value.Split('/').Any(part => part is ".." or ".")
            || value.Contains("//", StringComparison.Ordinal))
            return Messages.Validation_MountPath;
        var clean = value.Length > 1 ? value.TrimEnd('/') : value;
        if (clean == "/")
            return string.Format(CultureInfo.CurrentCulture, Messages.Validation_MountPathSystem, "/");
        var system = SystemPaths.FirstOrDefault(p => clean == p || clean.StartsWith(p + "/", StringComparison.Ordinal));
        if (system is not null)
            return string.Format(CultureInfo.CurrentCulture, Messages.Validation_MountPathSystem, system);
        return used.Any(u => string.Equals(u?.TrimEnd('/'), clean, StringComparison.Ordinal)) ? Messages.Validation_MountPathTaken : null;
    }

    /// <summary>First error message of the request, or null.</summary>
    public static string? Refusal(AddMountPointRequest request, IEnumerable<string?> usedPaths)
    {
        ArgumentNullException.ThrowIfNull(request);
        // An absolute path instead of the storage would be a host bind: refused outright (StorageId only accepts identifiers).
        if (ProxmoxValidator.StorageId(request.Storage) is { } storageError)
            return storageError;
        if (request.SizeGb is < 1 or > MaxSizeGb)
            return string.Format(CultureInfo.CurrentCulture, Messages.Validation_MountSize, MaxSizeGb);
        return PathRefusal(request.Path, usedPaths);
    }

    /// <summary>Value of the mpN key: "nas-ct:50,mp=/srv/data,backup=1,ro=1,acl=1,quota=1".</summary>
    public static string Value(AddMountPointRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var parts = new List<string>
        {
            $"{request.Storage.Trim()}:{request.SizeGb.ToString(CultureInfo.InvariantCulture)}",
            "mp=" + request.Path.Trim().TrimEnd('/')
        };
        if (request.Backup)
            parts.Add("backup=1");
        if (request.ReadOnly)
            parts.Add("ro=1");
        if (request.Acl)
            parts.Add("acl=1");
        if (request.Quota)
            parts.Add("quota=1");
        return string.Join(',', parts);
    }
}
