using System.Globalization;
using System.Security.Cryptography;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>A .zip of the themes folder, read: hash, theme it announces or reason for refusal (checks of the manual import).</summary>
public sealed record ThemeFolderEntry(string FileName, string Fingerprint, string? ThemeId, string? ThemeName, string? Error);

/// <summary>What is done with a .zip of the folder.</summary>
public sealed record ThemeFolderStep(ThemeFolderEntry Entry, ThemeFolderAction Action, string? Reason);

/// <summary>
///     Pure core of the import from the themes folder: hash of a .zip, then for each file add, replace, leave
///     (same hash) or refuse (invalid, name taken by the base theme, two files for the same theme). No input/output.
/// </summary>
public static class ThemeFolderRules
{
    /// <summary>Hash of the .zip (16 characters of its SHA-256): the "version" of a theme, imported by hand or from the folder.</summary>
    public static string Fingerprint(byte[] zip)
    {
        ArgumentNullException.ThrowIfNull(zip);
        return Convert.ToHexStringLower(SHA256.HashData(zip))[..16];
    }

    /// <summary>File to read: a .zip at the root of the folder, neither hidden nor temporary.</summary>
    public static bool IsCandidate(string fileName) =>
        !string.IsNullOrEmpty(fileName) && fileName == Path.GetFileName(fileName) && !fileName.StartsWith('.')
        && fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    ///     Decides for each file, in name order. <paramref name="known" />: version (hash) of each theme already imported.
    ///     Same hash as the theme in place: nothing to do; other hash: new version, which replaces it; unknown theme: added.
    /// </summary>
    public static IReadOnlyList<ThemeFolderStep> Plan(IEnumerable<ThemeFolderEntry> entries, IReadOnlyDictionary<string, string> known)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(known);
        var steps = new List<ThemeFolderStep>();
        var taken = new Dictionary<string, ThemeFolderEntry>(StringComparer.Ordinal);
        foreach (var entry in entries.OrderBy(e => e.FileName, StringComparer.OrdinalIgnoreCase))
        {
            if (entry.Error is not null || entry.ThemeId is null)
            {
                steps.Add(new ThemeFolderStep(entry, ThemeFolderAction.Refuse, entry.Error ?? Messages.Theme_Error_Manifest));
                continue;
            }

            if (BuiltInThemes.IsBuiltIn(entry.ThemeId))
            {
                steps.Add(new ThemeFolderStep(entry, ThemeFolderAction.Refuse,
                    string.Format(CultureInfo.CurrentCulture, Messages.Theme_Folder_Reserved, entry.ThemeName)));
                continue;
            }

            if (taken.TryGetValue(entry.ThemeId, out var first))
            {
                // The same content twice is not an error; other content for the same theme would make the version oscillate at each reading.
                steps.Add(first.Fingerprint == entry.Fingerprint
                    ? new ThemeFolderStep(entry, ThemeFolderAction.Keep, null)
                    : new ThemeFolderStep(entry, ThemeFolderAction.Refuse,
                        string.Format(CultureInfo.CurrentCulture, Messages.Theme_Folder_Duplicate, entry.ThemeName, first.FileName)));
                continue;
            }

            taken[entry.ThemeId] = entry;
            steps.Add(new ThemeFolderStep(entry, Decide(entry, known), null));
        }

        return steps;
    }

    private static ThemeFolderAction Decide(ThemeFolderEntry entry, IReadOnlyDictionary<string, string> known) =>
        !known.TryGetValue(entry.ThemeId!, out var version) ? ThemeFolderAction.Add
        : version == entry.Fingerprint ? ThemeFolderAction.Keep
        : ThemeFolderAction.Replace;
}
