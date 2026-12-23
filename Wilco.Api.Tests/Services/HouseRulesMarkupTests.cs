using System.Text.RegularExpressions;
using Wilco.Api.Tests.Entities;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     PO rules (numbers never changed) guarded by reading the sources, so that they no longer have to repeat them.
///     An intended exception goes into a named list with its reason; a "known breach" is waiting for its
///     fix: remove it from the list as soon as it is fixed (a stale entry makes the test fail).
///     Rules not guarded here (rendering, behavior, speed: unreadable in the sources): no. 3 (text never cut), 5 (editing in the
///     tile), 7 (chevron next to the icon), 8 (choice centered above the diagram), 9 (readable graph views), 10 (airy, grouped lists),
///     13 ("⋯" menus never hidden: fixed position, seen at render), 14 (schedule deletable from its list), 16 (alert = button that fixes),
///     17 (calendars by dragging), 19 to 21 (instant pages, refresh, tasks right away), 22 in part (edging, % scale),
///     26 to 28 (maintenance flow).
/// </summary>
[TestFixture]
public sealed partial class HouseRulesMarkupTests
{
    private const string Rules = "règles de test";

    // Short text-only pills (2 to 4 fixed choices, often in a dialog): they always fit on one line.
    private static readonly Dictionary<string, string> TextPills = new(StringComparer.Ordinal)
    {
        ["Pages/Clients/ClientsRegistry.razor|ci-pills"] = "Clients / Partenaires, puis source de l'import : deux ou trois choix",
        ["Pages/Datacenters/PbsEncryptionPicker.razor|pep-pills"] = "chiffrement d'un PBS : trois choix courts, dans une fenêtre",
        ["Pages/Integrations/ConnectorExplorer.razor|nav"] = "trois vues fixes du connecteur",
        ["Pages/Isos/IsoPage.razor|iso-tabs"] = "ISO / Modèles : deux choix",
        ["Pages/Rights/ObjectsTab.razor|obj-views"] = "Groupes d'objets / Tous les objets : deux choix",
        ["Pages/Reports/WallEditor.razor|wc-tabs"] = "pages d'un mur : six au plus, la rangée défile au lieu de passer à la ligne",
        ["Pages/Labo/AccueilLabo.razor|labo-pills"] = "Tout / À moi / Partagées",
        ["Pages/Labo/LaboAll.razor|dc-tabs"] = "filtre par état : quelques états, ceux à zéro cachés",
        ["Pages/Settings/MailTemplateDialog.razor|mt-modes"] = "façon d'écrire le modèle, dans une fenêtre",
        ["Pages/Settings/ReportMailPage.razor|rm-pills"] = "parties du mail : choix fixes et courts",
        ["Pages/Tools/ActionPlannerPage.razor|ap-seg"] = "Liste / Agenda",
        ["Pages/Vms/CloudInitDialog.razor|ci-modes"] = "fichier cloud-init, dans une fenêtre",
        ["Pages/Vms/NewStackForm.razor|nv-kinds"] = "source du compose.yaml, dans un formulaire",
        ["Pages/Vms/NewVmDialog.razor|nv-kinds"] = "que créer, source du LXC : dans une fenêtre",
        ["Shared/Components/Admin/AjouterProdDialog.razor|dashboard-tabs"] = "Docker / LXC, dans une fenêtre",
        ["Shared/Components/Layout/Sidebar.razor|space-switcher"] = "trois espaces dans la barre latérale (repliée : icônes seules)",
    };

    // Known breaches: real tab bars (number of datacenters, nodes, datastores, or 4 tabs and more)
    // without data-tab-fit, to be wired like Tasks (data-fit-item, tab-fit-label, <TabFitMore>).
    private static readonly HashSet<string> TabBarKnownBreaches = new(StringComparer.Ordinal)
    {
        "Pages/Docker/DockerPage.razor|dc-tabs",
    };

    // Intended inner scrolling (dialogs, panels laid over the page).
    private static readonly Dictionary<string, string> InnerScrolls = new(StringComparer.Ordinal)
    {
        ["Pages/Datacenters/FleecingPicker.razor.css|.fp-list"] = "fenêtre du job de sauvegarde",
        ["Pages/Datacenters/NodeGuestsPickDialog.razor.css|.ngp-list"] = "fenêtre de choix des VM",
        ["Pages/Health/HealthFixReclaim.razor.css|.rc-list"] = "fenêtre « Régler » de la Santé",
        ["Pages/Pbs/PbsPruneList.razor.css|.ppl-rows"] = "fenêtre « Purger »",
        ["Pages/Tools/CpuBulkDialog.razor.css|.cpub-list"] = "fenêtre du CPU en masse",
        ["Pages/Rights/ObjectSearch.razor.css|.os-list.bounded"] = "sélecteur d'objets de la fenêtre d'un groupe",
        ["wwwroot/css/proxmox.css|.palette-list"] = "palette de commandes, par-dessus la page",
        ["wwwroot/css/proxmox.css|.task-tray-list"] = "panneau des tâches de l'en-tête, par-dessus la page",
    };

    // Stretched grid (repeat(auto-fill|auto-fit, minmax(…, 1fr))) = forbidden for cards (.tile-grid 22rem or
    // .tile-grid-s 16rem, never stretched). Allowed, named with its reason in one word: form, choice (squares / pills to check),
    // columns (layout), curves, counters, buttons, steps. Key "sheet|selector".
    private static readonly Dictionary<string, string> StretchedGridsKept = new(StringComparer.Ordinal)
    {
        ["Components/FirstLaunchPage.razor.css|.fl-choices"] = "choix",
        ["Pages/Clients/ClientCompose.razor.css|.cc-params"] = "formulaire",
        ["Pages/Clients/ClientCompose.razor.css|.cc-qs"] = "choix",
        ["Components/FirstLaunchPage.razor.css|.fl-choices-s"] = "choix",
        ["Pages/Account/AccountPage.razor.css|.account-functions"] = "choix",
        ["Pages/Ceph/CephPage.razor.css|.ceph-perf"] = "courbes",
        ["Pages/Ceph/CephPoolCreateDialog.razor.css|.cpc-advanced"] = "formulaire",
        ["Pages/Clients/ClientDeploy.razor.css|.deploy-vms"] = "choix",
        ["Pages/Clients/ClientParameterForm.razor.css|.choice-tiles"] = "choix",
        ["Pages/Datacenters/DatacenterCard.razor.css|.dcs-nodes"] = "colonnes",
        ["Pages/Datacenters/DatacenterHosts.razor.css|.dch-grid"] = "nœuds, pleine largeur, 4 max",
        ["Pages/Datacenters/BackupJobDialog.razor.css|.bjd-grid"] = "formulaire",
        ["Pages/Datacenters/DatacenterHa.razor.css|.dha-cols"] = "colonnes",
        ["Pages/Datacenters/DatacenterIdentities.razor.css|.idb-stats"] = "compteurs",
        // Clusters over the full width: the PO's request prevails over the stretched grid for this page.
        ["Pages/Datacenters/DatacentersPage.razor.css|.dcs-grid"] = "largeur",
        ["Pages/Datacenters/DatacenterOverview.razor.css|.dco-top-lists"] = "colonnes",
        ["Pages/Datacenters/HaRuleDialog.razor.css|.hrd-nodes"] = "choix",
        ["Pages/Datacenters/NodeJoinDialog.razor.css|.nwz ::deep .nw-fields"] = "formulaire",
        ["Pages/Labo/LaboNewDialog.razor.css|::deep div.pick-squares.vmx-squares.lnd-squares"] = "choix",
        ["Pages/Labo/LaboTemplates.razor.css|.lt-pair"] = "colonnes",
        ["Pages/Reports/LoadCapacityTop.razor.css|.lct ::deep .lct-dg"] = "courbes",
        ["Pages/Reports/LoadReport.razor.css|.lr ::deep .lr-facts"] = "compteurs",
        ["Pages/Rights/LinkedGroupsTab.razor.css|.lg-layout"] = "colonnes",
        ["Pages/Settings/SignInProviderDialog.razor.css|.spd-kinds"] = "choix",
        ["Pages/Tasks/OperationPage.razor.css|.opn-facts"] = "compteurs",
        ["Pages/Tools/CpuBulkDialog.razor.css|.cpub-grid"] = "formulaire",
        ["Pages/Tools/CpuBulkDialog.razor.css|.cpub-rounds"] = "choix",
        ["Pages/Vms/CloudInitDialog.razor.css|.ci-pair"] = "formulaire",
        ["Pages/Vms/GuestHaDialog.razor.css|.ha-squares"] = "choix",
        ["Pages/Vms/GuestHaDialog.razor.css|.ha-squares-wide"] = "choix",
        ["Pages/Vms/NewVmDialog.razor.css|.ci-pair"] = "formulaire",
        ["Shared/Components/Proxmox/BulkJobProgress.razor.css|.bj-counters"] = "compteurs",
        ["Shared/Components/Proxmox/NodeMaintenanceWizard.razor.css|.cu-nodes"] = "assistant",
        ["Shared/Components/Proxmox/NodeMaintenanceWizard.razor.css|.cu-zone-block .cu-nodes"] = "assistant",
        ["Shared/Components/Proxmox/PickSquares.razor.css|.pick-squares"] = "choix",
        ["Shared/Components/Walls/WallView.razor.css|.wall-dcs"] = "mur",
        ["wwwroot/css/proxmox.css|.stats-row"] = "compteurs",
        ["wwwroot/css/proxmox.css|.form-grid"] = "formulaire",
        ["wwwroot/css/proxmox.css|.radio-cards"] = "choix",
        ["wwwroot/css/proxmox.css|.sparkline-grid"] = "courbes",
        ["wwwroot/css/proxmox.css|.token-ids"] = "guide",
        ["wwwroot/css/proxmox.css|.rights-form"] = "formulaire",
        ["wwwroot/css/proxmox.css|.grid-2"] = "colonnes",
        ["wwwroot/css/proxmox.css|.role-functions"] = "choix",
        ["wwwroot/css/proxmox.css|.dash-trends"] = "courbes",
        ["wwwroot/css/proxmox.css|.client-params"] = "formulaire",
        ["wwwroot/css/proxmox.css|.ct-columns"] = "colonnes",
        ["wwwroot/css/proxmox.css|.cn-grid"] = "colonnes",
        ["wwwroot/css/proxmox.css|.cs-actions"] = "boutons",
        ["wwwroot/css/proxmox.css|.mig-context"] = "faits",
        ["wwwroot/css/proxmox.css|div.pick-squares.vmx-squares"] = "choix",
        ["wwwroot/css/proxmox.css|div.pick-squares.vmx-squares-small"] = "choix",
        ["wwwroot/css/proxmox.css|.mig-storage-cols"] = "colonnes",
        ["wwwroot/css/proxmox.css|div.pick-squares.nv-sources"] = "choix",
    };

    // CARD grids still stretched, per style sheet, "to convert" into .tile-grid / .tile-grid-s. The number can
    // only go down.
    private static readonly Dictionary<string, int> StretchedGridsToConvert = new(StringComparer.Ordinal)
    {
        ["Pages/Datacenters/DatacenterCluster.razor.css"] = 1,
        ["Pages/Datacenters/NodeDiskTiles.razor.css"] = 1,
        ["Pages/Health/HealthPage.razor.css"] = 1,
        ["Pages/Labo/LaboSettingsPage.razor.css"] = 1,
        ["Pages/Labo/LaboTemplates.razor.css"] = 1,
        ["Pages/Reports/AvailabilityReport.razor.css"] = 1,
        ["Pages/Reports/BackupsReport.razor.css"] = 1,
        ["Pages/Reports/LoadCapacityTop.razor.css"] = 2,
        ["Pages/Reports/NetworkSummary.razor.css"] = 1,
        ["Pages/Reports/PraDatacenter.razor.css"] = 1,
        ["Pages/Reports/ServicesReport.razor.css"] = 3,
        ["Pages/Reports/UpdatesReport.razor.css"] = 1,
    };

    // Tables that are not lists (choice in a dialog, guide, legend, widget), or an extract whose whole list
    // has its CSV elsewhere.
    private static readonly Dictionary<string, string> NotLists = new(StringComparer.Ordinal)
    {
        ["Pages/Clients/ClientEnvironmentBlock.razor"] = "3 VLAN et les machines d'un client, lus d'un coup d'œil dans l'onglet Réseau de sa fiche",
        ["Pages/Tools/RamReclaimPanel.razor"] = "VM à cocher et résultat par nœud de « Libérer la RAM », en fenêtre ou en page : un choix, pas une liste à exporter",
        ["Pages/Tools/FirewallProfileEditorDialog.razor"] = "tableaux de saisie de l'éditeur d'un profil de pare-feu (règles, variables)",
        ["Pages/Datacenters/CorosyncLinkDialog.razor"] = "saisie des nouvelles adresses d'un lien corosync et étapes du job",
        ["Pages/Datacenters/CorosyncLinksCard.razor"] = "adresses des liens corosync par nœud : quelques nœuds, lues sur la carte",
        ["Pages/Datacenters/FleecingPicker.razor"] = "choix du stockage de fleecing dans la fenêtre du job",
        ["Pages/Integrations/ProbeMigrationDialog.razor"] = "fenêtre de migration des sondes",
        ["Pages/Reports/LoadCapacitySectionsReference.razor"] = "légende de référence des sections",
        ["Pages/Reports/NetworkServicesBlock.razor"] = "extrait (VM à traiter d'abord) : la liste entière et son CSV sont dans Rapports › Services",
        ["Pages/Settings/NotificationRulesCard.razor"] = "grille de réglages (une case par événement et canal)",
        ["Pages/Vms/GuestOperationsDialog.razor"] = "dernières opérations en fenêtre : « Tout voir » ouvre Tâches, qui a son CSV",
        ["Shared/Components/Guests/GuestPicker.razor"] = "choix des VM d'un formulaire",
        ["Shared/Components/Widgets/LaboTeamsWidget.razor"] = "widget du tableau de bord",
        ["Shared/Components/Widgets/RoiWidget.razor"] = "widget du tableau de bord",
        ["Shared/Components/Widgets/SummaryGaugesWidget.razor"] = "widget du tableau de bord (cinq chiffres fixes)",
        ["Shared/Components/Widgets/TopUsersWidget.razor"] = "widget du tableau de bord",
    };

    // Known breaches: old name alone "Profil CPU", per file. Help frozen for docs/.
    private static readonly Dictionary<string, int> OldCpuProfileNameKnown = new(StringComparer.Ordinal)
    {
        ["docs/sante.md"] = 2,
    };

    // Old French addresses kept as plain permanent redirects to the English address.
    // Wilco.Web: /signin/with/, /signin/pending, /signin/callback; the old ones redirected, the old callback served for one version.
    private static readonly Dictionary<string, string> FrenchAddressAllowed = new(StringComparer.Ordinal)
    {
        ["Wilco.Portail/EcransPortail.cs"] = "redirections permanentes /connexion → /signin, /deconnexion → /signout",
        ["Wilco.Web/Services/Auth/SsoAuthentication.cs"] = "redirections permanentes /connexion/avec/ → /signin/with/, /connexion/en-attente → /signin/pending",
    };

    [Test]
    public void TabBars_WhenScanned_ShouldFitOnOneLineWithTabFit()
    {
        var faults = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in WebFiles(".razor"))
        {
            foreach (Match tag in BarTag().Matches(Razor(file)))
            {
                var classes = ClassAttribute().Match(tag.Value) is { Success: true } c
                    ? c.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(t => !t.StartsWith('@')).ToArray()
                    : [];
                var bar = tag.Value.Contains("role=\"tablist\"", StringComparison.Ordinal)
                          || classes.Any(t => TabsClass().IsMatch(t) && t != "detail-tabs");
                if (!bar || tag.Value.Contains("data-tab-fit", StringComparison.Ordinal))
                    continue;
                var key = $"{WebRelative(file)}|{classes.FirstOrDefault() ?? "?"}";
                seen.Add(key);
                if (!TextPills.ContainsKey(key) && !TabBarKnownBreaches.Contains(key))
                    faults.Add(key);
            }
        }

        Assert.Multiple(() =>
        {
            Assert.That(faults, Is.Empty, $"{Rules} : une barre d'onglets ne passe jamais à la ligne : data-tab-fit, data-fit-item, "
                                          + "tab-fit-label et <TabFitMore> (comme Tâches) ; courte pastille de texte seul : TextPills, avec sa raison\n"
                                          + string.Join("\n", faults));
            Assert.That(TextPills.Keys.Concat(TabBarKnownBreaches).Where(k => !seen.Contains(k)), Is.Empty,
                "barre d'onglets : entrée périmée (barre corrigée ou partie) : la retirer de TextPills ou de TabBarKnownBreaches");
            // The common contract remains guarded by its test.
            Assert.That(nameof(DetailTabsMarkupTests.DetailTabs_WhenTabsOverflow_ShouldOfferAnIconOnlyMenuButtonForTheTabsThatDoNotFit), Is.Not.Empty);
        });
    }

    [Test]
    public void Lists_WhenScanned_ShouldNeverScrollInsideThePage()
    {
        var inventory = CssRules(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Vms", "VmInventory.razor.css")).ToList();
        var frame = inventory.Where(r => r.Selector == ".inventory-page .inv-list ::deep .table-container").Select(r => r.Body).ToList();
        var inventoryScrolls = inventory.Where(r => r.Selector.Contains(".inv-list", StringComparison.Ordinal) && VerticalScroll().IsMatch(r.Body))
            .Select(r => r.Selector).ToList();

        var faults = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in WebFiles(".css"))
        {
            foreach (var (selector, body) in CssRules(file))
            {
                if (!VerticalScroll().IsMatch(body) || !body.Contains("max-height", StringComparison.Ordinal) || !ListSelector().IsMatch(selector))
                    continue;
                var key = $"{WebRelative(file)}|{selector}";
                seen.Add(key);
                if (!InnerScrolls.ContainsKey(key))
                    faults.Add(key);
            }
        }

        Assert.Multiple(() =>
        {
            Assert.That(frame, Has.Some.Contains("max-height: none").And.Some.Contains("overflow: clip"),
                $"{Rules} : le cadre de la liste de l'Inventaire ne défile pas à part (max-height: none, overflow: clip)");
            Assert.That(inventoryScrolls, Is.Empty, "aucun défilement vertical dans la liste de l'Inventaire, seule la page défile");
            Assert.That(faults, Is.Empty, "une liste ne défile pas dans la page (max-height + overflow auto) ; fenêtre ou panneau "
                                          + "par-dessus la page : InnerScrolls, avec sa raison\n" + string.Join("\n", faults));
            Assert.That(InnerScrolls.Keys.Where(k => !seen.Contains(k)), Is.Empty,
                "défilement intérieur : entrée périmée : la retirer de InnerScrolls");
        });
    }

    [Test]
    public void CardGrids_WhenScanned_ShouldUseTileGridAndNeverStretch()
    {
        var kept = new HashSet<string>();
        var toConvert = new List<(string File, int Count)>();
        foreach (var file in WebFiles(".css"))
        {
            var name = WebRelative(file);
            var rest = 0;
            foreach (var (selector, body) in CssRules(file).Where(r => StretchedGrid().IsMatch(r.Body)))
            {
                if (StretchedGridsKept.ContainsKey($"{name}|{selector}"))
                    kept.Add($"{name}|{selector}");
                else
                    rest += StretchedGrid().Count(body);
            }

            if (rest > 0)
                toConvert.Add((name, rest));
        }

        var faults = toConvert.Where(x => x.Count > StretchedGridsToConvert.GetValueOrDefault(x.File)).Select(x => $"{x.File} : {x.Count}").ToList();
        var lowered = StretchedGridsToConvert.Where(e => toConvert.FirstOrDefault(x => x.File == e.Key).Count < e.Value).Select(e => e.Key).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(faults, Is.Empty, $"{Rules} : grille de cartes en .tile-grid (22rem) ou .tile-grid-s (16rem), même taille, "
                                          + "jamais étirée (pas de repeat(auto-fill, minmax(…, 1fr))) ; formulaire, choix ou colonnes : StretchedGridsKept, "
                                          + "avec son motif en un mot ; grille étirée en trop :\n" + string.Join("\n", faults));
            Assert.That(StretchedGridsKept.Keys.Where(k => !kept.Contains(k)), Is.Empty,
                "grille de cartes : entrée périmée (grille convertie ou partie) : la retirer de StretchedGridsKept");
            Assert.That(lowered, Is.Empty, "grilles converties : baisser le nombre dans StretchedGridsToConvert pour\n" + string.Join("\n", lowered));
        });
    }

    [Test]
    public void Lists_WhenScanned_ShouldOfferACsvExport()
    {
        var components = WebFiles(".razor").ToDictionary(f => f, Razor, StringComparer.Ordinal);
        bool Exports(string file) => CsvMarker().IsMatch(components[file])
                                     || CsvMarker().IsMatch(ComponentCode(file));

        var faults = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (file, code) in components)
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (name == "SortableTable" || !TableTag().IsMatch(code) || Exports(file))
                continue;
            var parents = components.Where(c => c.Key != file && Regex.IsMatch(c.Value, $@"<{name}[\s/>]")).Select(c => c.Key);
            if (parents.Any(Exports))
                continue;
            var key = WebRelative(file);
            seen.Add(key);
            if (!NotLists.ContainsKey(key))
                faults.Add(key);
        }

        Assert.Multiple(() =>
        {
            Assert.That(faults, Is.Empty, $"{Rules} : toute liste a son export CSV (CsvExportButton, ou ExportFileName de "
                                          + "SortableTable), dans le composant ou son parent ; pas une liste : NotLists, avec sa raison\n"
                                          + string.Join("\n", faults));
            Assert.That(NotLists.Keys.Where(k => !seen.Contains(k)), Is.Empty, "export CSV : entrée périmée : la retirer de NotLists");
        });
    }

    [Test]
    public void EmptyStates_WhenThePageServesLimitedAccounts_ShouldNameThePerimeterInsteadOfNothingConfigured()
    {
        // Reverse proxy and Web links also serve a limited account; their empty page said "Reserved for…" or
        // "No datacenter or PBS server configured.", wrong for such an account: it refers to its scope (Permissions page).
        var pages = new[] { Path.Combine("ReverseProxy", "ReverseProxyPage.razor"), Path.Combine("Links", "WebLinksPage.razor") };
        var faults = pages.Where(p => !Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", p)).Contains("(page Droits)", StringComparison.Ordinal)
                                      || Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", p)).Contains("Réservé à qui voit toute l'infrastructure", StringComparison.Ordinal)).ToList();

        Assert.That(faults, Is.Empty, "page vide d'un compte limité : son périmètre dit (page Droits)");
    }

    [Test]
    public void LinksAndClients_WhenOpened_ShouldKeepTheirCsvButton()
    {
        var links = Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Links", "WebLinksPage.razor"));
        var clients = Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Clients", "AccueilClients.razor"));

        Assert.Multiple(() =>
        {
            Assert.That(links, Does.Contain("<CsvExportButton"), $"{Rules} : Liens web a son CSV");
            Assert.That(clients, Does.Match(@"<span class=""cb-tools""[^>]*\bdata-rf-keep\b"),
                "le CSV des Clients reste dans la barre, jamais sous « Filtres ▾ » quand elle a la place");
        });
    }

    [Test]
    public void DatacenterForm_WhenEditing_ShouldPutConnectionFirstAndRamThresholdsLastFolded()
    {
        // "Connection: URL, token, TLS certificate, protection" first and open; RAM thresholds all at the bottom, closed by default.
        var form = Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Infrastructure", "DatacenterFormDialog.razor"));
        var connection = form.IndexOf("Connexion : URL, jeton, certificat TLS, protection", StringComparison.Ordinal);
        var more = form.IndexOf("Sauvegarde par défaut, description", StringComparison.Ordinal);
        var ram = form.IndexOf("class=\"full-width dc-ram\"", StringComparison.Ordinal);

        Assert.Multiple(() =>
        {
            Assert.That(connection, Is.GreaterThan(0).And.LessThan(more), "connexion avant le reste");
            Assert.That(ram, Is.GreaterThan(more), "seuils de RAM après la sauvegarde par défaut et la description");
            Assert.That(form, Does.Contain("@if (IsEditPve && _RamOpen)"), "seuils de RAM repliés derrière leur en-tête");
            Assert.That(form, Does.Contain("_ConnectionOpen = true;").And.Contain("_RamOpen = false;"), "connexion ouverte, seuils fermés à l'ouverture");
        });
    }

    [Test]
    public void LogsAndBackupAgenda_WhenOpened_ShouldHaveTheirCsvButton()
    {
        var logs = Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Logs", "LogsPage.razor"));
        var planner = Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Tools", "BackupPlannerPage.razor"));
        var agenda = Regex.Match(planner, @"<PlanningAgenda\b.*?</PlanningAgenda>", RegexOptions.Singleline).Value;
        var toolbar = Regex.Match(logs, @"<div class=""lg-toolbar""[^>]*>.*?\n    </div>", RegexOptions.Singleline).Value;

        Assert.Multiple(() =>
        {
            Assert.That(toolbar, Does.Contain("<CsvExportButton"),
                $"{Rules} : Journaux a son CSV (icône seule) dans sa barre d'outils, pas d'entrée dans NotLists");
            Assert.That(agenda, Does.Contain("<CsvExportButton").And.Contain("BuildAgendaCsv"),
                "l'Agenda des sauvegardes a son CSV (passages de la période affichée) dans son en-tête");
            Assert.That(NotLists.Keys.Where(k => k.Contains("LogsPage", StringComparison.Ordinal) || k.Contains("BackupPlannerPage", StringComparison.Ordinal) || k.Contains("PlanningAgenda", StringComparison.Ordinal)), Is.Empty,
                "Journaux et l'Agenda des sauvegardes sont des listes : aucune entrée dans NotLists");
        });
    }

    [Test]
    public void IsoPbsDatacentersAndAdministration_WhenOpened_ShouldKeepTheirCsvAndStableTabs()
    {
        var iso = Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Isos", "IsoPage.razor"));
        var pbs = Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Pbs", "PbsList.razor"));
        var datacenters = Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Datacenters", "DatacentersPage.razor"));
        var admin = Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Shared", "Components", "Layout", "AdministrationLayout.razor"));

        Assert.Multiple(() =>
        {
            Assert.That(iso, Does.Contain("<CsvExportButton"), $"{Rules} : ISO et images a son CSV");
            Assert.That(pbs, Does.Contain("<CsvExportButton"), "la liste des serveurs PBS a son CSV");
            Assert.That(datacenters, Does.Contain("<CsvExportButton"), "la liste des Datacenters a son CSV");
            Assert.That(admin, Does.Contain("data-tab-fit-stable"), "les onglets d'Administration sont les mêmes sur toutes les pages (jamais l'onglet ouvert promu)");
        });
    }

    [Test]
    public void ExistingGuards_WhenScanned_ShouldStillBeThere()
    {
        // no. 6, 12, 18, 23: already guarded elsewhere; removing them makes this test fail (or the compilation, through nameof).
        var planner = Source("Wilco.Api.Tests", "Entities", "MaintenancePlannerTests.cs");
        var oneWindow = Source("Wilco.Api.Tests", "Services", "OneWindowPerActionTests.cs");
        var colors = Source("Wilco.Api.Tests", "Services", "ActionColorsTests.cs");

        Assert.Multiple(() =>
        {
            Assert.That(nameof(RightButtonsMarkupTests.PowerButtons_Row_ShouldRenderTwoGroupsOfThreeWithAWiderGapBetween), Is.Not.Empty,
                $"{Rules} : boutons de la fiche VM en deux groupes de trois");
            Assert.That(Occurrences(planner, "PresetSelected_WhenTheWizardUnchecksHaMaintenance_ShouldKeepEachPresetAloneSelected"), Is.GreaterThanOrEqualTo(2),
                "le préréglage choisi reste allumé (MaintenancePlannerTests, déclaré et appelé)");
            Assert.That(nameof(MaintenancePlannerTests), Is.Not.Empty);
            Assert.That(nameof(OneWindowPerActionTests.AllRules), Is.Not.Empty);
            Assert.That(Occurrences(oneWindow, "Dialogs_ShouldNeverOpenAConfirmationOverThemselves"), Is.GreaterThanOrEqualTo(2),
                "une seule fenêtre par action (OneWindowPerActionTests)");
            Assert.That(Occurrences(colors, "AllStylesheets_WhenScanned_ShouldHoldNoLiteralColorOutsideTheme"), Is.GreaterThanOrEqualTo(2),
                "aucune couleur hors de theme.css (ActionColorsTests)");
            Assert.That(nameof(ActionColorsTests.AllRules), Is.Not.Empty, "couleurs d'action ActionTones (ActionColorsTests)");
        });
    }

    [Test]
    public void DatacenterBar_WhenInventoryFailuresAndServicesAreOpened_ShouldShareOneTabBarNextToTheTitle()
    {
        var web = Path.Combine(RepositoryRoot(), "Wilco.Web");
        var bar = Razor(Path.Combine(web, "Shared", "Components", "DatacenterTabs.razor"));
        var inventory = Razor(Path.Combine(web, "Pages", "Vms", "VmInventory.razor"));
        var failures = Razor(Path.Combine(web, "Pages", "Reports", "VulnerabilitiesReport.razor"));
        var services = Razor(Path.Combine(web, "Pages", "Reports", "ServicesReport.razor"));
        var reports = Razor(Path.Combine(web, "Pages", "Reports", "ReportsPage.razor"));
        var header = reports[reports.IndexOf("class=\"reports-head\"", StringComparison.Ordinal)..];

        Assert.Multiple(() =>
        {
            Assert.That(bar, Does.Contain("class=\"dc-tabs dc-tabs-head\"").And.Contain("data-tab-fit").And.Contain("data-fit-item").And.Contain("tab-fit-label")
                .And.Contain("dc-tab-swatch").And.Contain("dc-tab-count").And.Contain("<TabFitMore"), "la barre de l'Inventaire, repliée par tab-fit");
            foreach (var (name, page) in new[] { ("Inventaire", inventory), ("Failles", failures), ("Services", services) })
            {
                Assert.That(page, Does.Contain("<DatacenterTabs").And.Not.Contain("<DatacenterPills").And.Not.Contain("class=\"dc-tabs"), $"{name} : la barre partagée, sans copie");
            }

            Assert.That(failures + services, Does.Contain("ReportsPage.TitleActions"), "Failles et Services : la barre dans l'en-tête, à côté du titre");
            Assert.That(header.IndexOf("<h1", StringComparison.Ordinal), Is.LessThan(header.IndexOf("SectionName=\"@TitleActions\"", StringComparison.Ordinal)), "après le titre");
            Assert.That(header.IndexOf("SectionName=\"@TitleActions\"", StringComparison.Ordinal), Is.LessThan(header.IndexOf("reports-spacer", StringComparison.Ordinal)), "avant les boutons de droite");
        });
    }

    [Test]
    public void InstalledReport_WhenOpened_ShouldListEverythingWithKpisFiltersAndPurpose()
    {
        var markup = Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Reports", "InstalledReport.razor"));
        var filters = Regex.Matches(markup, @"<MultiSelect\b[^>]*>").Select(m => m.Value).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(markup, Does.Not.Contain("SearchPrompt"), $"{Rules} : jamais de page vide qui attend une recherche");
            Assert.That(markup, Does.Contain("Tous les logiciels installés sur vos VM"), "une ligne qui dit à quoi sert la page");
            Assert.That(markup, Does.Contain("_Result.Packages").And.Contain("rows.Take(_Shown)"), "la liste de tout, d'office");
            Assert.That(Regex.Count(markup, "<StatCard\\b"), Is.EqualTo(4), "chiffres clés : logiciels, VM lues, à mettre à jour, avec faille");
            Assert.That(markup, Does.Contain("class=\"ir-tiles"), "une seule rangée (.ir-tiles)");
            Assert.That(filters, Has.Count.EqualTo(3).And.All.Contains("Icon=\"bi-"), "Datacenter, Système, État, chacun son icône");
            Assert.That(markup, Does.Contain("<CsvExportButton"), "chaque liste a son export CSV");
        });
    }

    [Test]
    public void PickLists_WhenScanned_ShouldNeverUseANativeSelect()
    {
        // Only exception: the first launch, a static page (posted form, without a Blazor circuit) from before any sign-in.
        var found = new[] { "Wilco.Web", "Wilco.Portail" }
            .SelectMany(p => Files(p, ".razor"))
            .Where(f => NativeSelect().IsMatch(Razor(f)))
            .Select(f => Path.GetRelativePath(RepositoryRoot(), f).Replace('\\', '/'))
            .Where(f => f != "Wilco.Web/Components/FirstLaunchPage.razor")
            .ToList();

        Assert.That(found, Is.Empty, $"{Rules} : liste de choix en SingleSelect / MultiSelect, jamais de <select> natif\n"
                                     + string.Join("\n", found));
    }

    // Texts that were cut off with "…" or at N lines; they wrap, in full. Key "sheet|selector".
    private static readonly string[] NeverCutRules =
    [
        "Pages/Infrastructure/EndpointCard.razor.css|.infra-card-description",
        "Pages/Labo/LaboNewDialog.razor.css|.lnd-squares .pick-square-name",
        "Pages/Reports/ReportsPage.razor.css|.rpt-sub",
        "Shared/Components/Planning/PlanningAgenda.razor.css|.pa-pastille",
        "Shared/Components/Planning/PlanningAgenda.razor.css|.pa-bgline",
        "wwwroot/css/proxmox.css|.task-tray-title",
        "Pages/Datacenters/BackupGuestPicker.razor.css|.bjd-vm-name",
        "Shared/Components/Widgets/OngoingWidget.razor.css|.ongoing-name",
        "Shared/Components/VulnerabilityDetail.razor.css|.fd-short-sum",
        "Shared/Components/VulnerabilityTableDialog.razor.css|.vt-sum",
        "wwwroot/css/proxmox.css|.dcc-node-name",
        "Pages/Reports/WallEditor.razor.css|.wc-mod-title",
        "Shared/Components/Walls/WallView.razor.css|.wall-bar-name",
    ];

    [Test]
    public void CutTexts_WhenScanned_ShouldWrapNeverEllipsisNorClamp()
    {
        var problems = new List<string>();
        foreach (var key in NeverCutRules)
        {
            var bar = key.IndexOf('|', StringComparison.Ordinal);
            var (sheet, selector) = (key[..bar], key[(bar + 1)..]);
            var bodies = CssRules(Path.Combine(RepositoryRoot(), "Wilco.Web", sheet))
                .Where(r => r.Selector.Replace("::deep ", "", StringComparison.Ordinal).Split(',').Select(x => x.Trim()).Contains(selector))
                .Select(r => r.Body)
                .ToList();
            if (bodies.Count == 0)
            {
                problems.Add($"{key} : règle introuvable");
            }

            problems.AddRange(bodies
                .Where(b => b.Contains("text-overflow", StringComparison.Ordinal) || b.Contains("line-clamp", StringComparison.Ordinal) || b.Contains("white-space: nowrap", StringComparison.Ordinal))
                .Select(_ => $"{key} : coupé par « … », par un nombre de lignes ou sans retour à la ligne"));
        }

        Assert.That(problems, Is.Empty, $"{Rules} : aucun texte coupé\n" + string.Join("\n", problems));
    }

    [Test]
    public void FilterToggles_WhenScanned_ShouldBeIconButtonsNeverCheckboxes()
    {
        // "Failures only", "Hide sign-ins", "Service tasks", "Report reads" are buttons with their
        // small icon that light up (aria-pressed), never a checkbox.
        var problems = new List<string>();
        foreach (var file in WebFiles(".razor"))
        {
            var markup = Razor(file);
            for (var from = markup.IndexOf("facet-toggle", StringComparison.Ordinal); from >= 0; from = markup.IndexOf("facet-toggle", from + 1, StringComparison.Ordinal))
            {
                var start = markup.LastIndexOf('<', from);
                var name = new string(markup[(start + 1)..].TakeWhile(char.IsLetter).ToArray());
                var end = markup.IndexOf($"</{name}>", from, StringComparison.Ordinal);
                if (start < 0 || end < 0)
                {
                    continue;
                }

                var element = markup[start..end];
                var relative = WebRelative(file);
                if (name != "button" || !element.Contains("aria-pressed", StringComparison.Ordinal) || element.Contains("type=\"checkbox\"", StringComparison.Ordinal))
                {
                    problems.Add($"{relative} : une bascule de filtre doit être un <button aria-pressed>, pas une case");
                }
                else if (!Regex.IsMatch(element, "<i class=\"bi [a-z0-9-]+\""))
                {
                    problems.Add($"{relative} : une bascule de filtre porte sa petite icône");
                }
            }
        }

        Assert.That(problems, Is.Empty, $"filtres en boutons à icône, jamais en case à cocher ({Rules})\n" + string.Join("\n", problems));
    }

    [Test]
    public void SidebarHelp_WhenScanned_ShouldNotShareTheHeaderHelpIcon()
    {
        // The "Help" entry (area index) never reuses the "?" of the header (screen help): it had gone back to
        // "bi-question-circle" after a rollback.
        var sidebar = Regex.Match(Source("Wilco.Web", "Shared", "Components", "Layout", "Sidebar.razor"), @"Href=""@HelpHref\(view, current\)""\s+Icon=""(?<icon>[^""]+)""");
        var header = Regex.Match(Source("Wilco.Web", "Shared", "Components", "Layout", "HelpButton.razor"), @"<i class=""bi (?<icon>[a-z0-9-]+)""");
        Assert.That(sidebar.Success && header.Success, Is.True, "entrée « Aide » de la barre latérale ou bouton « ? » de l'en-tête introuvable");
        Assert.That(sidebar.Groups["icon"].Value, Is.Not.EqualTo(header.Groups["icon"].Value), "l'icône « Aide » de la barre latérale doit différer du « ? » de l'en-tête");
        Assert.That(sidebar.Groups["icon"].Value, Is.EqualTo("bi-book"));
    }

    // Pages where "…" is used in a help sentence (quoted example, list of examples) or placed alone as a waiting or truncation marker: not
    // labels.
    private static readonly Dictionary<string, string> _EllipsisInText = new(StringComparer.Ordinal)
    {
        ["Dashboard.razor"] = "phrase d'aide : « (datacenter visé, période…) »",
        ["JobPage.razor"] = "phrase d'aide : liste d'exemples",
        ["RightsPage.razor"] = "phrase d'aide : exemple de nom de groupe",
        ["NotificationConfigPage.razor"] = "phrase d'aide : « (isolement, mises à jour…) »",
        ["FirstLaunchPage.razor"] = "phrases d'aide : « Se connecter avec … », « (memberOf=…) »",
        ["IntegrationTile.razor"] = "valeur pas encore lue, affichée « … »",
        ["GuestStartupDialog.razor"] = "compteur pas encore lu, affiché « … »",
        ["CephDestroyDialog.razor"] = "liste de VM coupée à trois, suivie de « … »"
    };

    [Test]
    public void Labels_WhenScanned_ShouldHoldNoEllipsisAndNoUnderline()
    {
        var labels = new List<string>();
        foreach (var file in WebFiles(".razor").Concat(WebFiles(".razor.cs")))
        {
            var code = file.EndsWith(".cs", StringComparison.Ordinal) ? CSharpComment().Replace(File.ReadAllText(file), "") : Razor(file);
            labels.AddRange(EllipsisLabel().Matches(code).Select(m => $"{WebRelative(file)} : {m.Value.Trim()}"));
            // Also a "…" in the middle of a T("…") or of a text between tags, except in the pages that speak of it as an example or a marker.
            if (file.EndsWith(".razor", StringComparison.Ordinal) && !_EllipsisInText.ContainsKey(Path.GetFileName(file)))
                labels.AddRange(EllipsisInText().Matches(code).Select(m => $"{WebRelative(file)} : {m.Value.Trim()}"));
        }

        var resx = new[] { "Messages.resx", "Messages.en.resx" }
            .SelectMany(n => ResxValue().Matches(Source("Entities", "Resources", n)).Select(m => (File: n, Name: m.Groups[1].Value, Value: m.Groups[2].Value)))
            .Where(x => EndsWithEllipsis().IsMatch(x.Value))
            .Select(x => $"{x.File} {x.Name} : {x.Value}")
            .ToList();

        var underline = WebFiles(".css").Concat(WebFiles(".razor"))
            .Where(f => Underline().IsMatch(CssComment().Replace(File.ReadAllText(f), "")))
            .Select(WebRelative)
            .ToList();

        Assert.Multiple(() =>
        {
            Assert.That(labels, Is.Empty, $"{Rules} : pas de « … » dans un libellé (bouton, lien, menu, T(\"…\"))\n" + string.Join("\n", labels));
            Assert.That(resx, Is.Empty, "pas de « … » au bout d'un texte de Messages.resx\n"
                                        + string.Join("\n", resx));
            Assert.That(underline, Is.Empty, "jamais de soulignement (text-decoration: underline)\n" + string.Join("\n", underline));
            Assert.That(Regex.Matches(global::Entities.Services.ThemeSoberCss.Rules, @"\.active[^{}]*\{[^}]*border-bottom").Select(m => m.Value), Is.Empty,
                "style sobre, l'entrée ou l'onglet actif est un bloc plein, jamais un trait dessous");
        });
    }

    [Test]
    public void Names_WhenScanned_ShouldNeverKeepTheOldCpuProfileName()
    {
        var root = RepositoryRoot();
        var files = Files("Wilco.Web", ".razor")
            .Concat(Files("Wilco.Web", ".cs"))
            .Concat(Files("Wilco.Api", ".cs"))
            .Concat(Files("Entities", ".cs"))
            .Concat(Files("Entities", ".resx"))
            .Concat(Files("Entities", ".json"))
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "docs"), "*.md", SearchOption.TopDirectoryOnly));
        var counts = files
            .Select(f => (File: Path.GetRelativePath(root, f).Replace('\\', '/'), Text: f.EndsWith(".razor", StringComparison.Ordinal) ? Razor(f)
                : f.EndsWith(".cs", StringComparison.Ordinal) ? CSharpComment().Replace(File.ReadAllText(f), "") : File.ReadAllText(f)))
            .Select(x => (x.File, Count: OldCpuProfileName().Count(x.Text)))
            .Where(x => x.Count > 0)
            .ToList();
        var faults = counts.Where(x => x.Count > OldCpuProfileNameKnown.GetValueOrDefault(x.File)).Select(x => $"{x.File} : {x.Count}").ToList();
        var stale = OldCpuProfileNameKnown.Where(k => k.Value > counts.Where(c => c.File == k.Key).Select(c => c.Count).FirstOrDefault())
            .Select(k => k.Key).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(faults, Is.Empty, $"{Rules} : nom exact et actuel « Profil CPU des hôtes », jamais « Profil CPU » seul\n"
                                          + string.Join("\n", faults));
            Assert.That(stale, Is.Empty, "« Profil CPU » : brèche corrigée : baisser ou retirer son compte dans OldCpuProfileNameKnown");
        });
    }

    [Test]
    public void SignInAddresses_WhenScanned_ShouldBeInEnglish()
    {
        var root = RepositoryRoot();
        var found = Files("Wilco.Web", ".razor").Concat(Files("Wilco.Web", ".cs")).Concat(Files("Wilco.Portail", ".cs")).Concat(Files("Wilco.Portail", ".razor"))
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Where(f => !f.StartsWith("Wilco.Web/Services/ProxmoxApiClient", StringComparison.Ordinal)) // API calls, not browser addresses
            .Where(f => FrenchSignInAddress().IsMatch(ReadSource(Path.Combine(root, f))))
            .ToList();

        Assert.Multiple(() =>
        {
            Assert.That(found.Where(f => !FrenchAddressAllowed.ContainsKey(f)), Is.Empty,
                $"{Rules} : adresses de connexion et de retour en anglais (/signin, /signin-oidc, /signout)\n" + string.Join("\n", found));
            Assert.That(FrenchAddressAllowed.Keys.Where(k => !found.Contains(k)), Is.Empty,
                "adresses en anglais : entrée périmée : la retirer de FrenchAddressAllowed");
        });
    }

    [Test]
    public void VlanInputs_WhenScanned_ShouldShowTheValidatorMessageWhileTyping()
    {
        // Rule: each VLAN field reads as you type, turns red out of bounds and shows the message of the shared validator.
        (string File, string Input, string Validator)[] fields =
        [
            ("Vms/GuestAddNetworkDialog.razor", @"<input[^>]*id=""add-net-vlan""(?:(?!/>).)*/>", "ProxmoxValidator.VlanTag("),
            ("Vms/GuestConfigCard.razor", @"<input(?:(?!/>).)*?@T\(""VLAN de \{0\}""(?:(?!/>).)*/>", "ProxmoxValidator.VlanTagText("),
            ("Sdn/SdnNewVnetDialog.razor", @"<input[^>]*id=""snv-tag""(?:(?!/>).)*/>", "SdnRules.VnetErrors("),
            ("Sdn/SdnObjectDialog.razor", @"<input[^>]*id=""sdo-tag""(?:(?!/>).)*/>", "SdnValidator.Tag("),
            ("Labo/LaboSettingsPage.razor", @"@T\(""Premier VLAN""\)<input(?:(?!/>).)*/>", "LaboValidator.VlanRangeTyped("),
            ("Labo/LaboSettingsPage.razor", @"@T\(""Dernier VLAN""\)<input(?:(?!/>).)*/>", "LaboValidator.VlanRangeTyped("),
            ("Labo/LaboSettingsPage.razor", @"@T\(""VLAN commun""\)<input(?:(?!/>).)*/>", "ProxmoxValidator.VlanTag(")
        ];
        var root = RepositoryRoot();
        var problems = new List<string>();
        foreach (var (file, input, validator) in fields)
        {
            var text = Razor(Path.Combine(root, "Wilco.Web", "Pages", file));
            var tag = Regex.Match(text, input, RegexOptions.Singleline);
            if (!tag.Success)
                problems.Add($"{file} : champ introuvable ({input})");
            else if (!tag.Value.Contains("bind:event=\"oninput\"", StringComparison.Ordinal) && !tag.Value.Contains("@oninput=", StringComparison.Ordinal))
                problems.Add($"{file} : un VLAN doit lire à la frappe ({tag.Value[..Math.Min(60, tag.Value.Length)]})");
            else if (!tag.Value.Contains("is-invalid", StringComparison.Ordinal) && !file.Contains("SdnNewVnet", StringComparison.Ordinal))
                problems.Add($"{file} : champ rouge hors des bornes manquant");
            if (!text.Contains(validator, StringComparison.Ordinal))
                problems.Add($"{file} : le message doit venir du validateur partagé ({validator})");
        }

        Assert.That(problems, Is.Empty, "champs de VLAN lus à la frappe : " + string.Join(" | ", problems));
    }

    [Test]
    public void ClusterOptions_WhenScanned_ShouldBeATabOfTileCardsWithFieldsCheckedWhileTyping()
    {
        // Options tab between Firewall and Backups, seven cards in .tile-grid, read only without a button, and each numeric or
        // formatted field of the dialog read as you type, red out of bounds, message of the shared validator.
        var root = RepositoryRoot();
        var pages = Path.Combine(root, "Wilco.Web", "Pages", "Datacenters");
        var detail = Razor(Path.Combine(pages, "DatacenterDetail.razor"));
        var tab = Razor(Path.Combine(pages, "DatacenterOptions.razor"));
        var dialog = Razor(Path.Combine(pages, "ClusterOptionsDialog.razor"));
        var problems = new List<string>();
        var (firewall, options, backups) = (detail.IndexOf("new SheetTab(TabFirewall", StringComparison.Ordinal), detail.IndexOf("new SheetTab(TabOptions", StringComparison.Ordinal),
            detail.IndexOf("new SheetTab(TabBackups", StringComparison.Ordinal));
        if (!(firewall >= 0 && firewall < options && options < backups))
            problems.Add("onglet Options attendu entre Pare-feu et Sauvegardes");
        if (!tab.Contains("class=\"tile-grid\"", StringComparison.Ordinal))
            problems.Add("cartes hors .tile-grid");
        if (!Regex.IsMatch(tab, @"@if \(CanManage\)\s*\{\s*<button(?:(?!</button>).)*_Dialog!\.ShowAsync", RegexOptions.Singleline) || !tab.Contains("Réservé à DevOps, IT et Proxmox", StringComparison.Ordinal))
            problems.Add("lecture seule : « Modifier » seulement avec le droit, sinon la raison");
        foreach (var (input, validator) in new[]
                 {
                     ("SetLimit(", "LimitError("), ("SetId(\"lower\"", "IdError(\"lower\")"), ("SetId(\"upper\"", "IdError(\"upper\")"),
                     ("SetId(\"workers\"", "IdError(\"workers\")"), ("MacPrefix = Text(e.Value)", "ProxmoxValidator.MacPrefix(_Draft.MacPrefix) is null")
                 })
        {
            var tag = Regex.Match(dialog, @"<input(?:(?!/>).)*" + Regex.Escape(input) + @"(?:(?!/>).)*/>", RegexOptions.Singleline);
            if (!tag.Success || !tag.Value.Contains("@oninput=", StringComparison.Ordinal) || !tag.Value.Contains("is-invalid", StringComparison.Ordinal)
                || !tag.Value.Contains(validator, StringComparison.Ordinal))
                problems.Add($"champ {input} : lu à la frappe, rouge, message du validateur");
        }

        Assert.That(problems, Is.Empty, "onglet Options : " + string.Join(" | ", problems));
    }

    private static int Occurrences(string text, string word) => Regex.Count(text, Regex.Escape(word));

    private static IEnumerable<(string Selector, string Body)> CssRules(string file) =>
        CssRule().Matches(CssComment().Replace(File.ReadAllText(file), ""))
            .Select(m => (string.Join(' ', m.Groups[1].Value.Split((char[]) [' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)), m.Groups[2].Value));

    private static string Razor(string file) => CSharpComment().Replace(RazorComment().Replace(ReadSource(file), ""), "");

    private static IEnumerable<string> WebFiles(string extension) => Files("Wilco.Web", extension);

    private static IEnumerable<string> Files(string project, string extension)
    {
        var dir = Path.Combine(RepositoryRoot(), project);
        var sep = Path.DirectorySeparatorChar;
        return Directory.EnumerateFiles(dir, "*" + extension, SearchOption.AllDirectories)
            .Where(f => f.EndsWith(extension, StringComparison.Ordinal)
                        && !f.Contains($"{sep}bin{sep}", StringComparison.Ordinal)
                        && !f.Contains($"{sep}obj{sep}", StringComparison.Ordinal)
                        && !f.Contains($"{sep}wwwroot{sep}lib{sep}", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);
    }

    private static string WebRelative(string file) => Path.GetRelativePath(Path.Combine(RepositoryRoot(), "Wilco.Web"), file).Replace('\\', '/');

    private static string Source(params string[] parts) => ReadSource(Path.Combine([RepositoryRoot(), .. parts]));

    [GeneratedRegex(@"<(?:nav|div|ul|span)\b[^>]*>")]
    private static partial Regex BarTag();

    [GeneratedRegex(@"\bclass=""([^""]*)""")]
    private static partial Regex ClassAttribute();

    [GeneratedRegex(@"^(?:[a-z]+-)*(?:sub)?tabs$")]
    private static partial Regex TabsClass();

    [GeneratedRegex(@"([^{}]+)\{([^{}]*)\}")]
    private static partial Regex CssRule();

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex CssComment();

    [GeneratedRegex(@"@\*.*?\*@", RegexOptions.Singleline)]
    private static partial Regex RazorComment();

    [GeneratedRegex(@"^\s*//.*$", RegexOptions.Multiline)]
    private static partial Regex CSharpComment();

    [GeneratedRegex(@"overflow(?:-y)?\s*:\s*(?:auto|scroll)")]
    private static partial Regex VerticalScroll();

    [GeneratedRegex(@"(?:list|table|rows|grid)\b")]
    private static partial Regex ListSelector();

    [GeneratedRegex(@"repeat\(\s*auto-(?:fill|fit)\s*,\s*minmax\((?:[^()]|\([^()]*\))*,\s*1fr\s*\)\s*\)")]
    private static partial Regex StretchedGrid();

    [GeneratedRegex(@"<table\b|<SortableTable\b")]
    private static partial Regex TableTag();

    [GeneratedRegex(@"CsvExportButton|ExportFileName|csv-export-btn|ExportCsv|text/csv")]
    private static partial Regex CsvMarker();

    [GeneratedRegex(@"<select\b")]
    private static partial Regex NativeSelect();

    [GeneratedRegex("""T\("[^"\n]*(?:…|\.\.\.)"\)|(?:…|\.\.\.)\s*</(?:button|a|li|option|code)>""")]
    private static partial Regex EllipsisLabel();

    [GeneratedRegex("""<data name="([^"]+)"[^>]*>\s*<value>([^<]*)</value>""")]
    private static partial Regex ResxValue();

    [GeneratedRegex(@"(?:…|\.\.\.)\s*$")]
    private static partial Regex EndsWithEllipsis();

    [GeneratedRegex("""T\("[^"]*…[^"]*"\)|^[ \t]*<[^\n]*?(?<![=-])>[^<>@{}\n]*…[^<>@{}\n]*<""", RegexOptions.Multiline)]
    private static partial Regex EllipsisInText();

    [GeneratedRegex(@"text-decoration(?:-line)?\s*:[^;""]*underline")]
    private static partial Regex Underline();

    [GeneratedRegex(@"Profil CPU(?! des hôtes)(?! de \{)(?! : \{)(?! différent)")]
    private static partial Regex OldCpuProfileName();

    [GeneratedRegex(@"""/(?:connexion|deconnexion|déconnexion)\b")]
    private static partial Regex FrenchSignInAddress();

    [Test]
    public void ActionRows_WhenScanned_ShouldKeepTheLastGroupOnTheRight()
    {
        // Rule: Back up, Snapshot and Migrate of the VM page, and Update of the Docker stack, are stuck
        // to the right of their row; the rule is global (the bar of the stack is outside the isolated CSS of PowerButtons).
        var css = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "css", "proxmox.css"));
        var rule = CssRules(Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "css", "proxmox.css"))
            .Where(r => r.Selector.Contains(".pw.pw-row > .pw-group-side", StringComparison.Ordinal) && r.Selector.Contains(".pw.pw-row > .pw-group:last-child", StringComparison.Ordinal))
            .Select(r => r.Body).ToList();
        Assert.That(css, Does.Contain(".pw.pw-row > .pw-group-side"), "le groupe de droite de la fiche VM se pousse à droite");
        Assert.That(rule.Any(b => Regex.IsMatch(b, @"margin-left\s*:\s*auto")), Is.True, "les boutons de la fiche VM et de la pile sont collés à droite (margin-left: auto sur le dernier groupe)");
        foreach (var page in new[] { Path.Combine("Wilco.Web", "Shared", "Components", "Proxmox", "PowerButtons.razor"), Path.Combine("Wilco.Web", "Pages", "Docker", "DockerStackPage.razor") })
            Assert.That(ReadSource(Path.Combine(RepositoryRoot(), page)), Does.Contain("pw-row").And.Contain("pw-group"), $"{page} garde la barre en groupes (pw-row, pw-group)");
    }

    [Test]
    public void LayoutFixes_WhenScanned_ShouldStayInPlace()
    {
        string Web(params string[] parts) => ReadSource(Path.Combine([RepositoryRoot(), "Wilco.Web", .. parts]));
        var faults = new List<string>();
        void Check(bool ok, string text) { if (!ok) faults.Add(text); }

        // The VM choice of the planner does not scroll on its own (the page scrolls).
        var picker = CssRules(Path.Combine(RepositoryRoot(), "Wilco.Web", "Shared", "Components", "Guests", "GuestPicker.razor.css")).Where(r => r.Selector == ".gp-scroll").Select(r => r.Body).ToList();
        Check(picker.Count > 0 && picker.All(b => !b.Contains("max-height", StringComparison.Ordinal) && !b.Contains("overflow", StringComparison.Ordinal)), "GuestPicker .gp-scroll ne défile pas à part");
        // The "Datacenter" bar of the planner (squares of at least 175 px, shared rule, never "Datacent / er").
        Check(Web("wwwroot", "css", "proxmox.css").Contains("div.pick-squares.vmx-squares-small { grid-template-columns: repeat(auto-fill, minmax(min(175px, 100%), 1fr)); }", StringComparison.Ordinal), "carrés de 175 px au moins");
        // The RAM unit of the Inventory is separated from the figure, and the stylesheet targets the rendered class (meter-barre).
        var meterCss = Web("Shared", "Components", "Proxmox", "ResourceMeter.razor.css");
        Check(meterCss.Contains(".meter-barre b small", StringComparison.Ordinal) && !meterCss.Contains(".meter-bar b", StringComparison.Ordinal), "ResourceMeter.razor.css vise .meter-barre");
        Check(Web("Shared", "Components", "Proxmox", "ResourceMeter.razor").Contains("<b>@Value <small>@Unit</small></b>", StringComparison.Ordinal), "un espace entre le chiffre et l'unité");
        // Bars on a single line.
        Check(Web("Pages", "Reports", "VulnerabilitiesReport.razor").Contains("<div class=\"vr-bar\" data-row-fit=\"filters\">", StringComparison.Ordinal), "la barre des Failles se replie derrière « Filtres »");
        var amapPanel = Web("Pages", "Infrastructure", "AccessMap.razor");
        var amapCss = Web("Pages", "Infrastructure", "AccessMap.razor.css");
        Check(amapPanel.Contains("<div class=\"amap-panel-actions\" data-row-fit=\"actions\">", StringComparison.Ordinal) && !amapCss.Contains("flex-wrap: wrap;\n    gap: 10px;\n}\n\n.amap-panel-actions .btn", StringComparison.Ordinal), "les boutons du panneau du Schéma (Datacenters et PBS) restent sur une rangée, icônes seules si étroit");
        Check(Web("Shared", "Components", "Layout", "NotificationBell.razor.css").Contains(".bell-pills { flex: none; flex-wrap: nowrap;", StringComparison.Ordinal), "les pastilles de la cloche tiennent sur une ligne");
        // The banner of a connector that is not set up carries a real "Set up" button, after a space.
        var banner = Web("Shared", "Components", "Connectors", "ConnectorNotConfigured.razor");
        Check(banner.Contains("Name)@(\" \")", StringComparison.Ordinal) && banner.Contains("class=\"btn btn-cmd btn-sm act-blue\" href=\"/integrations\"", StringComparison.Ordinal), "bouton « Régler » séparé du texte");
        // A setting reopened through its link has neither edge nor outline.
        var asked = CssRules(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Settings", "SettingsPage.razor.css")).Where(r => r.Selector == ".sp-row-asked").Select(r => r.Body).ToList();
        Check(asked.Count > 0 && asked.All(b => !Regex.IsMatch(b, @"\boutline\b|\bborder(?:-(?:width|style|color))?\s*:|box-shadow")), ".sp-row-asked sans liseré");

        Assert.That(faults, Is.Empty, "corrections de mise en page\n" + string.Join("\n", faults));
    }
}
