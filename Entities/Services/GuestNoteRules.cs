namespace Entities.Services;

/// <summary>
///     Note of a VM written in place (pure core, tested): a new note is saved as soon as it has text; an existing note as soon as its text
///     changes, including when emptied (it is then removed).
/// </summary>
public static class GuestNoteRules
{
    /// <summary>"Save the note" enabled: text changed compared with the original note, and not empty for a new note.</summary>
    public static bool CanSave(string? initial, string? text)
    {
        var before = initial?.Trim() ?? "";
        var after = text?.Trim() ?? "";
        return !string.Equals(before, after, StringComparison.Ordinal) && (after.Length > 0 || before.Length > 0);
    }
}
