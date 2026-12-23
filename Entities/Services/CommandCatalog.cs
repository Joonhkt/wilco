using System.Globalization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>What a command of the "/" palette does.</summary>
public enum CommandAction
{
    /// <summary>Ouvre <see cref="CommandEntry.Href" />.</summary>
    Navigate,

    /// <summary>Toggles the light / dark theme.</summary>
    ToggleTheme,

    /// <summary>Opens the global search (F1).</summary>
    OpenSearch,

    /// <summary>Shows the shortcut help ("?").</summary>
    ShowShortcuts
}

/// <summary>A command of the "/" palette.</summary>
/// <param name="Label">Label.</param>
/// <param name="Icon">Bootstrap icon.</param>
/// <param name="Kind">Kind shown on the right (Action, Page, Display…).</param>
/// <param name="Hint">Hint in grey.</param>
/// <param name="Roles">Set of roles (<see cref="UserRoles" />) that sees it; null: everyone.</param>
/// <param name="Action">What it does.</param>
/// <param name="Href">Address opened (<see cref="CommandAction.Navigate" />).</param>
/// <param name="Manage">Modifies or administers: hidden in "view as" (read-only).</param>
public sealed record CommandEntry(
    string Label,
    string Icon,
    string Kind,
    string? Hint,
    string? Roles,
    CommandAction Action = CommandAction.Navigate,
    string? Href = null,
    bool Manage = false);

/// <summary>
///     "/" command palette: common risk-free actions (each one opens its screen, nothing runs without confirmation),
///     display, then the pages the person can open (<see cref="PaletteCatalog.For" />). Keyboard filtering:
///     <see cref="Filter" />.
/// </summary>
public static class CommandCatalog
{
    /// <summary>Actions offered at the top, in this order.</summary>
    public static IReadOnlyList<CommandEntry> Actions => _Actions.Value;

    private static readonly PerLanguage<IReadOnlyList<CommandEntry>> _Actions = new(() =>
    [
        new(Messages.Command_NewVm, CommandIcons.Create, Messages.Command_Kind_Action, Messages.Command_NewVm_Hint, UserRoles.CreateVm, Href: "/inventory?new=1",
            Manage: true),
        new(Messages.Palette_LaboNew, "bi-plus-square", Messages.Command_Kind_Action, Messages.Command_NewEnvironment_Hint, UserRoles.UseLabo,
            Href: "/lab/new", Manage: true),
        new(Messages.CephSetup_Title, "bi-diagram-3", Messages.Command_Kind_Action, Messages.Command_CephSetup_Hint, UserRoles.ManageCeph,
            Href: $"/tools?tool={ToolIds.CephSetup}", Manage: true),
        new(Messages.Command_AllTasks, "bi-list-task", Messages.Command_Kind_Action, Messages.Command_AllTasks_Hint, UserRoles.ReadTasks, Href: "/tasks"),
        new(Messages.Command_Search, "bi-search", Messages.Command_Kind_Action, Messages.Command_Search_Hint_Default, null, CommandAction.OpenSearch),
        new(Messages.Command_Theme, "bi-circle-half", Messages.Command_Kind_Display, Messages.Command_Theme_Hint, null, CommandAction.ToggleTheme),
        new(Messages.Command_Shortcuts, "bi-keyboard", Messages.Command_Kind_Display, Messages.Command_Shortcuts_Hint, null, CommandAction.ShowShortcuts)
    ]);

    /// <summary>The person's commands: the actions they are allowed, then their pages; a page already opened by an action is not repeated.</summary>
    /// <param name="access">The person's rights.</param>
    /// <param name="dark">Applied theme (dark or light), named by the theme command; null if unknown.</param>
    public static IReadOnlyList<CommandEntry> For(UiAccess access, bool? dark = null)
    {
        ArgumentNullException.ThrowIfNull(access);
        var actions = Actions.Where(c => (c.Roles is null || access.InAny(c.Roles)) && !(c.Manage && access.ViewingAs))
            .Select(c => c.Action switch
            {
                CommandAction.OpenSearch => c with { Hint = SearchHint(access) },
                CommandAction.ToggleTheme when dark is { } isDark => c with { Hint = isDark ? Messages.Command_Theme_Hint_Dark : Messages.Command_Theme_Hint_Light },
                _ => c
            }).ToList();
        var taken = actions.Where(a => a.Href is not null).Select(a => a.Href!).ToHashSet(StringComparer.Ordinal);
        var pages = PaletteCatalog.For(access).Where(p => !taken.Contains(p.Href))
            .Select(p => new CommandEntry(p.Label, p.Icon, p.Kind, p.Hint, p.Roles, CommandAction.Navigate, p.Href, p.Manage));
        return [.. actions, .. pages];
    }

    /// <summary>The "/" palette offers this person the action that opens <paramref name="href" /> (right held, not read-only).</summary>
    /// <param name="access">The person's rights.</param>
    /// <param name="href">Address of the catalog action ("/inventory?new=1": new VM, "/lab/new": new environment).</param>
    public static bool Offers(UiAccess access, string href)
    {
        ArgumentNullException.ThrowIfNull(access);
        return Actions.Any(c => c.Href == href && (c.Roles is null || access.InAny(c.Roles)) && !(c.Manage && access.ViewingAs));
    }

    /// <summary>
    ///     What the search finds for the person: "A VM, a node, a client" only with those rights; without any,
    ///     "A page, help".
    /// </summary>
    public static string SearchHint(UiAccess access)
    {
        ArgumentNullException.ThrowIfNull(access);
        var parts = new List<string>();
        if (access.InAny(UserRoles.ReadInventory))
            parts.Add(Messages.Command_Search_Hint_Inventory);
        if (access.InAny(UserRoles.UseClients))
            parts.Add(Messages.Command_Search_Hint_Clients);
        if (access.InAny(UserRoles.UseLabo))
            parts.Add(Messages.Command_Search_Hint_Labo);
        var text = parts.Count > 0 ? string.Join(", ", parts) : Messages.Command_Search_Hint_Default;
        return string.Concat(text[..1].ToUpper(CultureInfo.CurrentCulture), text[1..]);
    }

    /// <summary>
    ///     Commands kept for the input, best first (catalog order on ties): all of them, in order, without input.
    ///     See <see cref="Score" />.
    /// </summary>
    public static IReadOnlyList<CommandEntry> Filter(IReadOnlyList<CommandEntry> commands, string? query)
    {
        ArgumentNullException.ThrowIfNull(commands);
        var words = Words(query);
        if (words.Count == 0)
            return commands;
        return [.. commands.Select((c, i) => (Command: c, Index: i, Score: Score(c, words)))
            .Where(x => x.Score is not null)
            .OrderBy(x => x.Score).ThenBy(x => x.Index)
            .Select(x => x.Command)];
    }

    /// <summary>
    ///     Rank of a command for the typed words (case and accents ignored), null if it does not match: 0 the label starts with the
    ///     input, 1 each word starts a word of the label, 2 the initials of the label ("ne": New environment), 3 the label contains all
    ///     the words, 4 the words are in the kind or the hint.
    /// </summary>
    public static int? Score(CommandEntry command, IReadOnlyList<string> words)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(words);
        if (words.Count == 0)
            return 0;
        var label = command.Label;
        if (PaletteCatalog.StartsWith(label, string.Join(' ', words)))
            return 0;
        var labelWords = Words(label);
        if (words.All(w => labelWords.Any(l => PaletteCatalog.StartsWith(l, w))))
            return 1;
        if (words.Count == 1 && words[0].Length >= 2 && PaletteCatalog.StartsWith(Initials(labelWords), words[0]))
            return 2;
        if (PaletteCatalog.Matches(label, words))
            return 3;
        return PaletteCatalog.Matches($"{label} {command.Kind} {command.Hint}", words) ? 4 : null;
    }

    private static string Initials(IEnumerable<string> words) => string.Concat(words.Select(w => w[0]));

    private static List<string> Words(string? text) =>
        [.. (text ?? "").Split([' ', '\'', '’', '-', '(', ')', ':', '·'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(w => w.ToLower(CultureInfo.GetCultureInfo("fr-FR")))];
}
