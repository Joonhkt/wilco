using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Computations of the Settings page (open theme, drafts, anchors, summary texts): pure core, the page only keeps the state and the markup.</summary>
public static class SettingsPageRules
{
    /// <summary>HTML identifier of a setting's control ("setting-operations-migrations-reserve-ram").</summary>
    public static string Id(string key) => "setting-" + key.Replace('.', '-');

    /// <summary>Link of a theme ("/settings?g=sante").</summary>
    public static string GroupLink(string group) => $"/settings?g={SettingGroups.Slug(group)}";

    /// <summary>Anchor of a subheading in the list ("sp-sec-ceph").</summary>
    public static string SectionAnchor(string section) => "sp-sec-" + ReadableUrlRules.Slug(section);

    /// <summary>Audit log filtered on the exact key of the setting.</summary>
    public static string HistoryHref(string key) => AppLinks.AuditTarget(key);

    /// <summary>Themes present, in catalog order.</summary>
    public static IReadOnlyList<string> Groups(IReadOnlyList<SettingDto>? settings) => [.. SettingGroups.All.Where(g => settings?.Any(s => s.Group == g) == true)];

    /// <summary>Displayed theme: that of the address, or that of the requested setting; the only allowed theme (Management only).</summary>
    public static string? CurrentGroup(string? groupQuery, string? key, IReadOnlyList<SettingDto>? settings, bool pilotageOnly)
    {
        var groups = Groups(settings);
        return SettingGroups.FromQuery(groupQuery) is { } g && groups.Contains(g) ? g
            : key is { } k && settings?.FirstOrDefault(s => s.Key == k) is { } asked ? asked.Group
            : pilotageOnly ? (groups.Count > 0 ? groups[0] : null)
            : null;
    }

    /// <summary>Drafts that change the value in use.</summary>
    public static List<(SettingDto Setting, string Draft)> Pending(IEnumerable<SettingDto>? settings, IReadOnlyDictionary<string, string> drafts) =>
        [.. (settings ?? []).Where(s => drafts.TryGetValue(s.Key, out var d) && !string.Equals(d, s.Value, StringComparison.Ordinal)).Select(s => (s, drafts[s.Key]))];

    /// <summary>Subheadings of a theme, in list order (beginning of each setting's label).</summary>
    public static IEnumerable<string> Sections(IEnumerable<SettingDto>? settings, string group) =>
        (settings ?? []).Where(s => s.Group == group).Select(s => SettingSearch.Section(s).Section).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal);

    /// <summary>Same validation as the API (shared core), to report the error before sending.</summary>
    public static string? Validate(SettingDto setting, string draft) =>
        SettingRules.Validate(new SettingDefinition(setting.Key, setting.Group, setting.Label, setting.Description, setting.Type, setting.Default,
            setting.Min, setting.Max, setting.Unit, setting.Choices), draft);

    /// <summary>Maximum size of an imported theme, in bytes: the setting in MB, 5 MB if it is missing or not an integer.</summary>
    public static long ThemeMaxBytes(IEnumerable<SettingDto>? settings) =>
        (settings?.FirstOrDefault(s => s.Key == SecuritySettings.ThemeMaxMegabytes.Key) is { } max && long.TryParse(max.Value, out var mb) ? mb : 5) * 1024 * 1024;

    /// <summary>Themes offered for the default theme; a choice absent from the list (removed theme) stays visible, last.</summary>
    public static IReadOnlyList<SelectOption<string>> ThemeOptions(IEnumerable<ThemeDto>? themes, string current)
    {
        var options = (themes ?? []).Select(t => new SelectOption<string>(t.Id, t.Name)).ToList();
        if (options.All(o => o.Value != current))
            options.Add(new SelectOption<string>(current, current));
        return options;
    }

    /// <summary>Template number given by default to a ticked image: the first one of the default setting, otherwise the smallest allowed number.</summary>
    public static int FirstImageVmId(string defaultCatalog) => CloudModelRules.ParseCatalog(defaultCatalog) is [var head, ..] ? head.VmId : NewVmRules.MinVmId;

    /// <summary>"Sunday at 4 am, test datacenters only."; unticked: refreshed with one click.</summary>
    public static string RefreshSummary(string autoRefresh, string? dayLabel, string? hour) =>
        autoRefresh != "true"
            ? T("Rafraîchis d'un clic seulement")
            : T("{0} à {1} h, datacenters de test seulement.", dayLabel ?? "?", hour ?? "?");

    /// <summary>Message of the grouped save: the number of settings, and those waiting for the API to restart.</summary>
    public static string SavedMessage(int saved, int savedRestart)
    {
        var restart = savedRestart > 0;
        return saved > 1
            ? restart
                ? savedRestart == 1
                    ? T("{0} réglages enregistrés, dont {1} effectif au prochain redémarrage de l'API.", saved, savedRestart)
                    : T("{0} réglages enregistrés, dont {1} effectifs au prochain redémarrage de l'API.", saved, savedRestart)
                : T("{0} réglages enregistrés.", saved)
            : restart ? T("Réglage enregistré, effectif au prochain redémarrage de l'API.") : T("Réglage enregistré.");
    }

    /// <summary>What this version accepts: "from 1 to 720 h", "up to", "from", or "does not read it" (unreadable, without bounds); <paramref name="show" /> writes a bound.</summary>
    public static string Accepted(SettingDto setting, Func<SettingDto, string, string> show) => (setting.Min, setting.Max) switch
    {
        ({ } min, { } max) => T("cette version accepte de {0} à {1}", Number(min), show(setting, max.ToString(CultureInfo.InvariantCulture))),
        (null, { } max) => T("cette version accepte jusqu'à {0}", show(setting, max.ToString(CultureInfo.InvariantCulture))),
        ({ } min, null) => T("cette version accepte à partir de {0}", show(setting, min.ToString(CultureInfo.InvariantCulture))),
        _ => T("cette version ne la lit pas")
    };

    /// <summary>Number in the current culture, four decimals at most.</summary>
    public static string Number(double value) => value.ToString("#,0.####", CultureInfo.CurrentCulture);

    /// <summary>Value of a number with its unit if any ("720 h", "1 day").</summary>
    public static string NumberWithUnit(double number, string? unit) =>
        string.IsNullOrEmpty(unit) ? Number(number) : $"{Number(number)} {SettingRules.Singular(number, unit)}";

    /// <summary>Fonts of a theme ("Text: Exemple Sans · Headings: Exemple Serif · Monospace: Exemple Mono"), null without typography.</summary>
    public static string? ThemeFonts(ThemeDto theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        if (theme.Typography is not { } typography)
            return null;
        var parts = new List<string>();
        void Add(string label, string? stack)
        {
            if (ThemeTypographyRules.IsStack(stack))
                parts.Add(T(label, ThemeTypographyRules.FirstFamily(stack!)));
        }

        Add("Texte : {0}", typography.Body);
        Add("Titres : {0}", typography.Title);
        Add("Chasse fixe : {0}", typography.Mono);
        if (parts.Count == 0 && typography.Fonts.Count > 0)
            parts.Add(T("Polices : {0}", string.Join(", ", typography.Fonts.Select(f => f.Family).Distinct(StringComparer.Ordinal))));
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    /// <summary>List of families of a theme's sample sentence (text, otherwise headings), checked again; null without typography.</summary>
    public static string? ThemeSampleFont(ThemeDto theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        var stack = theme.Typography?.Body ?? theme.Typography?.Title;
        return ThemeTypographyRules.IsStack(stack) ? stack!.Trim() : null;
    }

    /// <summary>
    ///     "Imported on 22/10 by Claire Dubois · 6 people", "Shipped with the application, updated on 22/10", "Built-in · 2 people";
    ///     <paramref name="displayName" /> writes the person's name.
    /// </summary>
    public static string ThemeOrigin(ThemeDto theme, Func<string?, string> displayName)
    {
        string origin;
        if (theme.BuiltIn || theme.ImportedAt is not { } at)
            origin = T("De base");
        else
        {
            var date = at.ToLocalTime().ToString("dd/MM", CultureInfo.CurrentCulture);
            // The API writes "livré avec l'application" (in its language at startup) as the importer of a shipped theme.
            origin = Shipped(theme.ImportedBy)
                ? T("Livré avec l'application, mis à jour le {0}", date)
                : T("Importé le {0} par {1}", date, theme.ImportedBy?.Contains('@', StringComparison.Ordinal) != false ? displayName(theme.ImportedBy) : theme.ImportedBy);
        }

        return theme.Users switch
        {
            0 => origin,
            1 => origin + " · " + T("1 personne"),
            _ => origin + " · " + T("{0} personnes", theme.Users)
        };
    }

    /// <summary>Importer written by the API for a shipped theme (Theme_Shipped_ImportedBy), in either language.</summary>
    private static bool Shipped(string? importedBy) => importedBy is { Length: > 0 }
        && Languages.All.Any(l => string.Equals(Messages.ResourceManager.GetString(nameof(Messages.Theme_Shipped_ImportedBy), new CultureInfo(l)), importedBy, StringComparison.OrdinalIgnoreCase));

    /// <summary>Names shown at most when "Production arming by passkey" is switched on.</summary>
    private const int PasskeyScheduleNames = 10;

    /// <summary>What "Production arming by passkey" changes for the schedules already approved, and for the servers that a module serves; null: nothing.</summary>
    public static string? PasskeySchedules(PasskeySchedulesDto schedules)
    {
        ArgumentNullException.ThrowIfNull(schedules);
        var parts = new List<string>();
        if (schedules.Continuing > 0)
            parts.Add(T("Programmations qui continuent sans rien redemander : {0}.", schedules.Continuing));
        if (schedules.ToSign.Count > 0)
        {
            var names = string.Join(", ", schedules.ToSign.Take(PasskeyScheduleNames));
            if (schedules.ToSign.Count > PasskeyScheduleNames)
                names += T(" et {0} de plus", schedules.ToSign.Count - PasskeyScheduleNames);
            parts.Add(T("À ouvrir et à signer, derrière un connecteur distant : {0}.", names));
        }

        if (schedules.ByModule)
            parts.Add(T("Sur un serveur servi par un module PBS, Docker ou HAProxy, une action qui demande plusieurs signatures sera refusée."));
        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    /// <summary>"2 themes imported, 1 rejected, 3 files · read at 10:42", "No .zip in the folder".</summary>
    public static string ThemeFolderSummary(ThemeFolderStatusDto folder)
    {
        if (folder.ScannedAt is not { } at)
            return T("Pas encore lu.");
        var read = at.ToLocalTime().ToString("t", CultureInfo.CurrentCulture);
        return folder.Items.Count == 0
            ? T("Aucun .zip dans le dossier · lu à {0}", read)
            : T("{0} importés, {1} refusés, {2} fichiers · lu à {3}", folder.Imported, folder.Refused, folder.Items.Count, read);
    }

    /// <summary>Tooltip of the "changed" marker: carried over from the old configuration, or changed by a given person on a given date.</summary>
    public static string OriginTitle(SettingDto setting, Func<string?, string> displayName)
    {
        var when = setting.UpdatedAt is { } at ? T(", le {0}", DisplayFormat.DateTime(at)) : "";
        return setting.UpdatedBy == "system" ? T("Repris une seule fois de l'ancienne configuration du serveur{0}", when) : T("Modifié par {0}{1}", displayName(setting.UpdatedBy), when);
    }
}
