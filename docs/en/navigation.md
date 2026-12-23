# Navigation and shortcuts {#navigation-et-raccourcis}

This page helps you find your way around {app} and go faster. Here you will find how the menu is arranged, how to search for anything from the keyboard, and what the bell, the badges and the live curves you see everywhere mean.

## At a glance {#en-resume}

- **[Spaces and menu](#espaces-et-barre-laterale)**: go from the infrastructure to the lab or the clients.
- **[Ctrl+K palette](#palette-ctrl-k)**: find a VM, a page or a client, and run an action.
- **[Keyboard shortcuts](#raccourcis-clavier)**: open a page without the mouse.
- **[Filters](#listes-deroulantes-et-filtres)**: narrow a list down to what interests you.
- **[Bell](#cloche)**: see what needs your attention.
- **[Connection to the infrastructures](#connexion-aux-infrastructures)**: spot a datacenter or a PBS that no longer answers.
- **[Live](#en-direct)**: read the activity of the last few minutes.

## Steps {#etapes}

In five steps, go round what is present on every page.

1. At the top of the sidebar, choose the space (**Infra**, **Lab**, and **Clients** if an administrator has shown it), then a menu page.

   ![Spaces and menu](../images/navigation-1-en.png)

2. Press **F1** (or **Ctrl+K**) then a few letters: a VM, a node, a datacenter, a page or a help topic.

   ![Search](../images/navigation-2-en.png)

3. Press **/** for the commands: **Create**, **New environment**, light or dark theme, pages.

   ![Commands](../images/navigation-3-en.png)

4. Click the **bell** to see the alerts, failed tasks and requests that concern you.

   ![The bell](../images/navigation-4-en.png)

5. Click your name to open **Account settings**. The sun and moon switch changes the light or dark theme.

   ![Account and theme](../images/navigation-5-en.png)

## Good to know {#bon-a-savoir}

- You only see the spaces, pages and actions that your rights open.
- An unknown address shows **Page not found**, a refused page **Access denied**. An unexpected error offers **Retry** and gives a reference for support.
- In “view as”, the menu, the palette and the help are those of the person viewed, with nothing administrative.

## Spaces and sidebar {#espaces-et-barre-laterale}

{app} is arranged in three spaces, each with its own menu. If you have several, you switch between them at the top of the sidebar.

- **Infrastructure**: **Dashboard**, **Health**, **Datacenters**, **Inventory**, **Docker** and **Reverse proxy**, then **Tools**, **Reports**, **Logs**, **Backups** and **ISOs and images**.
- **Lab**: *My lab* and *New environment*, then the pages for managers: **All environments**, **Extension requests**, **Templates and models**, **Lab settings** ([Lab](labo.md), [Lab administration](labo-admin.md)).
- **Clients**: *Home*, *New client*, *Registry* and *Catalog* ([Clients space](espace-clients.md), [Administration](clients-admin.md)).
- At the bottom of the bar, you find **Web links**, **Help**, **Tasks** and **Administration**.
- **Ceph** is not in the menu. Open it from the **Ceph health** tile of **Reports**, the **Ceph** tab of the [datacenter page](datacenters.md#fiche-dun-datacenter) or the palette (“Metz: Ceph”) ([Ceph](ceph.md#ouvrir-la-page)).
- The chevron shrinks the bar to icons. This is the default on a small screen (less than 900 px high or 1280 px wide). Your choice is kept per screen size.
- The **breadcrumb**, at the top of the page, lets you go back up (“Home / Datacenters / Paris / pve2 / compta2”). If you come from the page of a client, **← Delta Santé** takes you back there.

## Right click {#clic-droit}

A right click on a VM, a node, a storage or a datacenter opens its actions and links, according to your rights ([Inventory](inventaire.md#clic-droit)). If you have ticked several VMs, the action applies to all the ticked VMs.

## Administration {#administration}

The **Administration** button, at the bottom of the sidebar, leads to the settings of {app}. If only one page is open to you, it opens it directly. This table says which function gives access to each page.

| Group | Page | Address | Function ([Permissions](droits.md)) |
|---|---|---|---|
| **Settings** | [Settings](parametres.md) | `/settings` | **Settings** (or **Set the costs**: Management group only) |
| **Settings** | [Integrations](integrations.md) | `/integrations` | **Integrations** |
| **Infra** | **Datacenters and PBS** ([First steps](premiers-pas.md#la-page-datacenters-et-pbs)) | `/infrastructure` | **Datacenters and PBS servers** |
| **Permissions** | [Permissions](droits.md) | `/rights` | **Permissions and accounts** (or **View as**: read) |
| **Log** | Audit log ([Tasks, operations, audit](taches-audit.md)) | `/audit` | **Audit log** |

### The Administration page {#la-page-administration}

- The header recalls your role and its scope.
- Eight tiles lead to Settings, Integrations, Datacenters and PBS, Certificates, {app} status, Permissions, Export / Import and Bin. **Add a production** is below.
- If you can read the audit log, a banner sums up its last 7 days and the refused accesses.

## Ctrl+K palette {#palette-ctrl-k}

The palette is the fastest way to get somewhere. **Ctrl+K** (or **Search**) finds pages, settings, help, VMs, nodes, datacenters, PBS, tools, reports, lab environments and clients.

![Command palette](../images/palette-en.png)

- Type the words in any order, without capitals or accents. Choose with the arrows, then confirm with Enter.
- Type an action and a name (“restart compta”, “shut down web”) to run the action on the VM found, with the usual confirmation.
- A client is also found by a contact (“Céline Martin → Delta Santé”), its web address, its public IPs or a phone number typed without spaces (`0199004100`).
- A middle click, or Ctrl+click, opens the result in a new tab.

## Keyboard shortcuts {#raccourcis-clavier}

These keys work everywhere, except when you are typing in a field. Only the commands and pages allowed by your rights are offered.

| Key | Effect |
|---|---|
| **Space**, **F1** or **Ctrl+K** | Opens the search. Space keeps its role on a button, a link or a checkbox. |
| **/** | Opens the commands: Create (VM, LXC, Docker), New environment, Configure Ceph, All tasks, light or dark theme, pages. Initials are enough. |
| **G** then a letter | Opens a page: **A** home, **D** datacenters, **V** VMs, **S** health, **T** tasks, **R** reports, **O** tools, **L** lab, **C** clients, **H** help. |
| **?** | Lists all the shortcuts. |

Esc closes a menu or the palette. It does not close an input window that is already filled in: use **Cancel** or the cross.

## Drop-down lists and filters {#listes-deroulantes-et-filtres}

The lists of {app} are all filtered in the same way: inventory, tasks, audit, health, PBS, notifications. A click beside the menu, or **Esc**, closes it.

- Tick one or more values. Several filters combine.
- The button sums up the filter (“Status: 2 of 4”) and stays highlighted while it is applied. **Wipe** removes it.
- The number to the right of a value says how many rows it would keep.
- Beyond 8 values, a search appears. It also accepts the raw value of Proxmox (`running`).
- In a single-choice list, a click chooses and closes.

| Key | Effect |
|---|---|
| Enter, Space, arrows (on the button) | Opens the menu. |
| Arrows, Home, End | Moves from one value to another. |
| Space or Enter | Ticks or chooses. |
| Esc, Tab | Closes. |

## Windows, tabs and lists {#fenetres-onglets-listes}

These landmarks apply on every page, especially when space is short.

- Tabs stay on a single line. Those that do not fit move under **⋯**, then the others show only their icon.
- The **CSV** button of a list exports what is shown, filtered and sorted ([details](taches-audit.md#export-csv-des-tableaux)).
- In a window, a shadow at the bottom or at the top says that there is more content to scroll.

## Help {#aide}

Each space has its own help, opened on a summary in tiles. The **For everyone** pages are added to each of them.

- The **?** at the top right opens the help of the screen you are on, if there is one.
- **Search for a page** also reads the text of the pages, and takes you to the right section.
- When you hover over a heading, the link icon copies the address of the section. **On this page** lists the sections of a long page.
- The links to Proxmox and the equivalent commands are in [Proxmox links and CLI equivalent](liens-proxmox.md).

## Notification bell {#cloche}

The **bell**, at the top right, gathers what needs your attention: client alerts, failed tasks, admin requests, critical vulnerabilities, unreachable nodes. A red badge counts the new ones.

- In [My account](compte.md#notifications), you choose, family by family, what reaches you by the bell, email, Teams or your webhook. **Set my notifications** leads there.
- You only receive what concerns your rights: the datacenters and clients you see, the permissions or the lab if you manage them.
- A notification sent by email, Teams or webhook also reaches the bell. An email that carries a code or a personal link never goes there.
- One problem fits on one row. If it returns, its row is updated and rings again.
- A click on a row opens its page. **Mark read** moves it under **Read**, where it stays for a few days (`notifications.cloche.lues`).
- When a new admin arrives through Entra ID, their access request is accepted or refused in the row. **Accept** asks for the 4-digit code.
- Administrators are also told before the Entra ID secret expires (setting “Alert before the Entra ID secret expires”).
- You are told when the fix of a waiting vulnerability is released ([Vulnerabilities](rapports.md#failles)).

The panel is read again every 60 seconds (`notifications.cloche.intervalle`) and at each page change. The operations you start are announced in the [task tray](taches-audit.md#bandeau-des-taches), not here.

## Connection to the infrastructures {#connexion-aux-infrastructures}

At the top right, one badge for **Proxmox VE** and one for **PBS** say whether {app} reaches your servers properly. A click lists each connection, with its state, its ping and its version.

| Badge | Meaning |
|---|---|
| Green, `3/3` | Everything answers. |
| Orange with a badge, `3/3 Lyon` | Lyon is **degraded**. |
| Red with a badge, `2/3 Cobalt` | Cobalt no longer answers (**blocking**). |
| `… +1` | Another one has a problem too. |
| Grey | Not checked yet. |

- **Blocking**: the server is unreachable after 2 checks, the token or the certificate is refused, or the answer is invalid.
- **Degraded, on the cluster side**: the quorum is lost, nodes are offline, the versions differ or the rights of the token are incomplete.
- **Degraded, on the link side**: an answer is missing, the [fallback URL](premiers-pas.md#url-de-secours) is in use, the entry node is silent, 2 pings out of 10 are lost, the answer takes more than 1000 ms or the clock is off by more than 30 seconds.

The ping is sent every 30 seconds, read-only. The thresholds are in the [Settings](parametres.md). A grey, crossed-out badge means that your browser is disconnected from {app}.

## Live {#en-direct}

The **Live · 3 s** chip marks the tiles and cards that update by themselves, on the home page, the datacenters, the nodes and the page of a VM. Nothing is recorded.

- Click the chip to change the delay: 2, 3, 5 or 10 seconds, kept on this browser. **Server setting** goes back to the common delay.
- Click a small curve to open the details: CPU, RAM, network and disks, or throughput, IOPS and latency for Ceph. You choose 5, 15 or 60 minutes, and **Pause** freezes the picture.
- If a datacenter no longer answers, it is greyed out and its curves stop.

The default delay and duration are set in [Settings › Interface](parametres.md#interface).

## Buttons {#boutons}

A few signs have the same meaning everywhere, on buttons as well as on links.

- **→** leads to a page of {app}, **↗** opens an external site such as Proxmox or PBS.
- A greyed-out button gives its reason on hover.
- **Shut down** stops a VM cleanly, **Force stop** cuts it off.

## Theme {#theme}

The sun and moon switch goes from light to dark, and your choice is kept. Without a choice, {app} follows your system. The colours and shapes come from the theme chosen in [My account](compte.md), the same in both modes ([Themes](themes.md)).
