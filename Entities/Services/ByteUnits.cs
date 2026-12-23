namespace Entities.Services;

/// <summary>Binary units (1 KiB = 1024 B), shared by the computations and the size readers (Proxmox, logs, Docker).</summary>
public static class ByteUnits
{
    public const long Kib = 1024;
    public const long Mib = Kib * 1024;
    public const long Gib = Mib * 1024;
    public const long Tib = Gib * 1024;
    public const long Pib = Tib * 1024;

    /// <summary>
    ///     Binary factor of a unit letter, case-insensitive: K, M, G, T, P ("32G", "10.1 GiB"); any other letter ("B", digit): 1.
    /// </summary>
    public static long Binary(char letter) => char.ToUpperInvariant(letter) switch
    {
        'K' => Kib,
        'M' => Mib,
        'G' => Gib,
        'T' => Tib,
        'P' => Pib,
        _ => 1
    };
}
