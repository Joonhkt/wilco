# Tasks, operations, audit and exports {#taches-operations-audit-et-exports}

Everything {app} starts leaves a trace that you can follow and find again. This page helps you see what is running, understand why an operation is waiting or has failed, and know who did what. It also explains how to restore a deleted object and export a list.

![Tasks, operations, audit and exports](../images/page-taches-audit-en.png)

## At a glance {#en-resume}

- **[Task tray](#bandeau-des-taches)**: follow live what you have just started.
- **[An operation's page](#page-dune-operation)**: read the steps, the log and the errors of an operation.
- **[Manual actions](#sous-taches-et-actions-manuelles)**: unblock an operation that is waiting for someone.
- **[Tasks page](#page-taches)**: find an operation or a Proxmox task again, even an old one.
- **[Audit log](#journal-daudit)**: know who did what, and when.
- **[Bin](#corbeille)**: restore a wall, a profile, a schedule, a theme or a probe.
- **[CSV export](#export-csv-des-tableaux)**: open a table in Excel.

## Steps {#etapes}

These steps go from the task summary to the export of the audit log. Each one can also be used on its own.

1. Open **Tasks**. At the top, the summary counts the tasks **In progress**, **Action expected**, **Errors**, **Warnings** and **OK**.

   ![The task summary](../images/taches-audit-1-en.png)

2. In the **Proxmox tasks** tab, type a name or a number to search, or filter by state.

   ![Search a task](../images/taches-audit-2-en.png)

3. Click the log icon of a row to read the Proxmox log. **Copy the log** keeps it for a ticket.

   ![A task log](../images/taches-audit-3-en.png)

4. In the **My actions** tab, find your actions, each with its number. Click the number to open the operation.

   ![My actions](../images/taches-audit-4-en.png)

5. The page of the operation sums up the target, who started it, the duration and the steps.

   ![An operation page](../images/taches-audit-5-en.png)

6. To know who did what, open *Administration › Audit log* and type a number, a name or a VM.

   ![Search the audit](../images/taches-audit-6-en.png)

7. Click **⤓** to export the displayed list as CSV.

   ![Export as CSV](../images/taches-audit-7-en.png)

## Good to know {#bon-a-savoir}

- The number of an operation (`26B-34`) is copied in one click and is found everywhere: tasks, audit, tickets ([reading a number](numeros.md)).
- Refused actions are in the audit too.

## Task tray {#bandeau-des-taches}

The tray, at the bottom right, shows in real time the operations started from {app}. You can keep working: it tells you when one of them ends.

- Collapsed, it fits in one chip (“2 running · 1 failure”), red if there is a failure. It disappears when everything is done.
- It opens for a moment when an operation arrives, then when it ends: in green if it succeeded, in yellow for a warning, in red for a failure. A failure stays on screen until you click it.
- **Hide** collapses the row. **Ignore** removes it for good.
- Click a row to open the task, its number to open the operation, or a link (datacenter, node, VM) to go to its page. Beyond 3 VMs (`taches.chemin.cibles`), “and N others” leads to the operation.
- An operation waiting for someone shows first (“Action expected”). The tasks of other accounts are collapsed under yours.
- Opened by hand, it collapses by itself after 5 seconds (`taches.bandeau.repli`).

The **Tasks** icon, in the header, gives the same thing as a list: your running tasks, then the finished ones. An action on several VMs fits on one row there.

### Hiding a running operation {#masquer}

A long operation, such as a PBS verification, can clutter the lists of what is **running**. The **crossed-out eye** icon of its row offers two choices:

- **Hide this operation** removes it from these lists while it runs.
- **Always hide** removes all those of the same kind, for you only and on all your devices.

**PBS verifications are hidden by default**. You find the hidden kinds in **My account**, block **Operations hidden from “Ongoing”**, with **Show** to bring them back. The operation stays in the **Tasks** page, and a failure or a warning is always shown. An operation waiting for someone cannot be hidden.

## An operation's page {#page-dune-operation}

This page tells the story of an operation from start to end. It opens from the tray, the history, the audit, the Tasks tab of a VM, or by its number (`/operations/26A-42`).

- The header gives the state, the progress, the duration, the requester and the links to the objects concerned. **Last time** recalls the outcome and the duration of the previous run on the same target.
- The subtasks are shown as a tree, with their state, their target, their duration and their output. The **Log** icon of a row opens its log, live while it runs.
- **Copy the details** keeps them for a ticket. The **Correlation ID**, at the bottom, finds the whole chain in the audit.
- A migration shows its progress, its throughput and the time left. A restore also shows them disk by disk.
- After a package update, the **Automatic snapshot deletion** card says when the snapshot will be deleted, or why it is kept. **Cancel the automatic deletion** keeps it.
- After the creation of a series of VMs, you can add them to a scheduled backup.

### Stop, retry, resume {#interrompre-reessayer-reprendre}

- **Stop** halts the operation before the next step. You need the “Stop tasks and operations” function, or to be the person who started it.
- A Proxmox task stopped before its end fails its step: what depends on it does not start, and an original is never deleted.
- **Retry** runs a failed power action again on the same VM: start, stop, reboot, reset, suspend or resume. It is a new operation, with its own arming.
- The button is greyed out, with the reason, if the VM no longer exists, if its state does not allow it, or if you do not have “VM lifecycle” on it. Shut down and actions on several VMs are not run again from here.
- **Resume** restarts a maintenance that stopped before the end, or that ended as “Partial failures”. It keeps its number and its completed subtasks, and starts again from the first one that is not complete. Your name is added to that of the requester.

## Subtasks and manual actions {#sous-taches-et-actions-manuelles}

Some operations stop to wait for a decision, an action from you or the return of a node. This section shows what each wait means and how to clear it.

- **Blocking subtask failed**: the rest is suspended. Fix the cause, then **Fixed, try again** restarts the failed steps. An administrator can also **Continue anyway**, which is logged. Otherwise, stop the operation.
- **Precondition failed** (node not empty, for example): the rest is not started.
- **Manual action**: the operation gives an instruction and the command to copy. Once it is done, click **Done** or **Skip**. You need “Node maintenance” or to be the requester, with the datacenter armed. An action that {app} can observe is validated by itself.
- **Step by hand** (maintenance): the operation waits for **Start the step**.
- **Watched wait**: the operation shows what is missing, the trend and the deadline ([Tools](outils.md#garde-quorum-ceph)). If a leftover lock holds a VM, **Remove the lock** starts the step again.
- **Node that no longer answers**: the step waits for its return in yellow, at most “Waiting operation: maximum duration” ([Settings](parametres.md)), then goes on with the real outcome of the task.
- **Retry the task** runs again only a step lost with its node, once the operation has ended or is suspended. You need “Stop tasks and operations” or to be the person who started it, with the datacenter armed.

The requester is told by email and their arming is extended. After 24 hours of waiting, the operation is stopped.

## Tasks page {#page-taches}

The **Tasks** page keeps the full history, in four tabs: **{app} operations** (open by default), **Proxmox tasks**, **My actions** and **Conversations**. In the first two, **Columns** chooses what the table shows, and your choice is kept in this browser.

### Operations: the history {#jobs-historique}

This tab lists the tools and lab actions started from {app}. It is reserved for profiles that see the infrastructure.

- Search by title, by number (`26A-42`) or by VM name. The **No. (26A-42) or title** field, followed by Enter, opens the operation directly.
- Filter by tool, state, datacenter, requester or period, then export as CSV.
- The reads of the reports are hidden, except those that failed. Tick **Report reads** to see them. The **Vulnerability scan** is always visible.
- The title and the steps are shown in your language, even if the operation was started in another one.
- The operations are kept for 90 days by default ([Settings](parametres.md#taches-et-operations)).

| State | Meaning |
|---|---|
| In progress | Steps are running. |
| Action expected | A person must act. |
| OK | Everything succeeded. |
| Partial failures | Part of it failed. |
| With warnings | Nothing failed, but there is at least one warning. The reason is at the top of the operation's page. |
| Error | Nothing succeeded. |
| Stopped | The operation was stopped on request. |
| Stopped by a restart | The API restarted: check the log. A maintenance can be **resumed** from its page. |

### Scheduled {#programmees}

[Scheduled](outils.md#programmer) maintenances and evacuations are edited and cancelled in the [action planner](outils.md#planificateur-dactions). A line at the top of **{app} operations** leads there. At the due time, they become operations like the others, and can no longer be edited or cancelled. If the launch is refused, the reason is shown in red.

### Proxmox tasks {#taches-proxmox}

![Tasks](../images/taches-en.png)

This tab shows the tasks of all the datacenters, including those started outside {app}. It is read again every 20 seconds.

- The **List** is filtered with its key figures and its [filters](navigation.md#listes-deroulantes-et-filtres), and exports as CSV. The **Timeline** shows one row per node over 1, 6 or 24 hours.
- A click on a row opens the sheet of the operation and the Proxmox log side by side. The log shows 5,000 lines at most.
- **Explain** (AI) sheds light on a finished task. On a VM, the AI can offer a solution to apply, with a confirmation and the arming ([details](sante.md)).
- **Stop** ends a running task, after a confirmation, with the “Stop tasks and operations” function.
- **Follow** (eye icon) adds to your tray a task started outside {app}. Nothing is written to Proxmox.
- The duration turns orange when a running task takes **longer than usual**: 150% of the median duration of the same tasks, adjustable, if there are at least 3 to compare.
- {app} keeps finished tasks with no limit by default ([settings](parametres.md#taches-et-operations)). **Show older tasks** loads the next ones. Proxmox deletes its old logs: the task then stays listed, without its log.
- For a VM under HA, the log shows the request, then the real migration. “Waiting for the HA manager” is shown until it starts.

### My actions {#mes-actions}

These are your operations started from {app}, with one row per number. Your operations on clients are there too. Search by VM name or by number (`compta2`, `26A-42`), then click to open.

### Conversations {#conversations}

Here you find your “Explain” requests to the AI and your “It doesn't work”. A row reopens the question, the solutions offered and the console of the target ([Health](sante.md)). Only you see them. They are erased after the set delay, or with **Delete** and **Delete all**.

## Audit log {#journal-daudit}

Open it when you are looking for the author of a change. The log (*Administration › Audit log*, `/audit`) keeps every action, **successful or not**: who, what, where, when and with what result. It also covers arming (never the code), consoles, access refusals, [clients](clients-admin.md#ce-qui-est-trace), the [lab](labo-admin.md#ce-qui-est-fait-dans-guacamole) and [ignored alerts](sante.md#ignorer-une-alerte).

![Audit log](../images/audit-en.png)

- Search for a name, a VM, an operation (`26A-42`) or a task (`UPID:`).
- Filter by user, period, module, action, type, datacenter (even deleted), **Role** given or removed, or **Origin** (screen, API/MCP key, MCP, system). **Failures only** and **Hide sign-ins** narrow the list further.
- A click on the **correlation** shows the whole chain of an action. A script can supply its own with the `X-Correlation-ID` header.
- The **eye** expands the details of a row: IP address, UPID, error and log of the task. An operation leads to its page.
- **Grouped** puts on one row the entries of a single read of the Logs page. **By time** shows one row per entry.
- `/audit?target=<key>` shows the history of a single setting.
- The details are in your language, except for old entries. The search, however, works on the French text.

Through the API, use `GET /api/audit`, `GET /api/jobs/history` and `GET /api/audit/datacenters`. A filter can be repeated (`modules=…&modules=…`).

## Bin {#corbeille}

A deleted wall, firewall profile, schedule, theme or probe goes to the bin (**Administration › Log › Bin**). You have 30 days by default to restore it (“Bin: duration” setting), then it erases itself.

- **Restore** puts the object back as it was. If its name was taken in the meantime, it comes back as “name (restored)”, or `name-restored` for a wall.
- A schedule comes back **disabled**, and enabling it runs it with your rights. A probe comes back **paused**. The display links of a wall stay revoked. A theme does not find the accounts that had chosen it.
- Restoring is impossible if the datacenter of the schedule or the client of the probe no longer exists, or if a theme with the same identifier already exists.
- **Wipe** on an item, or **Empty the bin**, is final. The name must be typed again. Emptying only erases what the list showed: an object deleted in the meantime stays.
- Everyone only sees what they may delete: walls and themes with “Settings”, firewall profiles with “Node maintenance” everywhere, schedules with “Node maintenance” on their datacenter, probes with “Integrations”.
- The bin icon at the top of the pages concerned opens the bin filtered on their type.

**Everything else is deleted for good**: API/MCP keys, SSH keys, passkeys, accounts, groups, roles, rights, anything that holds a secret (datacenters, PBS, connectors, webhooks) and Proxmox objects (VMs, storages, rules).

## Copy button {#bouton-copier}

A **Copy** button comes with the logs, commands, errors and details that you may want to paste into a ticket. It shows **Copied**. Over HTTP, the browser may refuse: {app} then asks you to select the text.

## CSV export of tables {#export-csv-des-tableaux}

Each table has a **CSV** button, which exports the rows **filtered, in the order shown**. The name of the file carries the date and the time.

- In English, the separator is a comma, with a decimal point. In French, it is `;`, for Excel in French. The file is in UTF-8 with a BOM.
- Cells that start with `=`, `+`, `-` or `@` are neutralised, so that Excel does not run them.
- The export of the audit log stops at the number of the “Audit log: entries exported at most” setting (10,000). Beyond it, only the most recent entries are exported, and the file says so on its first line. Each export is itself logged.
