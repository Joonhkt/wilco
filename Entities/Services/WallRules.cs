using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Wall screens, pure core shared by front end + API: name (address <c>/wall/&lt;nom&gt;</c>), validation of a wall, free name of a
///     copy, blocks of the main wall (those of the original /wall, in their order).
/// </summary>
public static partial class WallRules
{
    /// <summary>Name of the main wall (address <c>/wall</c>), reserved: no other wall takes it.</summary>
    public const string MainName = "principal";

    public const int Columns = WallGrid.Columns;
    public const int MaxRowsInGrid = 24;
    public const int MaxNameLength = 40;
    public const int MaxTitleLength = 80;
    public const int MaxBlocks = 40;
    public const int MaxPages = 6;
    public const int MaxListRows = 50;

    /// <summary>Offered refresh rates (10 s, 30 s, 1 min, 5 min); <c>null</c>: the global setting.</summary>
    public static readonly IReadOnlyList<int> RefreshChoices = [10, 30, 60, 300];

    /// <summary>Blocks of the main wall, like the original /wall: datacenters at the top, then alerts, VMs, clients and "In progress".</summary>
    public static readonly IReadOnlyList<WallBlockDto> MainBlocks =
    [
        new(WallBlockKind.Datacenters, 0, 0, 16, 4, null, null, null, null),
        new(WallBlockKind.HealthAlerts, 0, 4, 5, 4, null, null, null, null),
        new(WallBlockKind.RunningVms, 5, 4, 3, 2, null, null, null, null),
        new(WallBlockKind.ClientIncidents, 5, 6, 3, 2, null, null, null, null),
        new(WallBlockKind.Ongoing, 8, 4, 8, 4, null, null, null, null)
    ];

    /// <summary>Refusal of the name (empty, characters, length, "principal" taken by another wall), or null.</summary>
    public static string? NameError(string? name, bool isMain)
    {
        if (string.IsNullOrEmpty(name) || !NamePattern().IsMatch(name))
            return string.Format(CultureInfo.CurrentCulture, Messages.Wall_Error_Name, MaxNameLength);
        return !isMain && name == MainName ? Messages.Wall_Error_NameReserved : null;
    }

    /// <summary>Refusal of a wall (name, title, refresh, blocks in the grid, thresholds, rows), or null.</summary>
    public static string? Validate(WallSaveRequest? request, bool isMain)
    {
        if (request is null)
            return Messages.Error_Validation_Data;
        if (NameError(isMain ? MainName : request.Name, isMain) is { } name)
            return name;
        if (string.IsNullOrWhiteSpace(request.Title) || request.Title.Length > MaxTitleLength)
            return string.Format(CultureInfo.CurrentCulture, Messages.Wall_Error_Title, MaxTitleLength);
        if (Validation.HiddenCharacters.NameError(request.Title) is { } hidden)
            return hidden;
        if (request.RefreshSeconds is { } refresh && !RefreshChoices.Contains(refresh))
            return Messages.Wall_Error_Refresh;
        if (request.Blocks is null || request.Blocks.Count > MaxBlocks)
            return string.Format(CultureInfo.CurrentCulture, Messages.Wall_Error_Blocks, MaxBlocks);
        if (!WallColumns.LayoutValid(request.Blocks, request.Pages))
            return Messages.Wall_Error_Placement;
        return request.Blocks.Select(BlockError).FirstOrDefault(e => e is not null);
    }

    /// <summary>
    ///     Is the wall read still the one in the database? Comparison within 2 microseconds (the database precision): the value read back,
    ///     rounded by the database, stays equal to the one the save had returned.
    /// </summary>
    public static bool SameVersion(DateTimeOffset read, DateTimeOffset stored) =>
        Math.Abs(read.UtcTicks - stored.UtcTicks) <= 2 * TimeSpan.TicksPerMicrosecond;

    /// <summary>
    ///     Free name for a copy: <c>&lt;nom&gt;-copie</c>, then <c>-copie-2</c>, <c>-copie-3</c>…; the original name is shortened to fit
    ///     within <see cref="MaxNameLength" />.
    /// </summary>
    public static string CopyName(string name, IReadOnlyCollection<string> taken)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(taken);
        for (var n = 1;; n++)
        {
            var candidate = Fit(name, n == 1 ? "-copie" : $"-copie-{n.ToString(CultureInfo.InvariantCulture)}");
            if (!taken.Contains(candidate))
                return candidate;
        }
    }

    /// <summary>
    ///     Name of a copy made by a limited account: <c>&lt;nom&gt;-copie-&lt;marque&gt;</c>, the mark drawn at random by the caller;
    ///     never derived from taken names, some of which are hidden from them (a "-copie-2" would reveal a "-copie" they do not see).
    /// </summary>
    public static string LimitedCopyName(string name, string tag)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentException.ThrowIfNullOrEmpty(tag);
        return Fit(name, "-copie-" + tag);
    }

    /// <summary>Original name shortened so that the suffix fits within <see cref="MaxNameLength" />.</summary>
    private static string Fit(string name, string suffix) =>
        (name.Length + suffix.Length > MaxNameLength ? name[..(MaxNameLength - suffix.Length)].TrimEnd('-') : name) + suffix;

    private static string? BlockError(WallBlockDto? block)
    {
        // Compared without addition: X + W overflowed the integer and passed the check.
        if (block is null || !Enum.IsDefined(block.Kind) || block.X < 0 || block.Y < 0 || block.W < 1 || block.H < 1 || block.W > Columns - block.X
            || block.H > MaxRowsInGrid - block.Y)
            return Messages.Wall_Error_Placement;
        if (block.WarningPercent is < 1 or > 100 || block.CriticalPercent is < 1 or > 100
            || block is { WarningPercent: { } warning, CriticalPercent: { } critical } && warning >= critical)
            return Messages.Wall_Error_Thresholds;
        if (Pair(block.CpuWarning, block.CpuCritical) || Pair(block.DiskWarning, block.DiskCritical) || !Enum.IsDefined(block.Sort))
            return Messages.Wall_Error_Thresholds;
        if (block.Page is < 0 or >= MaxPages)
            return Messages.Wall_Error_Placement;
        // Module block: a declared block (Entities/Modules, WallBlocks); the other kinds carry none.
        if (block.Kind == WallBlockKind.Module ? Modules.ModuleCatalog.WallBlock(block.Module) is null : block.Module is not null)
            return Messages.Wall_Error_Placement;
        if (!WallColumns.OptionsValid(block))
            return Messages.Wall_Error_Options;
        if (block.MaxRows is < 1 or > MaxListRows)
            return string.Format(CultureInfo.CurrentCulture, Messages.Wall_Error_Rows, MaxListRows);
        return block.DatacenterIds is { Count: 0 } ? Messages.Wall_Error_Datacenters : null;
    }

    // Threshold outside 1 to 100, or orange not below red (when both are set).
    private static bool Pair(int? warning, int? critical) =>
        warning is < 1 or > 100 || critical is < 1 or > 100 || warning is { } w && critical is { } c && w >= c;

    [GeneratedRegex("^[a-z0-9-]{1,40}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();
}
