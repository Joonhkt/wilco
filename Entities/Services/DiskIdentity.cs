namespace Entities.Services;

/// <summary>
///     What makes a disk itself, whatever its "/dev" name of the moment (names move after a restart or a disk change): serial number, WWN, model
///     and size. Taken when the disk is chosen, compared right before what erases it.
/// </summary>
public sealed record DiskIdentity(string? Serial, string? Wwn, string? Model, long? Size)
{
    /// <summary>Values as read: blank or "unknown" counts as not known, a size of zero too.</summary>
    public static DiskIdentity Of(string? serial, string? wwn, string? model, long? size) => new(Known(serial), Known(wwn), Known(model), size > 0 ? size : null);

    private static string? Known(string? value) =>
        value?.Trim() is { Length: > 0 } text && !string.Equals(text, "unknown", StringComparison.OrdinalIgnoreCase) ? text : null;
}
