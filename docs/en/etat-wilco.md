# {app} status {#etat-de}

**Administration › {app} status** shows, on a diagram, the parts of {app} and the links between them. Infrastructure administrators see at a glance what is down, slow or close to its expiry. The page is read-only, apart from a few security actions.

![{app} status](../images/page-etat-wilco-en.png)

## At a glance {#en-resume}

- **[The diagram](#lire-le-schema)**: see the state, version and ping of each part.
- **[The connectors](#mettre-a-jour-un-connecteur)**: request their update in the next window.
- **[The core key](#changer-la-cle-du-coeur)**: change the key that signs the orders.
- **[The rescue code](#code-de-secours-du-coffre)**: be able to restore the vault if it is lost.
- **[The alerts](#alertes)**: understand each one and know what to check.
- **[The slow routes](#routes-les-plus-lentes)**: spot the API calls that drag.

## Steps {#etapes}

These steps go through the page, from top to bottom.

1. Open **Administration › {app} status**: the application address and the alerts are at the top.

   ![Address and alerts](../images/etat-wilco-1-en.png)

2. Read the diagram: the **Core** in the middle, the **Database**, the **Admins**, then the connectors. The lines say the state of the link.

   ![Diagram of the parts](../images/etat-wilco-2-en.png)

3. Click a part: its panel shows the state, version, uptime, ping and certificate expiry.
4. To change the key that signs the orders, click **Change the key** in the core's panel.

   ![Change the core key](../images/etat-wilco-3-en.png)

5. Scroll down: **Slowest routes** shows the 10 slowest API calls since the start.

   ![Slowest routes](../images/etat-wilco-4-en.png)

## Good to know {#bon-a-savoir}

- The page refreshes on its own. **Retry** only rereads the state.
- You can act on four things here: the address, a connector update, the core key and the vault rescue code.

## Reading the diagram {#lire-le-schema}

Each part has its place on the diagram, and the colour of the line says whether its link is fine.

- The **Core** is in the middle, the **Database** (PostgreSQL) on the right and the **Admins** on the left, with their number of sessions. Their browsers come in over HTTPS (443).
- The **connectors** are at the bottom. They are proxies placed in front of Proxmox, not part of the core. The **local connector** ships with the {app} stack. Remote connectors open the connection to the core themselves (7424, mTLS).
- The **Portal** is above, in the DMZ, if it is configured. The core pushes the clients' view to it (7424, mTLS), and the portal opens nothing inward.
- A solid line in the **theme colour** is normal, an **orange** line is slow (above the set threshold), a **dashed red** line with a cross is cut. Dots move in the direction of the connection.

The **address** of the application is at the top of the page, or “not set”. If you manage the settings, a button leads to [Settings › Security](parametres.md) to change it.

### Updating a remote connector {#mettre-a-jour-un-connecteur}

- Its panel shows its maintenance **Window** (“none” otherwise), the requested **Update** and the result of the **Last update**.
- **Update in the next window** appears when the connector does not have the core's version and no request is waiting. The confirmation asks for the arming of each datacenter of the connector.
- The connector only takes a signed image, never an older version. If it stays silent after the switch, it goes back to the previous version ([installation](installation.md#connecteur-maj)).

### Changing the core key {#changer-la-cle-du-coeur}

The core key signs the orders sent to the connectors. You must be able to manage the settings to change it.

- The window shows the current key and the connectors that receive the new one: right away if they are connected, on connection otherwise. With no linked production, only the core changes its key.
- The old key stays accepted for 24 h by default (`securite.zone.cle-coeur-recouvrement`, from 1 to 168 h). Orders in progress therefore finish without a cut.
- **Sign with my passkey** makes the change with an administrator passkey, without arming.
- If passkeys are off on this server, the button becomes **Change the key** and asks for the arming of a datacenter.
- If passkeys are on, arming does not replace them. You then need the address of {app} in Settings › Security and an active passkey in My account › Passkeys, otherwise the button stays greyed out.

### Vault rescue code {#code-de-secours-du-coffre}

The vault (connector volume) keeps {app}'s secrets and the key that signs the audit chain. If it is lost, only a rescue code can bring them back. As long as no code exists, [Health](sante.md) reports it.

- **Create a rescue code** is reserved for infra admins and asks for the arming of production. An encrypted copy of the secrets and the key is kept in {app}'s database. It is refreshed on its own while the vault is there (*Vault rescue code: copy refreshed*, [Settings](parametres.md)).
- The code (25 characters, 5 groups) is shown **only once**, and {app} does not keep it anywhere. Keep it outside {app}, held by two people ([Break-glass](secours.md#qui-detient-quoi)).
- A new code replaces the old one, which no longer opens anything. A secret the vault has lost stays in the copy. If the vault can no longer open the previous copy, the new code is refused and the absent secrets are named: restore with the previous code, or tick that you accept to lose them.
- **Restore with the rescue code** puts back into the vault the secrets it lacks and the audit chain key. A secret entered again since the loss is kept.
- The copy remembers the address each secret was used for. If it has changed since, that secret is set aside and named: type it again.
- The account creation token is not in the copy: enter it again after a restore ([Architecture](architecture.md)).
- After the restore, the **Audit key changed or rows edited** alert clears for the lines from before the loss. Those written between the loss and the restore stay signed by another key.
- After 5 wrong codes (*tries before lock-out*), the restore is blocked for 15 min (*lock-out duration*). Creating and restoring are audited, never the code.

## Alerts {#alertes}

The alerts at the top of the page are also points of [Health](sante.md#wilco-lui-meme). Here is what each one means, and what to check.

### Production without isolation {#prod-sans-isolement}

A **Production** datacenter is served by the connector shipped with the stack, in the same VM as the core. A core flaw then reaches the production access.

To isolate it, run the `wilco-connecteur` image in its own VM, in the production zone. It opens the tunnel to the core, with no inbound port.

### Silent connector {#connecteur-muet}

A connector's tunnel has been down for more than 2 min (default threshold): no write goes to its datacenters. Check the connector VM, port 7424 and its certificate, then click **Retry**.

### Silent portal {#portail-muet}

No exchange with the portal has succeeded for more than 5 min (default threshold). Clients still see the last view received, which ages. Check the portal VM, the link and its certificate, then click **Retry**.

### Link certificates {#certificats-des-liens}

A connector or portal certificate expires in less than 14 days (adjustable threshold). The link will close at expiry: before that date, renew the connector's certificate (same enrolment) or the portal's.

### Audit chain broken {#chaine-d-audit-rompue}

Each audit log line carries the fingerprint of the previous one. A line modified, deleted or added outside the log therefore breaks the chain. The check reads the whole log, at most every 10 minutes.

- The page lists each break with its table, line, date and kind. It shows 200 at most (*Audit log: chain breaks listed*, [Settings](parametres.md)). Open the [audit log](taches-audit.md) at those places.
- **Audit key changed or rows edited** is a separate alert, for lines signed before any line verified by the current key. The key was lost or replaced in the vault, or lines were edited: the two causes cannot be told apart. {app} starts anyway.
- A rollback to a version without an audit chain leaves lines without a fingerprint. The break stays until an admin requests the resume with `POST api/audit/chaine/reprise`, which is audited.
- Lines erased at the end of the log count too, even if other lines have been written since. The break stays until the same resume request.
- Replacing [the whole database](configuration.md#base-complete) from {app} is not a break: the chain goes on from the last line of the file.

### Audit line not written {#ligne-d-audit-non-ecrite}

The database refused a line of the audit log: an action was done without leaving a trace. The alert gives the date of the last one. See the technical log (database, database accounts), then request the resume with `POST api/audit/chaine/reprise`. A restart also clears the alert.

## Slowest routes {#routes-les-plus-lentes}

This table below the diagram helps you find what slows {app} down. It gives the 10 slowest API routes since startup, with the number of samples, the median (p50) and the p95.

- A route appears from 5 samples. Connections that last the whole session (the hub) are not included.
- You see the route template, never the real address or a VM name.

## Settings {#reglages}

The alert thresholds and the pace of the page are set in [Settings](parametres.md) › Security: “Connector silent after”, “Portal silent after”, “Slow link above”, “Link certificate: alert below”, “Audit chain check” and “Status page refresh”.
