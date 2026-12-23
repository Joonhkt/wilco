namespace Wilco.Api.Tests.Services;

/// <summary>
///     "Visual" area: defects at 1920, 1280 and on iPhone 15 Pro, guarded by reading the style sheets.
/// </summary>
public sealed partial class HouseRulesMarkupTests
{
    [Test]
    public void PlannerBar_WhenShown_ShouldStayCompactAndLeaveOnlyTheButtonsStuckOnAPhone()
    {
        var css = Source("Wilco.Web", "Pages", "Tools", "ActionPlannerFormPage.razor.css");
        var phone = css[css.IndexOf("@media (max-width: 640px)", StringComparison.Ordinal)..];

        Assert.Multiple(() =>
        {
            Assert.That(css, Does.Contain(".apf-bar-target ::deep .otc { flex: 1 1 24rem; min-width: 0; margin-top: 0; }"), "la barre tient sur une rangée : la carte de la cible ne garde plus sa marge de fenêtre");
            Assert.That(css, Does.Contain("box-shadow: 0 0 0 1rem var(--bg-primary), 0 2.5rem 0 1rem var(--bg-primary)"), "une bande du fond de la page entoure la barre : plus de ligne vue dessous");
            Assert.That(css, Does.Not.Contain("background: var(--bg-elevated)"), "« Annuler » garde son fond en sombre : la barre a le fond d'une carte");
            Assert.That(phone, Does.Contain(".apf-bar { display: contents; }").And.Contain(".apf-bar-end { position: sticky; bottom: 0;"), "téléphone : seuls les boutons restent collés en bas");
        });
    }

    [Test]
    public void PhoneRows_WhenKeptEntriesAreWiderThanTheScreen_ShouldWrapInsteadOfLeavingIt()
    {
        var integrations = Source("Wilco.Web", "Pages", "Integrations", "IntegrationsPage.razor.css");
        var integrationsPhone = integrations[integrations.IndexOf("@media (max-width: 575px)", StringComparison.Ordinal)..];
        var inventory = Source("Wilco.Web", "Pages", "Vms", "VmInventory.razor.css");
        var audit = Source("Wilco.Web", "Pages", "Audit", "AuditList.razor.css");

        Assert.Multiple(() =>
        {
            Assert.That(integrationsPhone, Does.Contain(".integrations-header[data-row-fit] { flex-wrap: wrap !important; min-width: 0;").And.Contain(".integrations-header > .integrations-summary { width: 100%;"), "Le résumé passe sous le titre au lieu de sortir de l'écran");
            Assert.That(integrationsPhone, Does.Not.Contain("flex: 1 1 100%"), "row-fit.js mesure la largeur naturelle : jamais de flex-basis en % sur une rangée row-fit");
            Assert.That(inventory, Does.Contain(".inv-view.inv-layout-bar { display: none; }"), "« .inv-view » (plus bas, même poids) remettait la barre des vues sur téléphone");
            Assert.That(inventory, Does.Contain(".inv-filters[data-row-fit] { flex-wrap: wrap !important;"), "Types, filtres et outils sur deux rangées au plus, rien hors de l'écran");
            Assert.That(inventory, Does.Contain(".inv-tiles ::deep .inv-tile { flex: 1 1 0; width: auto; min-width: 0 !important; }"), "Les quatre tuiles se partagent la rangée (data-row-fit=\"kpi\" force display: flex)");
            Assert.That(audit, Does.Contain(".audit-head[data-row-fit] { flex-wrap: wrap !important; min-width: 0;"), "l'en-tête du journal ne sort plus de l'écran");
            Assert.That(Source("Wilco.Web", "Pages", "Clients", "AccueilClients.razor.css"), Does.Contain(".cb-filters[data-row-fit] { flex-wrap: wrap !important;").And.Contain(".cb-filters .search-wrapper { flex: 0 0 auto; width: 100%;"), "Clients : recherche, segments et outils sur plusieurs lignes, jamais hors de l'écran");
            Assert.That(Source("Wilco.Web", "wwwroot", "css", "proxmox.css"), Does.Contain(".ca-head[data-row-fit] { flex-wrap: wrap !important;").And.Contain(".ca-head .ca-hint { order: 3; width: 100%;"), "Alertes des clients : le sous-titre prend sa ligne");
            var registry = Source("Wilco.Web", "Pages", "Clients", "ClientsRegistry.razor.css");
            Assert.That(registry.IndexOf(".ci-pills { display: flex; flex-wrap: wrap;", StringComparison.Ordinal), Is.GreaterThan(registry.IndexOf(".ci-pills {", StringComparison.Ordinal)), "Registre : la règle du téléphone suit la règle de base (même poids)");
            // Operations catalog, All environments, Extension requests, Templates.
            Assert.That(Source("Wilco.Web", "Pages", "Clients", "ClientsCatalog.razor.css"), Does.Contain(".ops-head[data-row-fit] { flex-wrap: wrap !important;"), "Catalogue : boutons à la ligne");
            Assert.That(Source("Wilco.Web", "Pages", "Labo", "LaboAll.razor.css"), Does.Contain(".fleet-head[data-row-fit] { flex-wrap: wrap !important;"), "Tous les environnements : jauges sous le titre");
            Assert.That(Source("Wilco.Web", "Pages", "Labo", "LaboRequests.razor.css"), Does.Contain(".req-head[data-row-fit] {").And.Contain("flex-wrap: wrap !important;").And.Not.Contain("flex-wrap: nowrap"), "Demandes : en-tête à la ligne");
            Assert.That(Source("Wilco.Web", "Pages", "Labo", "LaboTemplates.razor.css"), Does.Contain("flex-wrap: wrap !important;"), "Templates : en-tête à la ligne");
        });
    }

    [Test]
    public void ComposeCounts_WhenOne_ShouldBeWrittenInTheSingular()
    {
        // "1 monitors" with a plural in French, "Ping of the 1 machine", "1 days"; "N to create" without the "Notify" line.
        var compose = Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Clients", "ClientCompose.razor"));

        Assert.Multiple(() =>
        {
            Assert.That(compose, Does.Contain("T(\"Ping de la machine\")").And.Contain("Words.N(plan.Probes.Count").And.Contain("Words.N(backup.KeepDays"));
            Assert.That(compose, Does.Not.Contain("T(\"{0} sondes\""));
            Assert.That(compose, Does.Contain("plan.Alerts is not null ? 1 : 0"), "la ligne « Prévenir » marquée « Nouveau » compte dans « N à créer »");
        });
    }

    [Test]
    public void TaskTray_WhenPhoneWidth_ShouldPutTheTitleUnderItsNumberAndTheButtonsUnderTheText()
    {
        var css = Source("Wilco.Web", "wwwroot", "css", "proxmox.css");
        var phone = css[css.IndexOf("@media (max-width: 599px)", css.IndexOf(".task-tray-head .op-no", StringComparison.Ordinal), StringComparison.Ordinal)..];

        Assert.Multiple(() =>
        {
            Assert.That(phone, Does.Contain(".task-tray-head > .task-tray-title { flex: 1 1 100%; }"), "le titre prend la ligne sous le n° (il se cassait mot par mot, sur 7 lignes)");
            Assert.That(phone, Does.Contain(".task-tray-item { flex-wrap: wrap; justify-content: flex-end;"), "les boutons passent sous le texte");
        });
    }

    [Test]
    public void ClusterStats_WhenOnlyTwoMeasures_ShouldShowTwoWideCards()
    {
        var css = Source("Wilco.Web", "Pages", "Stats", "StatsBoard.razor.css");

        Assert.Multiple(() =>
        {
            Assert.That(Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Stats", "ClusterStats.razor")), Does.Contain("Wide=\"true\""), "CPU et RAM d'un datacenter en deux grandes cartes");
            Assert.That(css, Does.Contain(".stats-wide .stats-grid-col { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr));"));
            Assert.That(Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Stats", "NodeStats.razor")), Does.Not.Contain("Wide="), "la page d'un nœud garde ses tuiles");
            Assert.That(Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Stats", "GuestStats.razor")), Does.Not.Contain("Wide="), "la page d'une VM garde ses tuiles");
        });
    }

    [Test]
    public void SecondaryButtons_WhenSetOnThePageOrInAHeader_ShouldCarryAFillThatShows()
    {
        var stats = Source("Wilco.Web", "Pages", "Stats", "StatsBoard.razor.css");
        var common = Source("Wilco.Web", "wwwroot", "css", "proxmox.css");

        Assert.Multiple(() =>
        {
            Assert.That(stats, Does.Contain(".stats-head .btn-outline-secondary, .stats-big-bar .btn-outline-secondary { background: var(--btn-secondary-on-page); }"), "« Retour » : le gris du bouton secondaire se confond avec le fond de la page");
            Assert.That(common, Does.Contain("[data-row-fit=\"filters\"] > .rf-more > .rf-more-filters { background: var(--field-bg, var(--bg-card)); }"), "« Filtres ▾ » a le fond des listes qu'il remplace");
            Assert.That(common, Does.Contain(".dcs-hero-actions .csv-export-btn.csv-export-icon,"), "l'export CSV de l'en-tête des datacenters a le même carré que ses voisins");
        });
    }

    [Test]
    public void StyleFinishes_WhenStylesheetsScanned_ShouldKeepTheAlignments()
    {
        var health = string.Concat(CssRules(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Health", "HealthPage.razor.css")).Where(r => r.Selector.Trim() == ".hp-why").Select(r => r.Body));

        Assert.Multiple(() =>
        {
            Assert.That(Source("Wilco.Web", "Shared", "Components", "Layout", "Breadcrumb.razor.css"), Does.Contain(".breadcrumb:has(> .breadcrumb-item.active:first-child) { margin-left: 0; }"), "la pastille seule s'aligne sur le titre");
            Assert.That(health, Does.Contain("min-width: 100%").And.Not.Contain("max-width: 20rem"), "la raison d'un geste grisé est sous les boutons, pas coincée entre deux");
            Assert.That(Source("Wilco.Web", "Shared", "Components", "Layout", "Sidebar.razor.css"), Does.Contain("right: -18px;"), "la languette de la barre repliée ne touche plus la recherche");
            Assert.That(Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Docker", "DockerPage.razor")), Does.Contain("dkc-where-dc"), "sur téléphone, l'hôte seul (le datacenter reste dans l'infobulle)");
        });
    }

    [Test]
    public void PhoneTables_WhenWiderThanTheScreen_ShouldScrollInTheirOwnFrame()
    {
        Assert.Multiple(() =>
        {
            foreach (var (folder, file) in new[] { ("Integrations", "NodeSshCard.razor"), ("Certificats", "CertificatesPage.razor"), ("Corbeille", "TrashPage.razor") })
            {
                Assert.That(Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", folder, file)), Does.Match(@"<div class=""table-responsive"">\s*<table"), $"{file} : la page ne défile pas de côté sur téléphone");
            }

            Assert.That(Source("Wilco.Web", "Shared", "Components", "Guests", "GuestPicker.razor.css"), Does.Contain(".gp-table th:nth-child(n+5), .gp-table td:nth-child(n+5) { display: none; }"), "Colonnes secondaires cachées sur téléphone");
        });
    }
}
