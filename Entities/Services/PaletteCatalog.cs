using System.Globalization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;

namespace Entities.Services;

/// <summary>An entry of the command palette (Ctrl+K).</summary>
/// <param name="Label">Label; the search also covers the kind and the hint.</param>
/// <param name="Href">Address opened.</param>
/// <param name="Icon">Bootstrap icon.</param>
/// <param name="Kind">Kind shown on the right (Page, Help, Tool…).</param>
/// <param name="Hint">Hint in grey.</param>
/// <param name="Roles">Set of roles (<see cref="UserRoles" />) that sees it; null: everybody.</param>
/// <param name="Manage">Administration page: hidden in "view as" (read only), as in the sidebar.</param>
/// <param name="Keywords">Words searched without being shown (public web address and IP of a client).</param>
public sealed record PaletteEntry(string Label, string Href, string Icon, string Kind, string? Hint, string? Roles, bool Manage = false, string? Keywords = null);

/// <summary>
///     What the Ctrl+K palette offers without a search: the pages the person can open (their roles) and the help of each of their
///     spaces. A page that would be refused is never offered: a developer sees neither infrastructure nor administration.
/// </summary>
public static class PaletteCatalog
{
    /// <summary>
    ///     Pages of the application, in the order of the list shown without a search. Those of administration are not there: they come
    ///     from the Administration menu (<see cref="Administration" />).
    /// </summary>
    public static IReadOnlyList<PaletteEntry> Pages => _Pages.Value;

    private static readonly PerLanguage<IReadOnlyList<PaletteEntry>> _Pages = new(() =>
    [
        Page(Messages.Palette_Dashboard, "/", "bi-speedometer2", Messages.Palette_Dashboard_Hint, UserRoles.ReadDashboard),
        Page(Messages.Noeuds_Palette_Datacenters, "/datacenters", "bi-buildings", Messages.Noeuds_Palette_Datacenters_Hint, UserRoles.ReadInventory),
        Page(Messages.Palette_Vms, "/inventory", "bi-hdd-stack", Messages.Palette_Vms_Hint, UserRoles.ReadInventory),
        Page(Messages.Palette_Docker, "/docker", DockerRules.ContainerIcon, Messages.Palette_Docker_Hint, UserRoles.ReadInventory),
        Page(Messages.Palette_Health, "/health", "bi-heart-pulse", Messages.Palette_Health_Hint, UserRoles.ReadInventory),
        Page(Messages.Palette_Tools, "/tools", "bi-tools", Messages.Palette_Tools_Hint, UserRoles.ReadInventory),
        Page(Messages.Palette_Maintenance, "/tools?tool=maintenance", "bi-wrench-adjustable-circle", Messages.Palette_Maintenance_Hint, UserRoles.MaintainNodes),
        Page(Messages.Palette_FirewallProfiles, AppLinks.FirewallProfiles, "bi-shield-lock", Messages.Palette_FirewallProfiles_Hint, UserRoles.ReadInventory),
        Page(Messages.Palette_GuestAgent, AppLinks.GuestAgent, "bi-plug", Messages.Palette_GuestAgent_Hint, UserRoles.ReadInventory),
        Page(Messages.Palette_BackupPlanner, AppLinks.BackupPlanner(), "bi-calendar-week", Messages.Palette_BackupPlanner_Hint, UserRoles.ReadInventory),
        Page(Messages.Palette_ActionPlanner, AppLinks.ActionPlanner, "bi-calendar2-check", Messages.Palette_ActionPlanner_Hint, UserRoles.ReadInventory),
        Page(Messages.Palette_AppTemplates, "/tools/app-templates", "bi-box-seam", Messages.Palette_AppTemplates_Hint, UserRoles.BrowseAppTemplates),
        Page(Messages.Palette_Reports, "/reports", "bi-clipboard-data", Messages.Palette_Reports_Hint, UserRoles.ReadInventory),
        Page(Messages.Palette_Isos, "/isos", "bi-disc", Messages.Palette_Isos_Hint, UserRoles.ReadInventory),
        Page(Messages.Palette_Services, "/reports/services", "bi-globe2", Messages.Palette_Services_Hint, UserRoles.ReadInventory),
        Page(Messages.Palette_Pbs, "/pbs", "bi-archive", Messages.Palette_Pbs_Hint, UserRoles.ReadPbs),
        Page(Messages.Palette_Tasks, "/tasks", "bi-list-task", Messages.Palette_Tasks_Hint, UserRoles.ReadInventory),
        Page(Messages.Palette_LaboWilco, "/lab", "bi-eyedropper", Messages.Palette_LaboWilco_Hint, UserRoles.UseLabo),
        Page(Messages.Palette_LaboNew, "/lab/new", "bi-plus-square", Messages.Palette_LaboNew_Hint, UserRoles.UseLabo),
        Page(Messages.Palette_LaboAll, "/lab/all", "bi-boxes", Messages.Palette_LaboAll_Hint, UserRoles.ManageLabo, true),
        Page(Messages.Palette_LaboSettings, "/lab/settings", "bi-sliders", Messages.Palette_LaboSettings_Hint, UserRoles.ManageLabo, true),
        Page(Messages.Palette_LaboTemplates, "/lab/templates", "bi-person-check", Messages.Palette_LaboTemplates_Hint, UserRoles.ManageLabo, true),
        Page(Messages.Palette_LaboRequests, "/lab/requests", "bi-envelope-paper", Messages.Palette_LaboRequests_Hint, UserRoles.ApproveLaboExtensions, true),
        Page(Messages.Palette_Clients, "/clients", "bi-buildings", Messages.Palette_Clients_Hint, UserRoles.UseClients),
        Page(Messages.Clients_Palette_Registry, AppLinks.ClientsRegistry, "bi-journal-text", Messages.Clients_Palette_Registry_Hint,
            UserRoles.ManageClientsRegistry, true),
        Page(Messages.ClientOps_Palette_Catalog, AppLinks.ClientsCatalog, "bi-ui-checks-grid", Messages.ClientOps_Palette_Catalog_Hint,
            UserRoles.ManageClientsCatalog, true),
        Page(Messages.ClientOps_Palette_Deploy, AppLinks.ClientsDeploy, "bi-plus-square", Messages.ClientOps_Palette_Deploy_Hint, UserRoles.DeployClients, true),
        new(Messages.Palette_Account, "/account", "bi-person-circle", Messages.Palette_Kind_Page, Messages.Palette_Account_Hint, null, Keywords: Messages.Palette_Account_Keywords),
        new(Messages.Palette_Pilotage, DocsSections.PageUrl(DocsSections.PilotagePage), "bi-question-circle", Messages.Palette_Kind_Help,
            Messages.Palette_Pilotage_Hint, UserRoles.ReadPilotage),
        // Module pages (Entities/Modules), after these.
        .. Modules.ModuleCatalog.Pages.Select(p => Page(Localization.Text.T(p.Label), p.Href, p.Icon, Localization.Text.T(p.Hint), p.Roles))
    ]);

    /// <summary>
    ///     Pages grouped with the help, at the bottom of the sidebar (the reverse proxy sites, the web links to the Proxmox VE and PBS
    ///     interfaces): offered just before the help pages.
    /// </summary>
    public static IReadOnlyList<PaletteEntry> NearHelp => _NearHelp.Value;

    private static readonly PerLanguage<IReadOnlyList<PaletteEntry>> _NearHelp = new(() =>
    [
        Page(Messages.Palette_ReverseProxy, "/reverse-proxy", "bi-signpost-split", Messages.Palette_ReverseProxy_Hint, UserRoles.ReadInventory),
        Page(Messages.Palette_Links, "/links", "bi-link-45deg", Messages.Palette_Links_Hint, UserRoles.ReadInventory)
    ]);

    /// <summary>
    ///     Allowed pages, allowed administration pages, the pages grouped with the help, then the help of each space: everything the
    ///     palette shows before the first letter typed (in sidebar order).
    /// </summary>
    public static IReadOnlyList<PaletteEntry> For(UiAccess access) =>
        [.. Visible(access, Pages), .. Administration(access), .. Visible(access, NearHelp), .. Helps(access)];

    /// <summary>
    ///     Everything the sidebar shows under Administration and that the person can open, in menu order: the Administration page
    ///     (key figures, from two permitted pages), then each page followed by its tabs (PBS servers, API tokens,
    ///     notification log) and, after Settings, by its themes. Grouped under the "Administration" kind, nothing in "view as".
    /// </summary>
    public static IReadOnlyList<PaletteEntry> Administration(UiAccess access)
    {
        var menu = AdministrationMenu.For(access);
        List<PaletteEntry> entries = [];
        if (AdministrationMenu.HasOverview(menu))
            entries.Add(new(Messages.Administration_Title, AdministrationMenu.BasePath, "bi-gear", Messages.Administration_Title, Messages.Administration_Overview_Hint, null, true,
                Messages.Administration_Overview_Keywords));
        foreach (var entry in menu.SelectMany(g => g.Entries))
        {
            entries.Add(new(entry.Label, entry.Href, entry.Icon, Messages.Administration_Title, entry.Hint, entry.Roles, true, entry.Keywords));
            entries.AddRange((entry.Shortcuts ?? []).Select(s => new PaletteEntry(s.Label, s.Href, s.Icon, Messages.Administration_Title, s.Hint, entry.Roles, true, s.Keywords)));
            if (entry.Href == SettingsHref)
                entries.AddRange(SettingGroupsFor(access).Select(g => new PaletteEntry(
                    string.Format(CultureInfo.CurrentCulture, Messages.Palette_SettingsGroupOf, SettingGroups.ShortName(g)), SettingsGroupHref(g), SettingGroups.Icon(g),
                    Messages.Administration_Title, SettingGroups.Description(g), entry.Roles, true, $"{Text.T(g)} {SettingGroups.Description(g)} {entry.Keywords}")));
        }

        return entries;
    }

    private const string SettingsHref = "/settings";

    /// <summary>Themes of the Settings page that the person opens: all of them with "Edit settings", only the Operations theme with "Set the costs".</summary>
    private static IEnumerable<string> SettingGroupsFor(UiAccess access) =>
        access.InAny(UserRoles.ManageSettings) ? SettingGroups.All : [SettingGroups.Pilotage];

    /// <summary>Address of a theme of the Settings page ("/settings?g=pilotage"), like its tiles.</summary>
    public static string SettingsGroupHref(string group) => $"{SettingsHref}?g={SettingGroups.Slug(group)}";

    /// <summary>The entries the person can open, in order: a role of their set, and nothing administrative in "view as".</summary>
    public static IReadOnlyList<PaletteEntry> Visible(UiAccess access, IEnumerable<PaletteEntry> entries) =>
        entries.Where(e => (e.Roles is null || access.InAny(e.Roles)) && !(e.Manage && access.ViewingAs)).ToList();

    /// <summary>
    ///     "Metz : Ceph": the Ceph page of each datacenter where Ceph is installed (Ceph is a subsection of the datacenter page, not
    ///     a menu page). The list comes from the API, which only gives the datacenters read in full.
    /// </summary>
    public static IReadOnlyList<PaletteEntry> Ceph(IEnumerable<CephDatacenterDto> presence) =>
        presence.Where(p => p.Installed)
            .OrderBy(p => p.Datacenter.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(p => new PaletteEntry(string.Format(CultureInfo.CurrentCulture, Messages.Palette_CephOf, p.Datacenter.Name), AppLinks.Ceph(p.Datacenter.Id),
                "bi-diagram-3", Messages.Palette_Ceph, Messages.Palette_Ceph_Hint, UserRoles.ReadInventory))
            .ToList();

    /// <summary>
    ///     Docker containers (last reading of each host, scope filtered by the API): searched by name, stack or image, they lead to their
    ///     stack, or to their host when outside a stack.
    /// </summary>
    public static IReadOnlyList<PaletteEntry> Containers(IEnumerable<DockerSearchItemDto> containers) =>
        containers.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(c => new PaletteEntry(c.Name,
                c.Stack is { } stack ? DockerRules.StackUrl(c.DatacenterId, c.VmId, stack) : DockerRules.HostUrl(c.DatacenterId, c.VmId), DockerRules.ContainerIcon,
                Messages.Palette_Container, string.Join(" · ", new[] { c.Stack, c.Image, c.VmName, c.DatacenterName }.Where(t => !string.IsNullOrEmpty(t))),
                UserRoles.ReadInventory))
            .ToList();

    /// <summary>"ACME Industrie : fiche client": the page of each active client the person sees (list read from the API, already filtered).</summary>
    public static IReadOnlyList<PaletteEntry> Clients(IEnumerable<ClientChoiceDto> clients) =>
        clients.Where(c => c.Active)
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(c => new PaletteEntry(string.Format(CultureInfo.CurrentCulture, Messages.Clients_Palette_ClientOf, c.Name), AppLinks.Client(c.Code),
                "bi-building", Messages.Clients_Palette_Kind, c.DatacenterName is null ? c.Code : $"{c.Code} · {c.DatacenterName}", UserRoles.UseClients,
                Keywords: c.Keywords))
            .ToList();

    /// <summary>
    ///     "Céline Martin → Delta Santé": the contact of each active client the person sees, which leads to its page; nothing
    ///     for a client without a contact.
    /// </summary>
    /// <remarks>
    ///     The name alone in the label ("Isabelle Moreau → Citadelle Assurances"); job title, phone and address in the hint, in
    ///     full: no more address cut at the 60th character or pill pushed out of the frame.
    /// </remarks>
    public static IReadOnlyList<PaletteEntry> Contacts(IEnumerable<ClientChoiceDto> clients) =>
        clients.Where(c => c.Active && !string.IsNullOrWhiteSpace(c.Contact))
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(c =>
            {
                var (name, rest) = ContactParts(c.Contact!);
                return new PaletteEntry(string.Format(CultureInfo.CurrentCulture, Messages.Palette_ContactOf, name, c.Name),
                    AppLinks.Client(c.Code), "bi-person-lines-fill", Messages.Palette_Kind_Contact, rest.Length == 0 ? c.Code : rest, UserRoles.UseClients);
            })
            .ToList();

    /// <summary>"Isabelle Moreau · DSI · 01 99…": the name (before the first "·", "," or ";") and the rest, as is.</summary>
    private static (string Name, string Details) ContactParts(string contact)
    {
        var text = contact.Trim();
        var cut = text.IndexOfAny(['·', ',', ';', '\n']);
        return cut <= 0 ? (Short(text, 60), "") : (Short(text[..cut].Trim(), 60), text[(cut + 1)..].Trim().TrimStart('·', ',', ';').Trim());
    }

    /// <summary>Client of a VM (same datacenter, VM of its pool): shown next to the VM found; null: none.</summary>
    public static ClientChoiceDto? ClientOf(IEnumerable<ClientChoiceDto> clients, string datacenterId, string? pool) =>
        string.IsNullOrEmpty(pool) ? null
            : clients.FirstOrDefault(c => c.Active && string.Equals(c.DatacenterId, datacenterId, StringComparison.Ordinal) && string.Equals(c.Pool, pool, StringComparison.Ordinal));

    /// <summary>
    ///     Action asked for at the start of the search ("redémarrer compta"): the action and the words that follow (the VM searched for); null without a
    ///     recognized verb as first word or with nothing after it. Case and accents ignored ("eteindre", "Redemarrer").
    /// </summary>
    public static (PowerAction Action, IReadOnlyList<string> Words)? PowerIntent(IReadOnlyList<string> words)
    {
        ArgumentNullException.ThrowIfNull(words);
        if (words.Count < 2)
            return null;
        foreach (var (verb, action) in _PowerVerbs)
        {
            if (CultureInfo.GetCultureInfo("fr-FR").CompareInfo.Compare(words[0], verb, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) == 0)
                return (action, words.Skip(1).ToList());
        }

        return null;
    }

    private static readonly (string Verb, PowerAction Action)[] _PowerVerbs =
    [
        ("démarrer", PowerAction.Start), ("éteindre", PowerAction.Shutdown), ("arrêter", PowerAction.Shutdown), ("redémarrer", PowerAction.Reboot)
    ];

    private static string Short(string text, int max) => text.Length <= max ? text : text[..max].TrimEnd();

    /// <summary>"Aide — Labo": the help of each of the person's areas, opened on its home.</summary>
    public static IReadOnlyList<PaletteEntry> Helps(UiAccess access) =>
        access.Spaces.Select(space => new PaletteEntry(HelpTitle(space), DocsSections.HelpUrl(space), "bi-question-circle", Messages.Palette_Kind_Help,
            HelpHint(space), null)).ToList();

    /// <summary>
    ///     Palette search: each typed word is found in the entry's text, ignoring case and accents
    ///     ("parametres" finds "Paramètres", "eole" finds "Éole"), like the searches of the Settings and Help pages.
    /// </summary>
    /// <remarks>
    ///     A number typed without spaces ("0199004100") also finds the number displayed with them ("01 99 00 41 00"): a word made
    ///     of digits is also searched in the text stripped of its spaces, dots and dashes.
    /// </remarks>
    public static bool Matches(string text, IReadOnlyList<string> words)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(words);
        var compare = CultureInfo.GetCultureInfo("fr-FR").CompareInfo;
        string? compact = null;
        return words.All(w => compare.IndexOf(text, w, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0
                              || (w.Length >= 4 && w.All(c => char.IsAsciiDigit(c) || c == '+')
                                  && (compact ??= new string([.. text.Where(c => c is not (' ' or '.' or '-' or '\u00a0' or '\u202f'))])).Contains(w, StringComparison.Ordinal)));
    }

    /// <summary>The label starts with this word (case and accents ignored): these entries come first.</summary>
    public static bool StartsWith(string label, string word)
    {
        ArgumentNullException.ThrowIfNull(label);
        return CultureInfo.GetCultureInfo("fr-FR").CompareInfo.IsPrefix(label, word, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace);
    }

    /// <summary>
    ///     Rank of an entry in the results: label starting with the first word, then label containing all the words (a
    ///     VM "web-demo1" for "web"), then the rest (a word found only in the kind or the hint, like "Web link").
    /// </summary>
    public static int Rank(string label, IReadOnlyList<string> words)
    {
        ArgumentNullException.ThrowIfNull(words);
        if (words.Count == 0 || StartsWith(label, words[0]))
            return 0;
        return Matches(label, words) ? 1 : 2;
    }

    /// <summary>"G then a letter" shortcuts: page and label, served only if the person sees the page.</summary>
    public static IReadOnlyList<(char Key, string Href, string Label)> GoShortcuts => _GoShortcuts.Value;

    private static readonly PerLanguage<IReadOnlyList<(char Key, string Href, string Label)>> _GoShortcuts = new(() =>
    [
        ('a', "/", Messages.Palette_Dashboard), ('d', "/datacenters", Messages.Noeuds_Palette_Datacenters), ('v', "/inventory", Messages.Palette_Vms),
        ('s', "/health", Messages.Palette_Health), ('t', "/tasks", Messages.Palette_Tasks), ('r', "/reports", Messages.Palette_Reports),
        ('o', "/tools", Messages.Palette_Tools), ('l', "/lab", Messages.Palette_LaboWilco), ('c', "/clients", Messages.Palette_Clients),
        ('h', "/help", Messages.Palette_Shortcut_Help)
    ]);

    /// <summary>Page of a "G then <paramref name="key" />" shortcut if it is permitted (help always is); null otherwise.</summary>
    public static string? GoTarget(char key, IEnumerable<string> allowed)
    {
        ArgumentNullException.ThrowIfNull(allowed);
        var shortcut = GoShortcuts.FirstOrDefault(s => s.Key == char.ToLowerInvariant(key));
        return shortcut.Href is { } href && (href == "/help" || allowed.Contains(href, StringComparer.Ordinal)) ? href : null;
    }

    /// <summary>Name of the help of an area: "Aide — Labo".</summary>
    public static string HelpTitle(string space) => string.Format(CultureInfo.CurrentCulture, Messages.Help_Title, Text.T(space));

    private static string HelpHint(string space) => space switch
    {
        Spaces.Labo => Messages.Palette_Help_Labo_Hint,
        Spaces.Clients => Messages.Clients_Palette_Help_Hint,
        _ => Messages.Palette_Help_Infrastructure_Hint
    };

    private static PaletteEntry Page(string label, string href, string icon, string hint, string roles, bool manage = false) =>
        new(label, href, icon, Messages.Palette_Kind_Page, hint, roles, manage);
}
