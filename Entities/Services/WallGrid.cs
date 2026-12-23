using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Placement of the blocks of a wall screen on the grid of 16 columns and 10 rows of the TV screen (configurator and screen):
///     pure rules. No
///     overlap: the block being touched keeps its place, those it hinders slide down. Rows are not bounded.
/// </summary>
public static class WallGrid
{
    public const int Columns = 16;
    public const int MaxRows = 24;

    /// <summary>Rows of the TV screen: a wall shows at least that many (blocks stretch over the whole screen).</summary>
    public const int ScreenRows = 10;

    /// <summary>Columns of the old grid (walls saved by an older version).</summary>
    public const int LegacyColumns = 12;

    /// <summary>
    ///     Walls of the old 12-column grid: block edges scaled to 16 columns (rounded to nearest, never any
    ///     overlap or zero-width block); if taller than 10 rows, they are also brought back to 10 rows at the same ratio.
    /// </summary>
    public static IReadOnlyList<WallBlockDto> MigrateLegacy(IReadOnlyList<WallBlockDto> blocks)
    {
        var scaleY = blocks.GroupBy(b => b.Page).Select(g => g.Max(b => b.Y + b.H)).DefaultIfEmpty(0).Max() is var rows and > ScreenRows ? ScreenRows / (double)rows : 1;
        static int Edge(int value, double scale, int max) => Math.Min(max, (int)Math.Round(value * scale, MidpointRounding.AwayFromZero));
        var scaled = blocks.Select(b =>
        {
            var x = Edge(b.X, Columns / (double)LegacyColumns, Columns - 1);
            var right = Math.Max(x + 1, Edge(b.X + b.W, Columns / (double)LegacyColumns, Columns));
            var y = scaleY < 1 ? Edge(b.Y, scaleY, ScreenRows - 1) : b.Y;
            var bottom = scaleY < 1 ? Math.Max(y + 1, Edge(b.Y + b.H, scaleY, ScreenRows)) : b.Y + b.H;
            return b with { X = x, W = right - x, Y = y, H = bottom - y };
        }).ToArray();
        // Two neighboring rows may fall on the same reduced row: in reading order, a hindered block slides down.
        var placed = new List<WallBlockDto>();
        foreach (var i in Enumerable.Range(0, scaled.Length).OrderBy(i => blocks[i].Page).ThenBy(i => blocks[i].Y).ThenBy(i => blocks[i].X).ThenBy(i => i))
        {
            var block = scaled[i];
            while (placed.Any(p => Overlaps(p, block)))
                block = block with { Y = block.Y + 1 };
            placed.Add(block);
            scaled[i] = block;
        }

        return scaled;
    }

    /// <summary>Pages renumbered without gaps (empty pages removed, order kept): an empty page never rotates on the TV.</summary>
    public static IReadOnlyList<WallBlockDto> CompactPages(IReadOnlyList<WallBlockDto> blocks)
    {
        var used = blocks.Select(b => b.Page).Distinct().Order().Select((page, index) => (page, index)).ToDictionary(p => p.page, p => p.index);
        return used.All(p => p.Key == p.Value) ? blocks : [.. blocks.Select(b => b with { Page = used[b.Page] })];
    }

    /// <summary>Size of a new block (columns, rows).</summary>
    public static (int W, int H) DefaultSize(WallBlockKind kind) => kind switch
    {
        WallBlockKind.Datacenters => (16, 4),
        WallBlockKind.HealthAlerts => (8, 2),
        WallBlockKind.RunningVms => (4, 2),
        WallBlockKind.ClientIncidents => (4, 2),
        WallBlockKind.ProblemCount => (3, 2),
        WallBlockKind.FailedBackups or WallBlockKind.CephState or WallBlockKind.Probes or WallBlockKind.FailedTasks or WallBlockKind.Certificates
            or WallBlockKind.NodeLoss => (4, 2),
        WallBlockKind.NodeRam or WallBlockKind.NodeCpu or WallBlockKind.NodeIoWait => (5, 3),
        WallBlockKind.Problems => (8, 4),
        _ => (8, 3)
    };

    /// <summary>Size of a new module block (its declaration), bounded to the grid.</summary>
    public static (int W, int H) DefaultSize(Modules.ModuleWallBlock block) => (Math.Clamp(block.W, 1, Columns), Math.Clamp(block.H, 1, ScreenRows));

    /// <summary>Rows needed to display everything (at least <paramref name="minimum" />).</summary>
    public static int Rows(IReadOnlyList<WallBlockDto> blocks, int minimum = ScreenRows) =>
        Math.Max(minimum, blocks.Count == 0 ? 0 : blocks.Max(b => b.Y + b.H));

    /// <summary>Minimum height of a screen block, in rem: below it, text would be cut off.</summary>
    public const double BlockMinRem = 11;

    /// <summary>
    ///     Minimum height of a block according to its kind, in rem: <see cref="BlockMinRem" />, more for the three status cards (title,
    ///     status as a big figure, three lines that may wrap and the "+N"), measured on screen at 1400 px: their lines were clipped at 11 rem.
    ///     Backups: at 1400 px, "18 failed or late" wraps onto two lines (3 rem more than the task status).
    /// </summary>
    public static double MinRem(WallBlockKind kind) => kind switch
    {
        WallBlockKind.FailedBackups => 26,
        WallBlockKind.Certificates => 22.5,
        WallBlockKind.FailedTasks => 23,
        _ => BlockMinRem
    };

    /// <summary>
    ///     Lines that a block list (failed backups, failed tasks, certificates, probes) sends to the screen when the block does not set the
    ///     number: the screen (wall-fit.js) only keeps what fits in the height of the block, then "and N more".
    /// </summary>
    public const int ListCap = 12;

    /// <summary>Gap between two screen rows, in rem.</summary>
    public const double GapRem = 1.5;

    /// <summary>
    ///     Minimum height of a row, in rem, so that each block keeps at least <see cref="BlockMinRem" /> of height: a block of
    ///     <c>h</c> rows counts <c>h</c> rows and <c>h - 1</c> gaps, the shortest block imposes the row (without blocks: a whole row).
    /// </summary>
    public static double RowMinRem(IEnumerable<(int Y, int H)> blocks) => RowMinRemByKind(blocks.Select(b => (b.Y, b.H, WallBlockKind.Datacenters)));

    /// <summary>As above, each block keeping the minimum height of its kind (<see cref="MinRem" />).</summary>
    public static double RowMinRemByKind(IEnumerable<(int Y, int H, WallBlockKind Kind)> blocks) =>
        Math.Round(blocks.Select(b => (MinRem(b.Kind) - (Math.Max(1, b.H) - 1) * GapRem) / Math.Max(1, b.H)).DefaultIfEmpty(BlockMinRem).Max(), 3);

    /// <summary>
    ///     Screen rows (<paramref name="rows" /> in total): those carrying a block keep <see cref="RowMinRem" />, the
    ///     empty rows at the bottom share the rest and vanish when the screen is too small, instead of scrolling a half-empty screen.
    /// </summary>
    public static (string Template, double MinHeightRem) RowLayout(IReadOnlyList<(int Y, int H)> blocks, int rows) =>
        RowLayoutByKind([.. blocks.Select(b => (b.Y, b.H, WallBlockKind.Datacenters))], rows);

    /// <summary>As above, each block keeping the minimum height of its kind (<see cref="MinRem" />).</summary>
    public static (string Template, double MinHeightRem) RowLayoutByKind(IReadOnlyList<(int Y, int H, WallBlockKind Kind)> blocks, int rows)
    {
        var used = Math.Clamp(blocks.Count == 0 ? 0 : blocks.Max(b => b.Y + b.H), 1, rows);
        var min = RowMinRemByKind(blocks);
        var template = FormattableString.Invariant($"repeat({used}, minmax({min}rem, 1fr))") + (rows > used ? FormattableString.Invariant($" repeat({rows - used}, minmax(0, 1fr))") : "");
        return (template, Math.Round(used * min + (rows - 1) * GapRem, 3));
    }

    /// <summary>Reading order (page, then top to bottom, left to right), that of the screen on a small format.</summary>
    public static IReadOnlyList<WallBlockDto> ReadingOrder(IReadOnlyList<WallBlockDto> blocks) =>
        [.. blocks.OrderBy(b => b.Page).ThenBy(b => b.Y).ThenBy(b => b.X)];

    /// <summary>Number of pages of the wall (the highest page used, at least 1).</summary>
    public static int Pages(IReadOnlyList<WallBlockDto> blocks) => blocks.Count == 0 ? 1 : blocks.Max(b => b.Page) + 1;

    /// <summary>Adds a block at the first free spot of its size, reading the grid from top to bottom.</summary>
    public static IReadOnlyList<WallBlockDto> Add(IReadOnlyList<WallBlockDto> blocks, WallBlockKind kind, int page = 0, string? module = null)
    {
        var (w, h) = kind == WallBlockKind.Module && Modules.ModuleCatalog.WallBlock(module) is { } declared ? DefaultSize(declared) : DefaultSize(kind);
        var block = new WallBlockDto(kind, 0, 0, w, h, null, null, null, null, page, Module: kind == WallBlockKind.Module ? module : null);
        for (var y = 0; y <= MaxRows; y++)
        {
            for (var x = 0; x + w <= Columns; x++)
            {
                var candidate = block with { X = x, Y = y };
                if (!blocks.Any(b => Overlaps(b, candidate)))
                    return [.. blocks, candidate];
            }
        }

        return [.. blocks, block with { Y = Rows(blocks.Where(b => b.Page == page).ToList(), 1) }];
    }

    /// <summary>Places block <paramref name="index" /> at (x, y): bounded to the grid, hindered blocks slide down.</summary>
    public static IReadOnlyList<WallBlockDto> MoveTo(IReadOnlyList<WallBlockDto> blocks, int index, int x, int y)
    {
        if (index < 0 || index >= blocks.Count)
            return blocks;
        var block = blocks[index];
        return Replace(blocks, index, block with { X = Math.Clamp(x, 0, Columns - block.W), Y = Math.Clamp(y, 0, MaxRows) });
    }

    /// <summary>Changes the block size by <paramref name="dw" /> columns and <paramref name="dh" /> rows: at least 1, never outside the grid.</summary>
    public static IReadOnlyList<WallBlockDto> Resize(IReadOnlyList<WallBlockDto> blocks, int index, int dw, int dh)
    {
        if (index < 0 || index >= blocks.Count)
            return blocks;
        var block = blocks[index];
        return Replace(blocks, index, block with { W = Math.Clamp(block.W + dw, 1, Columns - block.X), H = Math.Clamp(block.H + dh, 1, MaxRows) });
    }

    /// <summary>Replaces block <paramref name="index" /> (settings) without touching its place.</summary>
    public static IReadOnlyList<WallBlockDto> Update(IReadOnlyList<WallBlockDto> blocks, int index, Func<WallBlockDto, WallBlockDto> change) =>
        index < 0 || index >= blocks.Count ? blocks : Replace(blocks, index, change(blocks[index]));

    private static IReadOnlyList<WallBlockDto> Replace(IReadOnlyList<WallBlockDto> blocks, int index, WallBlockDto changed)
    {
        // The touched block is placed first; the others, in reading order, move down as long as they hinder it (or hinder one placed before them).
        var result = new WallBlockDto[blocks.Count];
        var placed = new List<WallBlockDto> { changed };
        result[index] = changed;
        foreach (var i in Enumerable.Range(0, blocks.Count).Where(i => i != index).OrderBy(i => blocks[i].Y).ThenBy(i => blocks[i].X).ThenBy(i => i))
        {
            var block = blocks[i];
            while (placed.Any(p => Overlaps(p, block)))
                block = block with { Y = block.Y + 1 };
            placed.Add(block);
            result[i] = block;
        }

        return result;
    }

    // Two blocks only hinder each other on the same page: pages rotate, they do not overlap.
    private static bool Overlaps(WallBlockDto a, WallBlockDto b) =>
        a.Page == b.Page && a.X < b.X + b.W && b.X < a.X + a.W && a.Y < b.Y + b.H && b.Y < a.Y + a.H;
}

/// <summary>Names of the wall screens: the main one (address /wall) and the name format of the others (/wall/{nom}).</summary>
public static partial class WallDefaults
{
    /// <summary>Name of the main wall: reserved, never deleted.</summary>
    public const string MainName = "principal";

    public const int MaxNameLength = 40;

    /// <summary>Wall address: /wall for the main one, /wall/{nom} for the others.</summary>
    public static string Path(string name, bool isMain) => isMain ? "/wall" : $"/wall/{name}";

    /// <summary>Valid name: [a-z0-9-], 1 to 40 characters.</summary>
    public static bool IsValidName(string? name) => name is { Length: > 0 and <= MaxNameLength } && NameFormat().IsMatch(name);

    /// <summary>Name suggested from a title: lowercase, no accents, hyphens ("Télé du local": "tele-du-local").</summary>
    public static string Slug(string? title)
    {
        var plain = new string((title ?? "").Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray());
        var slug = NonName().Replace(plain.ToLowerInvariant(), "-").Trim('-');
        return slug.Length > MaxNameLength ? slug[..MaxNameLength].Trim('-') : slug;
    }

    [System.Text.RegularExpressions.GeneratedRegex("^[a-z0-9-]+$")]
    private static partial System.Text.RegularExpressions.Regex NameFormat();

    [System.Text.RegularExpressions.GeneratedRegex("[^a-z0-9]+")]
    private static partial System.Text.RegularExpressions.Regex NonName();
}
