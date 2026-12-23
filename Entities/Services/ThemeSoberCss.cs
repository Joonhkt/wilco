namespace Entities.Services;

/// <summary>
///     Rules of the sober style of a theme (<see cref="Entities.Models.ThemeManifest.Sober" />):
///     fonts of the <c>--font-sans</c> and <c>--font-mono</c> tokens, figures, addresses and table headers in monospace, white cards with a thin
///     line and no shadow, open menu of a page top above everything (z-index of the isolated banner), active entry and tab as a solid
///     block, never underlined (page tabs: thin frame between the buttons, active section on an accent background), menu section titles in normal case. Written here, never read from a .zip;
///     no radius (only the theme's <c>--radius</c> counts, the radius ratchet checks it) and no hardcoded color: theme tokens only.
/// </summary>
public static class ThemeSoberCss
{
    /// <summary>
    ///     Style sheet to set after that of the tokens. The KPIs (.px-stat-* tiles, .dcs-kpi of Datacenters, .health-count of Health) do not float
    ///     on the white strip at the top of the page: thin-line frame and page background; the radius remains that of the theme, never set
    ///     here. The tiles of the VM page (.vm-figures) do not make a full-width strip: the strip of the
    ///     disks tile (positioned) covered the three others; they keep their white squares.
    /// </summary>
    public const string Rules = """
        html:root{--page-title-size:2.9375rem;--tile-figure-size:2rem;--head-edge:color-mix(in srgb,var(--text-primary) 14%,transparent)}
        @media (max-width:899px){html:root{--page-title-size:2.25rem}}
        @media (max-width:639px){html:root{--page-title-size:1.75rem;--tile-figure-size:1.5rem}}
        html:root body{font-family:var(--font-sans);-webkit-font-smoothing:antialiased}
        html:root .content-area{overflow-x:clip;padding-top:0}
        html:root h1{font-weight:600;letter-spacing:var(--tracking-title);line-height:1;color:var(--text-primary)}
        html:root h1>span[class*="dot"]{color:inherit}
        html:root :is(h2,h3,h4){font-weight:600;letter-spacing:0;line-height:1.2}
        html:root h2{letter-spacing:var(--tracking-title)}
        html:root h2{font-size:1.25rem}
        html:root :is(.px-stat-value,.rpt-big,.dash-total,.dcmap-value,.dcmap-ring-text strong,.live-cpu-value,.inv-ip-text,.sheet-meta,.dc-tab-count,.sheet-tab-badge,.inv-kind-count,.infra-count,.infra-kind,.dcmap-cpu,.brand-build,.sync-stamp-text,.nav-badge,.more-chip-btn,.kbd,kbd,.live-badge,.vm-state,.breadcrumb){font-family:var(--font-mono);font-variant-numeric:tabular-nums}
        html:root :is(.breadcrumb,.brand-build,.px-stat-label){font-size:0.75rem;font-weight:400;letter-spacing:.22em;text-transform:uppercase;color:var(--text-muted)}
        html:root .px-stat-label{letter-spacing:.06em;font-size:0.75rem}
        html:root :is(.px-stat-value,.rpt-big){font-weight:500;letter-spacing:var(--tracking-title);color:var(--tile-number)}
        html:root :is(.data-table thead th,.dash-total-label,.dcmap-metric strong){font-family:var(--font-mono);font-size:0.75rem;font-weight:400;letter-spacing:.18em;text-transform:uppercase;color:var(--text-muted)}
        html:root .data-table thead th{border-bottom:1px dashed var(--border-color)}
        html:root :is(.breadcrumb-item.active,.breadcrumb-item a){background:none;padding:0}
        html:root .breadcrumb-item+.breadcrumb-item::before{color:var(--text-disabled)}
        html:root :is(.breadcrumb-row,.page-header,:has(>.px-stat-card):not(.vm-figures,.vm-figures *),.dcs-hero,.health-hero,.adm-head,.sheet-head,.tools-head,.rpt-head,.reports-head,.iso-head,.pbs-hero,.sp-head,.integrations-header,.infra-head,.rt-head,.account-hero,.help-top){position:relative;isolation:isolate;margin-top:0;margin-bottom:0;padding-bottom:.75rem}
        html:root :is(.breadcrumb-row,.page-header,:has(>.px-stat-card):not(.vm-figures,.vm-figures *),.dcs-hero,.health-hero,.adm-head,.sheet-head,.tools-head,.rpt-head,.reports-head,.iso-head,.pbs-hero,.sp-head,.integrations-header,.infra-head,.rt-head,.account-hero,.help-top)::before{content:"";position:absolute;z-index:-1;top:0;bottom:0;left:-100vmax;right:-100vmax;background:var(--bg-card);box-shadow:0 1px 0 var(--border-color),0 8px 14px -10px var(--head-edge);pointer-events:none}
        html:root .breadcrumb-row{padding-top:1.5rem}
        html:root :has(>.px-stat-card):not(.vm-figures,.vm-figures *){padding-block:1.5rem}
        html:root [data-row-fit="kpi"]:has(>.px-stat-card){padding-inline:.875rem}
        html:root [data-row-fit="kpi"].rf-tight:has(>.px-stat-card){padding-inline:.5rem}
        html:root [data-row-fit="kpi"]:has(>.px-stat-card)::before{left:0 !important;right:0 !important}
        @media (min-width:640px){html:root .gbar-stack>.inv-tiles{min-height:calc(var(--gbar-h) + 3rem)}html:root .gbar-stack>.gbar-top-slot{padding-block:1.5rem}}
        html:root :is(.breadcrumb-row,.page-header,:has(>.px-stat-card):not(.vm-figures,.vm-figures *),.dcs-hero,.health-hero,.adm-head,.sheet-head,.tools-head,.rpt-head,.reports-head,.iso-head,.pbs-hero,.sp-head,.integrations-header,.infra-head,.rt-head,.account-hero,.help-top):has([role="menu"]){z-index:30}
        html:root :has(>:is(.page-header,:has(>.px-stat-card):not(.vm-figures,.vm-figures *),.dcs-hero,.health-hero,.adm-head,.sheet-head,.tools-head,.rpt-head,.reports-head,.iso-head,.pbs-hero,.sp-head,.integrations-header,.infra-head,.rt-head,.account-hero,.help-top)){row-gap:0}
        html:root :has(>:is(.page-header,:has(>.px-stat-card):not(.vm-figures,.vm-figures *),.dcs-hero,.health-hero,.adm-head,.sheet-head,.tools-head,.rpt-head,.reports-head,.iso-head,.pbs-hero,.sp-head,.integrations-header,.infra-head,.rt-head,.account-hero,.help-top))>*+*{margin-top:1.5rem}
        html:root :is(.breadcrumb-row,.page-header,:has(>.px-stat-card):not(.vm-figures,.vm-figures *),.dcs-hero,.health-hero,.adm-head,.sheet-head,.tools-head,.rpt-head,.reports-head,.iso-head,.pbs-hero,.sp-head,.integrations-header,.infra-head,.rt-head,.account-hero,.help-top)+:is(.breadcrumb-row,.page-header,:has(>.px-stat-card):not(.vm-figures,.vm-figures *),.dcs-hero,.health-hero,.adm-head,.sheet-head,.tools-head,.rpt-head,.reports-head,.iso-head,.pbs-hero,.sp-head,.integrations-header,.infra-head,.rt-head,.account-hero,.help-top),html:root :is(.breadcrumb-row,.page-header,:has(>.px-stat-card):not(.vm-figures,.vm-figures *),.dcs-hero,.health-hero,.adm-head,.sheet-head,.tools-head,.rpt-head,.reports-head,.iso-head,.pbs-hero,.sp-head,.integrations-header,.infra-head,.rt-head,.account-hero,.help-top)+dialog+:is(.breadcrumb-row,.page-header,:has(>.px-stat-card):not(.vm-figures,.vm-figures *),.dcs-hero,.health-hero,.adm-head,.sheet-head,.tools-head,.rpt-head,.reports-head,.iso-head,.pbs-hero,.sp-head,.integrations-header,.infra-head,.rt-head,.account-hero,.help-top),html:root .gbar-top-slot,html:root :is(.breadcrumb-row,.page-header,:has(>.px-stat-card):not(.vm-figures,.vm-figures *),.dcs-hero,.health-hero,.adm-head,.sheet-head,.tools-head,.rpt-head,.reports-head,.iso-head,.pbs-hero,.sp-head,.integrations-header,.infra-head,.rt-head,.account-hero,.help-top)+.gbar-top-slot+*{margin-top:0 !important;margin-bottom:0 !important}
        html:root :is(.px-stat-card,.px-stat-button,.dcs-kpi,.health-count):not(.vm-figures *){background:var(--bg-secondary);border:1px solid var(--border-color);box-shadow:none}
        html:root :is(.dcs-kpi,.health-count){padding:.75rem 1.25rem;margin-left:0}
        html:root :is(.px-stat-icon,.rpt-ico,.adm-disc,.adm-audit-disc){background:transparent;color:var(--text-primary)}
        html:root :is(.px-stat-icon,.rpt-ico) .bi{color:var(--primary)}
        html:root :is(.dash-widget,.card,.table-container,.vm-head-card,.sheet-head,.dcmap-site,.account-block,.sp-section,.info-card,.dash-total,.rpt-tile,.adm-tile,.adm-audit,.filters-bar .select-btn,.search-wrapper .form-control,.btn-secondary,.btn-icon,.refresh-btn){box-shadow:none}
        html:root :is(.dash-widget:not(.dash-widget-marine):not(.dash-widget-headless),.dash-widget-headless,.card,.table-container,.vm-head-card,.sheet-head,.account-block,.sp-section,.info-card,.rpt-tile,.adm-tile,.adm-audit,.dcmap-site){background:var(--bg-card);border:1px solid var(--border-color)}
        html:root :is(.card,.dash-widget,.sp-section,.info-card,.rpt-tile) :is(p,.text-muted,small){line-height:1.5}
        html:root :is(.nav-link,.admin-btn){font-size:.8125rem;font-weight:400;color:var(--sidebar-text);background:none;box-shadow:none;margin-inline:.5rem}
        html:root :is(.nav-item.active .nav-link,.admin-btn.active){color:var(--sidebar-text-active);font-weight:600;background:var(--sidebar-active-bg);box-shadow:none}
        html:root :is(.nav-item.active .nav-link,.admin-btn.active) .bi{color:var(--sidebar-accent)}
        html:root .nav-item.active .nav-link::after{content:none}
        html:root .sidebar{box-shadow:none;border-right:1px solid var(--sidebar-border)}
        html:root .sidebar-header{padding-block:20px;border-bottom:1px solid var(--sidebar-border)}
        html:root .brand-text{font-size:1.27rem;font-weight:600;letter-spacing:var(--tracking-title);line-height:1}
        html:root .space-switcher{background:color-mix(in srgb,var(--sidebar-text) 8%,var(--sidebar-bg))}
        html:root :is(.space-tab.active,.space-tab.active:hover){background:var(--primary-fill);color:var(--on-primary)}
        html:root :is(.dc-tab,.dash-reading,.inv-view-pill){background:transparent;box-shadow:none}
        html:root :is(.dc-tab.active,.dash-reading.active,.inv-view-pill.active){background:var(--tab-active-bg);color:var(--tab-active-text);font-weight:600}
        html:root :is(.dc-tab.active,.dash-reading.active) :is(.dc-tab-count,.bi){color:inherit;background:transparent}
        html:root .sheet-tabs{gap:0;padding:0;border:1px solid var(--border-color);background:transparent;box-shadow:none}
        html:root .sheet-tab{background:transparent;box-shadow:none;border-left:1px solid var(--border-color)}
        html:root .sheet-tab:first-child{border-left:0}
        html:root :is(.sheet-tab.active,.sheet-tab.active:hover){background:var(--primary-fill);color:var(--on-primary);font-weight:600}
        html:root .sheet-tabs[data-slide]::before{background:var(--primary-fill);border-radius:0}
        html:root .sheet-tabs[data-slide] :is(.sheet-tab.active,.sheet-tab.active:hover){background:transparent}
        html:root .sheet-tab.active :is(.sheet-tab-badge,.bi){color:inherit;background:transparent}
        html:root :is(.btn-primary,.btn-cmd.btn-primary){background:var(--primary-fill);color:var(--on-primary);border:1px solid var(--primary-fill);font-weight:500}
        html:root .todo .btn.btn-primary.todo-open{background:var(--primary-fill);border-color:var(--primary-fill);color:var(--on-primary)}
        html:root .todo .btn.btn-primary.todo-open:hover{background:var(--primary-fill-hover);border-color:var(--primary-fill-hover)}
        html:root :is(.btn-secondary,.btn-outline-secondary){background:transparent;border:1px solid var(--input-border);color:var(--text-primary);font-weight:500}
        html:root .header-bar{border-bottom:0;background:var(--bg-card)}
        html:root .inv-act-dots{background:var(--bg-secondary);color:var(--text-primary)}
        html:root .inv-view-pill,html:root .inv-kind-check{color:var(--text-primary)}
        html:root{--admin-accent-settings:var(--text-primary);--admin-accent-integrations:var(--text-primary);--admin-accent-datacenters:var(--text-primary);--admin-accent-rights:var(--text-primary);--admin-accent-audit:var(--text-primary)}
        
        html:root :is(.dcs-hero,.health-hero,.vm-head-card,.sheet-head){border:0;border-radius:0;background:transparent;overflow:visible;box-shadow:none;padding-bottom:0}
        html:root :is(.dcs-kpi-value,.health-count strong,.dash-hero-value){color:var(--tile-number);font-family:var(--font-mono);font-weight:500;letter-spacing:-.03em}
        html:root :is(.dcs-kpi-icon,.dcs-kpi-icon .bi){color:var(--primary)}
        html:root :is(.dcs-kpi-label,.health-count-text span){color:var(--text-muted);font-weight:400}
        html:root .breadcrumb-row~:is(.sheet-head,.vm-head-card){margin-top:0 !important}
        html:root .vm-head-cards .vm-head-card{padding-block:.4rem}
        html:root .page-header{padding-top:.5rem}
        """;
}
