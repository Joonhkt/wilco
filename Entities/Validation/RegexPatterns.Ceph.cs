using System.Text.RegularExpressions;

namespace Entities.Validation;

internal static partial class RegexPatterns
{
    /// <summary>Name of a Ceph pool (.mgr included): letters, digits, dot, hyphen and underscore.</summary>
    [GeneratedRegex("^[A-Za-z0-9_.][A-Za-z0-9._-]{0,127}\\z")]
    internal static partial Regex CephPoolName();

    /// <summary>
    ///     Name of a new pool: it also becomes the identifier of its Proxmox storage, so a letter at the start and a letter or
    ///     a digit at the end; in between, letters, digits, dot, hyphen and underscore; from 2 to 64 characters.
    /// </summary>
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9._-]{0,62}[A-Za-z0-9]\\z")]
    internal static partial Regex CephNewPoolName();

    /// <summary>
    ///     Name of a new CephFS (Proxmox configuration identifier, and that of its storage): a letter at the start, then letters, digits
    ///     and underscore, without ending with an underscore; from 2 to 40 characters (its pools additionally take "_metadata").
    /// </summary>
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{0,38}[A-Za-z0-9]\\z")]
    internal static partial Regex CephFsName();
}
