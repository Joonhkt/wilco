using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>Line of the diff between two compose.yaml: kept, removed ("-") or added ("+").</summary>
public enum DiffKind
{
    Same,
    Removed,
    Added
}

public sealed record DiffLine(DiffKind Kind, string Text);

/// <summary>
///     Pure core of "compose changed": SHA-256 of a compose.yaml like sha256sum, stack whose file in place
///     differs from the applied one, line by line diff. Tested.
/// </summary>
public static partial class DockerComposeRules
{
    /// <summary>Beyond this, the diff is not computed line by line (everything removed then everything added):
    /// the longest common subsequence table grows with the square.</summary>
    private const int MaxDiffLines = 2000;

    /// <summary>SHA-256 of the text in UTF-8, lowercase hexadecimal: that of sha256sum on the written file.</summary>
    public static string Hash(string text) => TextRules.Sha256Hex(text ?? "");

    /// <summary>File of a stack as it goes to the host: Unix line endings, one final line break (empty stays empty).</summary>
    public static string UnixText(string text)
    {
        var unix = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        return unix.Length == 0 || unix.EndsWith('\n') ? unix : unix + "\n";
    }

    /// <summary>Path of the compose file of an editable stack ("/opt/stacks/outils/compose.yaml"); null if its folder is not known.</summary>
    public static string? Path(DockerStackDto stack)
    {
        ArgumentNullException.ThrowIfNull(stack);
        return stack.Editable ? $"{stack.Directory.TrimEnd('/')}/{stack.ComposeFile}" : null;
    }

    /// <summary>
    ///     The file in place differs from the applied one: read hash (<paramref name="sums" />) and kept hash both known and
    ///     different; unknown on one side (never applied, file outside the stacks folder): no badge.
    /// </summary>
    public static bool Changed(DockerStackDto stack, IReadOnlyDictionary<string, string> sums, string? appliedHash)
    {
        ArgumentNullException.ThrowIfNull(sums);
        return appliedHash is { Length: > 0 } && Path(stack) is { } path && sums.TryGetValue(path, out var seen)
               && !string.Equals(seen, appliedHash, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Line by line diff from <paramref name="applied" /> to <paramref name="host" /> (longest common subsequence), in file order.</summary>
    public static IReadOnlyList<DiffLine> Diff(string applied, string host)
    {
        var a = Lines(applied);
        var b = Lines(host);
        if (a.Length > MaxDiffLines || b.Length > MaxDiffLines)
            return [.. a.Select(l => new DiffLine(DiffKind.Removed, l)), .. b.Select(l => new DiffLine(DiffKind.Added, l))];
        var common = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
            for (var j = b.Length - 1; j >= 0; j--)
                common[i, j] = a[i] == b[j] ? common[i + 1, j + 1] + 1 : Math.Max(common[i + 1, j], common[i, j + 1]);
        var lines = new List<DiffLine>();
        var (x, y) = (0, 0);
        while (x < a.Length && y < b.Length)
        {
            if (a[x] == b[y])
            {
                lines.Add(new DiffLine(DiffKind.Same, a[x]));
                (x, y) = (x + 1, y + 1);
            }
            else if (common[x + 1, y] >= common[x, y + 1])
                lines.Add(new DiffLine(DiffKind.Removed, a[x++]));
            else
                lines.Add(new DiffLine(DiffKind.Added, b[y++]));
        }

        lines.AddRange(a.Skip(x).Select(l => new DiffLine(DiffKind.Removed, l)));
        lines.AddRange(b.Skip(y).Select(l => new DiffLine(DiffKind.Added, l)));
        return lines;
    }

    /// <summary>Lines changed between two texts (removed and added count once per pair): "1 line changed" under the editor.</summary>
    public static int ChangedLines(string before, string after)
    {
        var diff = Diff(before, after);
        return Math.Max(diff.Count(d => d.Kind == DiffKind.Removed), diff.Count(d => d.Kind == DiffKind.Added));
    }

    /// <summary>Names of the variables of a .env ("NAME=value"; comments, empty lines and "export" ignored), never the values: masked card of the .env tab.</summary>
    public static IReadOnlyList<string> EnvKeys(string? env) =>
        (env ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && l[0] != '#' && l.Contains('=', StringComparison.Ordinal))
            .Select(l => l[..l.IndexOf('=', StringComparison.Ordinal)].Trim())
            .Select(k => k.StartsWith("export ", StringComparison.Ordinal) ? k[7..].Trim() : k).Where(k => k.Length > 0).ToList();

    /// <summary>
    ///     Hides a .env in the output of Compose, line by line: it quotes the lines that it refuses, and whoever sees the job does not necessarily read
    ///     the .env. Whole lines, values of at least 4 characters, and the end of a message that quotes a value or a name.
    /// </summary>
    public static Func<string, string> EnvMask(string? env)
    {
        var lines = Lines(env ?? "").Select(l => l.Trim()).Where(l => l.Length > 0).ToHashSet(StringComparer.Ordinal);
        if (lines.Count == 0)
            return line => line;
        var hidden = lines.Concat(lines.Where(l => l.Contains('=', StringComparison.Ordinal)).Select(l => l[(l.IndexOf('=', StringComparison.Ordinal) + 1)..].Trim(' ', '"', '\'')))
            .Where(t => t.Length >= AppTemplateRules.MinSecretFragment).Distinct(StringComparer.Ordinal).OrderByDescending(t => t.Length).ToList();
        return line =>
        {
            if (lines.Contains(line.Trim()))
                return AppTemplateRules.Mask;
            var shown = QuotedEnvRegex().Replace(line, AppTemplateRules.Mask);
            return hidden.Aggregate(shown, (text, secret) => text.Replace(secret, AppTemplateRules.Mask, StringComparison.Ordinal));
        };
    }

    [GeneratedRegex("(?<=unterminated quoted value |in variable name (?:near )?).+$")]
    private static partial Regex QuotedEnvRegex();

    /// <summary>
    ///     Line of Compose about a stack already on the host, whose .env is not read for that: the values that Compose quotes are hidden, the reason and
    ///     the number of the line stay. The name of an unset variable goes too: it may be the end of a password that holds a "$".
    /// </summary>
    public static string HideFileText(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var shown = QuotedEnvRegex().Replace(line, AppTemplateRules.Mask);
        shown = UnsetVariableRegex().Replace(shown, AppTemplateRules.Mask);
        return QuotedValueRegex().Replace(shown, AppTemplateRules.Mask);
    }

    [GeneratedRegex("(?<=\\bThe \\\\?\").+?(?=\\\\?\" variable is not set)")]
    private static partial Regex UnsetVariableRegex();

    [GeneratedRegex("(?<=(?:invalid interpolation format|invalid template|unmarshal|poorly formatted environment).*?)[\"'`].*$")]
    private static partial Regex QuotedValueRegex();

    private static string[] Lines(string text)
    {
        var unix = (text ?? "").Replace("\r\n", "\n", StringComparison.Ordinal);
        if (unix.EndsWith('\n'))
            unix = unix[..^1];
        return unix.Length == 0 ? [] : unix.Split('\n');
    }

    // Volumes and networks of a compose ("Resources" card of the stack): tolerant reading by indentation, without a YAML library.

    /// <summary>Named volumes, mounted host folders and networks of a compose.</summary>
    public sealed record ComposeResources(IReadOnlyList<string> Volumes, IReadOnlyList<string> Mounts, IReadOnlyList<string> Networks)
    {
        public bool IsEmpty => Volumes.Count == 0 && Mounts.Count == 0 && Networks.Count == 0;
    }

    /// <summary>
    ///     Resources read in the text of a compose: named volumes (declared or used), mounts of a host folder ("./data",
    ///     "/srv/x"), networks (declared or used by a service). Null if the text is empty or has no "services:" (unreadable).
    /// </summary>
    public static ComposeResources? Resources(string? compose)
    {
        if (string.IsNullOrWhiteSpace(compose))
            return null;
        try
        {
            var lines = ComposeLines(compose);
            var volumes = new List<string>();
            var mounts = new List<string>();
            var networks = new List<string>();
            var hasServices = false;
            for (var i = 0; i < lines.Count; i++)
            {
                if (lines[i].Indent != 0)
                    continue;
                switch (KeyOf(lines[i].Text))
                {
                    case "services":
                        hasServices = true;
                        foreach (var service in Children(lines, i))
                        foreach (var key in Children(lines, service))
                        {
                            if (KeyOf(lines[key].Text) == "volumes")
                                foreach (var item in Items(lines, key))
                                    AddMount(item, volumes, mounts);
                            else if (KeyOf(lines[key].Text) == "networks")
                                networks.AddRange(Items(lines, key).Select(it => it.Short).Where(n => n.Length > 0));
                        }

                        break;
                    case "volumes":
                        volumes.AddRange(Children(lines, i).Select(c => KeyOf(lines[c].Text)).Where(k => k.Length > 0));
                        break;
                    case "networks":
                        networks.AddRange(Children(lines, i).Select(c => KeyOf(lines[c].Text)).Where(k => k.Length > 0));
                        break;
                }
            }

            return hasServices ? new ComposeResources(volumes.Distinct().ToList(), mounts.Distinct().ToList(), networks.Distinct().ToList()) : null;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    private sealed record ComposeItem(string Short, string? Type, string? Source);

    private static void AddMount(ComposeItem item, List<string> volumes, List<string> mounts)
    {
        if (item.Type is not null)
        {
            if (item.Source is { Length: > 0 } source)
                (item.Type == "bind" ? mounts : volumes).Add(source);
            return;
        }

        // Short form "source:target[:mode]"; without ":", anonymous volume (nothing to list).
        var colon = item.Short.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0)
            return;
        var from = item.Short[..colon];
        (from[0] is '/' or '.' or '~' or '$' ? mounts : volumes).Add(from);
    }

    private static List<(int Indent, string Text)> ComposeLines(string compose)
    {
        var list = new List<(int, string)>();
        foreach (var raw in compose.Split('\n'))
        {
            var line = InlineComment().Replace(raw.TrimEnd('\r'), "");
            var text = line.Trim();
            if (text.Length == 0 || text[0] == '#' || text == "---")
                continue;
            list.Add((line.Length - line.TrimStart().Length, text));
        }

        return list;
    }

    [GeneratedRegex(@"\s#.*$")]
    private static partial Regex InlineComment();

    [GeneratedRegex(@"^(type|source|target|read_only|bind|volume|tmpfs):(\s|$)")]
    private static partial Regex LongMountKey();

    /// <summary>Key of a "key: value" line (without quotes); empty for a list item.</summary>
    private static string KeyOf(string text)
    {
        if (text.StartsWith("- ", StringComparison.Ordinal))
            return "";
        var colon = text.IndexOf(':', StringComparison.Ordinal);
        return (colon > 0 ? text[..colon] : text).Trim().Trim('"', '\'');
    }

    /// <summary>Direct child lines of a line (greater indentation, the first one met gives the level).</summary>
    private static List<int> Children(List<(int Indent, string Text)> lines, int parent)
    {
        var result = new List<int>();
        var level = -1;
        for (var i = parent + 1; i < lines.Count && lines[i].Indent > lines[parent].Indent; i++)
        {
            level = level < 0 ? lines[i].Indent : level;
            if (lines[i].Indent == level)
                result.Add(i);
        }

        return result;
    }

    /// <summary>Items of a key: "- a", "[a, b]" or, for networks, the keys of a mapping; long form of a mount read in full.</summary>
    private static List<ComposeItem> Items(List<(int Indent, string Text)> lines, int key)
    {
        var result = new List<ComposeItem>();
        var inline = lines[key].Text[(lines[key].Text.IndexOf(':', StringComparison.Ordinal) + 1)..].Trim();
        if (inline.StartsWith('['))
            return inline.Trim('[', ']').Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(v => new ComposeItem(v.Trim('"', '\''), null, null)).ToList();
        foreach (var child in Children(lines, key))
        {
            var text = lines[child].Text;
            if (!text.StartsWith("- ", StringComparison.Ordinal))
            {
                result.Add(new ComposeItem(KeyOf(text), null, null));
                continue;
            }

            var body = text[2..].Trim();
            if (!LongMountKey().IsMatch(body))
            {
                result.Add(new ComposeItem(body.Trim('"', '\''), null, null));
                continue;
            }

            string? type = null, source = null;
            var pairs = new List<string> { body };
            for (var i = child + 1; i < lines.Count && lines[i].Indent > lines[child].Indent; i++)
                pairs.Add(lines[i].Text);
            foreach (var pair in pairs)
            {
                var k = KeyOf(pair);
                var v = pair[(pair.IndexOf(':', StringComparison.Ordinal) + 1)..].Trim().Trim('"', '\'');
                if (k == "type")
                    type = v;
                else if (k == "source")
                    source = v;
            }

            result.Add(new ComposeItem(body, type ?? "volume", source));
        }

        return result;
    }
}
