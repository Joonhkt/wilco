namespace Entities.Services;

/// <summary>
///     Target storage chosen in the "Set up" window of a migration (local disks absent from the target): added to what the window showed
///     ("101>host17|ceph-vm"), sent back as is; the API separates the two and validates the storage again like the "Migrate" window.
/// </summary>
public static class HealthFixArrival
{
    private const char Separator = '|';

    public static string? With(string? shown, string? storage) => string.IsNullOrEmpty(storage) ? shown : $"{shown}{Separator}{storage}";

    public static (string? Shown, string? Storage) Split(string? value)
    {
        var at = value?.IndexOf(Separator, StringComparison.Ordinal) ?? -1;
        return at < 0 ? (value, null) : (value![..at], value[(at + 1)..] is { Length: > 0 } storage ? storage : null);
    }
}
