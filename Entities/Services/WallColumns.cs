using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Wall screen arranged in columns ("Netvibes style"): pure rules of the editor and of the TV. One wall page =
///     one editor tab = one page that rotates on the TV; each page has 2, 3 or 4 equal columns; a block is in a column, at its
///     rank (the order of the block list). An earlier wall (X/Y grid) is arranged in columns at its first opening; on save, X/Y
///     are recomputed from the columns, so that an earlier version still displays the wall (rollback).
/// </summary>
public static class WallColumns
{
    public const int MinColumns = 2;
    public const int MaxColumns = 4;
    public const int DefaultColumns = 3;
    public const int MaxTitleLength = 60;
    public const int MaxScopeItems = 50;
    public const int MaxScopeText = 100;
    public const int MaxHours = 168;

    /// <summary>Refresh rates of a block, slower than the wall (30 s, 1 min, 5 min, 15 min); null: like the wall.</summary>
    public static readonly IReadOnlyList<int> BlockRefreshChoices = [30, 60, 300, 900];

    /// <summary>
    ///     Arranges an earlier wall in columns: each block goes into the column where its middle falls, in reading order (top to bottom, left
    ///     to right); its height gives its size (2 rows or less: S, 3: M, more: L). Its X/Y do not change as long as it is not saved.
    /// </summary>
    public static (IReadOnlyList<WallBlockDto> Blocks, IReadOnlyList<WallPageDto> Pages) Arrange(IReadOnlyList<WallBlockDto> blocks, int columns)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        columns = Math.Clamp(columns, MinColumns, MaxColumns);
        var compact = WallGrid.CompactPages(blocks);
        var arranged = compact.Select((b, i) => (Block: b with { Column = ColumnOf(b, columns), Size = SizeOf(b.H) }, Index: i))
            .OrderBy(p => p.Block.Page).ThenBy(p => p.Block.Column).ThenBy(p => p.Block.Y).ThenBy(p => p.Block.X).ThenBy(p => p.Index)
            .Select(p => p.Block).ToList();
        return (arranged, [.. Enumerable.Repeat(new WallPageDto(columns), WallGrid.Pages(compact))]);
    }

    /// <summary>Column of a grid block: the one where its middle falls.</summary>
    public static int ColumnOf(WallBlockDto block, int columns) =>
        Math.Clamp((int)Math.Floor((block.X + block.W / 2.0) * columns / WallGrid.Columns), 0, columns - 1);

    public static WallBlockSize SizeOf(int rows) => rows <= 2 ? WallBlockSize.S : rows == 3 ? WallBlockSize.M : WallBlockSize.L;

    /// <summary>Grid rows of a size (S 2, M 3, L 4): the place of the block for an earlier version.</summary>
    public static int RowsOf(WallBlockSize size) => size switch { WallBlockSize.S => 2, WallBlockSize.M => 3, _ => 4 };

    /// <summary>The blocks of a column of a page, in order (their place in the list).</summary>
    public static IReadOnlyList<int> InColumn(IReadOnlyList<WallBlockDto> blocks, int page, int column) =>
        [.. Enumerable.Range(0, blocks.Count).Where(i => blocks[i].Page == page && blocks[i].Column == column)];

    /// <summary>Rank of the block in its column (0 = at the top).</summary>
    public static int PositionOf(IReadOnlyList<WallBlockDto> blocks, int index) =>
        Enumerable.Range(0, index).Count(i => blocks[i].Page == blocks[index].Page && blocks[i].Column == blocks[index].Column);

    /// <summary>
    ///     Places block <paramref name="index" /> in column <paramref name="column" /> of page <paramref name="page" />, at rank
    ///     <paramref name="position" /> (bounded: top or bottom); the other blocks keep their order. Returns the list and the block's new place.
    /// </summary>
    public static (IReadOnlyList<WallBlockDto> Blocks, int Index) MoveTo(IReadOnlyList<WallBlockDto> blocks, int index, int page, int column, int position)
    {
        if (index < 0 || index >= blocks.Count)
            return (blocks, index);
        var moved = blocks[index] with { Page = page, Column = column };
        var rest = blocks.Where((_, i) => i != index).ToList();
        return Insert(rest, moved, position);
    }

    /// <summary>Keyboard: up and down arrows change the rank, left and right the column (same rank, bounded).</summary>
    public static (IReadOnlyList<WallBlockDto> Blocks, int Index) MoveBy(IReadOnlyList<WallBlockDto> blocks, int index, int columns, int dColumn, int dRow)
    {
        if (index < 0 || index >= blocks.Count)
            return (blocks, index);
        var block = blocks[index];
        var column = Math.Clamp(block.Column + dColumn, 0, Math.Max(0, columns - 1));
        var position = Math.Max(0, PositionOf(blocks, index) + dRow);
        return column == block.Column && dRow == 0 ? (blocks, index) : MoveTo(blocks, index, block.Page, column, position);
    }

    /// <summary>Adds a block at the top of a column (a click adds the block at the top of column 1).</summary>
    public static (IReadOnlyList<WallBlockDto> Blocks, int Index) Add(IReadOnlyList<WallBlockDto> blocks, WallBlockKind kind, int page, int column = 0,
        string? module = null)
    {
        var (w, h) = kind == WallBlockKind.Module && Modules.ModuleCatalog.WallBlock(module) is { } declared ? WallGrid.DefaultSize(declared) : WallGrid.DefaultSize(kind);
        var block = new WallBlockDto(kind, 0, 0, w, Math.Min(h, WallGrid.MaxRows), null, null, null, null, page, Module: kind == WallBlockKind.Module ? module : null)
        {
            Column = column, Size = kind is WallBlockKind.VmList or WallBlockKind.Chart ? WallBlockSize.M : SizeOf(h)
        };
        return Insert([.. blocks], block, 0);
    }

    /// <summary>Removes a page and its blocks; the following pages move up one step. There is always one page left.</summary>
    public static (IReadOnlyList<WallBlockDto> Blocks, IReadOnlyList<WallPageDto> Pages) RemovePage(IReadOnlyList<WallBlockDto> blocks,
        IReadOnlyList<WallPageDto> pages, int page)
    {
        if (pages.Count <= 1 || page < 0 || page >= pages.Count)
            return (blocks, pages);
        return ([.. blocks.Where(b => b.Page != page).Select(b => b.Page > page ? b with { Page = b.Page - 1 } : b)],
            [.. pages.Where((_, i) => i != page)]);
    }

    /// <summary>Number of columns of a page: the blocks of a removed column go to the bottom of the last one.</summary>
    public static (IReadOnlyList<WallBlockDto> Blocks, IReadOnlyList<WallPageDto> Pages) SetColumns(IReadOnlyList<WallBlockDto> blocks,
        IReadOnlyList<WallPageDto> pages, int page, int columns)
    {
        if (page < 0 || page >= pages.Count)
            return (blocks, pages);
        columns = Math.Clamp(columns, MinColumns, MaxColumns);
        var kept = blocks.Where(b => b.Page != page || b.Column < columns).ToList();
        kept.AddRange(blocks.Where(b => b.Page == page && b.Column >= columns).Select(b => b with { Column = columns - 1 }));
        return (kept, [.. pages.Select((p, i) => i == page ? new WallPageDto(columns) : p)]);
    }

    /// <summary>
    ///     Before saving: empty pages removed (blocks renumbered, at least one page remains) and X/Y/W/H recomputed from the columns
    ///     (an earlier version displays the same arrangement): width of a column out of 16, stacked blocks (S 2, M 3, L 4 rows, collapsed 1).
    /// </summary>
    public static (IReadOnlyList<WallBlockDto> Blocks, IReadOnlyList<WallPageDto> Pages) Prepare(IReadOnlyList<WallBlockDto> blocks,
        IReadOnlyList<WallPageDto> pages)
    {
        var used = blocks.Select(b => b.Page).Where(p => p >= 0 && p < pages.Count).Distinct().Order().ToList();
        var kept = used.Count == 0 ? [pages.Count == 0 ? new WallPageDto(DefaultColumns) : pages[0]] : used.Select(p => pages[p]).ToList();
        var renumbered = blocks.Select(b => b with { Page = Math.Max(0, used.IndexOf(b.Page)) }).ToList();
        var next = new Dictionary<(int Page, int Column), int>();
        var placed = renumbered.Select(b =>
        {
            var columns = kept[b.Page].Columns;
            var column = Math.Clamp(b.Column, 0, columns - 1);
            var x = (int)Math.Round(column * (double)WallGrid.Columns / columns, MidpointRounding.AwayFromZero);
            var right = (int)Math.Round((column + 1) * (double)WallGrid.Columns / columns, MidpointRounding.AwayFromZero);
            var h = b.Collapsed ? 1 : RowsOf(b.Size);
            var y = next.GetValueOrDefault((b.Page, column));
            next[(b.Page, column)] = y + h;
            return b with { Column = column, X = x, W = right - x, H = h, Y = Math.Min(y, WallGrid.MaxRows - h) };
        }).ToList();
        return (placed, kept);
    }

    /// <summary>Valid column layout (pages, columns, column of each block); a wall without pages keeps the grid.</summary>
    public static bool LayoutValid(IReadOnlyList<WallBlockDto> blocks, IReadOnlyList<WallPageDto>? pages)
    {
        if (pages is null)
            return true;
        if (pages.Count is < 1 or > WallRules.MaxPages || pages.Any(p => p is null || p.Columns is < MinColumns or > MaxColumns))
            return false;
        return blocks.All(b => b is null || b.Page >= 0 && b.Page < pages.Count && b.Column >= 0 && b.Column < pages[b.Page].Columns);
    }

    /// <summary>Settings of a block within their bounds (title, refresh, scope, measures, period, known choices).</summary>
    public static bool OptionsValid(WallBlockDto block)
    {
        if (block.Title is { } title && (string.IsNullOrWhiteSpace(title) || title.Length > MaxTitleLength))
            return false;
        if (block.RefreshSeconds is { } refresh && !BlockRefreshChoices.Contains(refresh))
            return false;
        if (!Enum.IsDefined(block.Size) || !Enum.IsDefined(block.Window) || block.Measure is { } m && !Enum.IsDefined(m) || block.Count is { } c && !Enum.IsDefined(c))
            return false;
        if (block.Hours is < 1 or > MaxHours || Text(block.Group) || Text(block.LossNode))
            return false;
        return Scope(block.Nodes) && Scope(block.Tags) && Scope(block.Pools) && Scope(block.Clients)
               && Choices(block.VmColumns) && Choices(block.Measures) && Choices(block.Sources) && Choices(block.Families);

        static bool Text(string? value) => value is not null && (string.IsNullOrWhiteSpace(value) || value.Length > MaxScopeText);
        static bool Scope(IReadOnlyList<string>? values) => values is null || values.Count is > 0 and <= MaxScopeItems && values.All(v => !Text(v) && v is not null);
        static bool Choices<T>(IReadOnlyList<T>? values) where T : struct, Enum => values is null || values.Count <= 16 && values.All(v => Enum.IsDefined(v));
    }

    /// <summary>Family of a Proxmox task according to its type (vzdump: backup, qmigrate: migration…).</summary>
    public static WallTaskFamily TaskFamily(string? type) => type switch
    {
        "vzdump" or "backup" => WallTaskFamily.Backup,
        "qmigrate" or "vzmigrate" or "hamigrate" => WallTaskFamily.Migration,
        "qmstart" or "vzstart" or "startall" or "hastart" => WallTaskFamily.Start,
        "qmstop" or "qmshutdown" or "vzstop" or "vzshutdown" or "stopall" or "hastop" => WallTaskFamily.Stop,
        _ => WallTaskFamily.Other
    };

    /// <summary>Duration of a Chart window.</summary>
    public static TimeSpan Span(WallWindow window) => window switch
    {
        WallWindow.SixHours => TimeSpan.FromHours(6),
        WallWindow.Day => TimeSpan.FromHours(24),
        WallWindow.Week => TimeSpan.FromDays(7),
        _ => TimeSpan.FromHours(1)
    };

    /// <summary>rrddata period read for a window (6 h is read within the day).</summary>
    public static string Timeframe(WallWindow window) => window switch
    {
        WallWindow.SixHours or WallWindow.Day => "day",
        WallWindow.Week => "week",
        _ => "hour"
    };

    /// <summary>Long rrddata periods requested by the wall Charts ("day", "week"): the hour is always read.</summary>
    public static IReadOnlyList<string> LongTimeframes(IEnumerable<WallBlockDto> blocks) =>
        [.. blocks.Where(b => b.Kind == WallBlockKind.Chart).Select(b => Timeframe(b.Window)).Where(t => t != "hour").Distinct().Order(StringComparer.Ordinal)];

    /// <summary>
    ///     Blocks slower than the wall: their last computation is kept as long as their refresh has not elapsed (and the block has not
    ///     changed); the others are taken as they are and noted.
    /// </summary>
    public static WallViewDto Hold(WallViewDto fresh, WallDto wall, IDictionary<int, (DateTimeOffset At, string Block, WallBlockView View)> cache,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(fresh);
        ArgumentNullException.ThrowIfNull(cache);
        var blocks = fresh.Blocks.Select(view =>
        {
            if (view.Index < 0 || view.Index >= wall.Blocks.Count)
                return view;
            // The wall is read again at each pass: the block is compared by its content (its lists are new instances).
            var block = wall.Blocks[view.Index];
            var key = System.Text.Json.JsonSerializer.Serialize(block);
            if (block.RefreshSeconds is { } seconds && seconds > fresh.RefreshSeconds && cache.TryGetValue(view.Index, out var kept)
                && kept.Block == key && now - kept.At < TimeSpan.FromSeconds(seconds))
                return kept.View;
            cache[view.Index] = (now, key, view);
            return view;
        }).ToList();
        return fresh with { Blocks = blocks };
    }

    private static (IReadOnlyList<WallBlockDto> Blocks, int Index) Insert(List<WallBlockDto> rest, WallBlockDto block, int position)
    {
        var target = Enumerable.Range(0, rest.Count).Where(i => rest[i].Page == block.Page && rest[i].Column == block.Column).ToList();
        var at = target.Count == 0 ? rest.Count : position <= 0 ? target[0] : position >= target.Count ? target[^1] + 1 : target[position];
        rest.Insert(at, block);
        return (rest, at);
    }
}
