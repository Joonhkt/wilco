using Entities.Validation;

namespace Entities.Services;

/// <summary>Tags validated by the input: the new ones, and the text left in the box.</summary>
public sealed record TagInputCommit(IReadOnlyList<string> Tags, string Remaining);

/// <summary>
///     Tag input (pure core): a comma or a semicolon typed (or pasted in "web, db, cache") validates the tags that precede it;
///     what follows the last separator remains to be typed.
/// </summary>
public static class TagInputRules
{
    private static readonly char[] _Separators = [',', ';'];

    /// <summary>
    ///     Tags to add to <paramref name="current" /> and remaining text. Null: nothing to validate (no separator) or a tag refused by Proxmox,
    ///     which the box then keeps in sight with its error.
    /// </summary>
    public static TagInputCommit? Commit(string? text, IReadOnlyList<string> current)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (string.IsNullOrEmpty(text) || text.IndexOfAny(_Separators) < 0)
            return null;

        var pieces = text.Split(_Separators);
        var tags = new List<string>();
        foreach (var piece in pieces[..^1])
        {
            var tag = piece.Trim().ToLowerInvariant();
            if (tag.Length == 0)
                continue;
            if (ProxmoxValidator.GuestTag(tag) is not null)
                return null;
            if (!current.Contains(tag) && !tags.Contains(tag))
                tags.Add(tag);
        }

        return new TagInputCommit(tags, pieces[^1].TrimStart());
    }
}
