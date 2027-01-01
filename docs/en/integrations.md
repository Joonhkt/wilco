# Integrations: notifications and connectors {#integrations-notifications-et-connecteurs}

*Administration › Integrations* links {app} to your other tools. An Infra admin sets up the **notifications** (mail, Teams, Odoo), the **Clients space connectors** (Semaphore, Guacamole, Uptime Kuma, Gatus), the maintenance SSH key and the sign-in with Entra ID.

**A channel that is not set up or is down never blocks anything**: the notification is noted in the log, and what triggered it carries on.

![Integrations: notifications and connectors](../images/page-integrations-en.png)

## At a glance {#en-resume}

- **[Mail](#regler-la-messagerie-smtp), [Teams](#regler-microsoft-teams) and [Odoo](#regler-odoo)**: send the notifications by email, to a channel or as a ticket.
- **[Webhooks](#webhooks-sortants)**: notify another system, with a signed delivery.
- **[Connectors](#connecteurs-de-lespace-clients)**: link Semaphore, Guacamole, Uptime Kuma, Gatus and Terrakube to the Clients space.
- **[Maintenance SSH key](#cle-ssh-de-maintenance)**: let {app} update and troubleshoot your nodes.
- **[Identities](#identites)**: sign in the team and the clients with Entra ID or another provider.
- **[Testing](#tester)**: check a setting without changing anything in the tool it targets.
- **[Log](#journal-des-notifications)**: find a delivery and the reason for a failure.

## Connect the mail server {#etapes}

Mail is the first service to connect, because almost all notifications go through it. These steps take you to the first email received.

1. Open **Administration › Integrations**: one tile per service, with its state, its switch, **Assistant** and **Test**.

   ![Email tile](../images/integrations-1-en.png)

2. On **Email**, click **Assistant**, then type the **SMTP server**, the **Encryption** and the **Port**.

   ![Assistant, Server step](../images/integrations-2-en.png)

3. Pass **Account** (empty: relay without authentication), then type the **Sender** and the **Email recipients**.

   ![Assistant, Sender step](../images/integrations-3-en.png)

4. Click **Send the test message**, then **Save and enable**.

   ![Assistant, Test step](../images/integrations-4-en.png)

5. Open the **Log** tab: every send is there, **Sent** or **Failed** with the reason.

   ![Notification log](../images/integrations-5-en.png)

## Good to know {#bon-a-savoir}

- **Teams** and **Odoo** are set up the same way, through their **Assistant**. **Test** never creates a ticket.
- Secrets are encrypted and never shown again. A secret left empty keeps the one saved.

## The page {#la-page}

The page has three tabs: **Settings**, **Log** and **Connectors**. It also shows the notification summary of the last 30 days.

- The colour of a **tile** gives the state of the service:
  - a green tick: it is configured;
  - red: the last test failed, or a secret must be entered again;
  - orange: the setup is incomplete;
  - dotted: the service was never set up, or it is disabled.
- **Assistant** sets up a service step by step and checks each step. It exists for mail, Teams, Odoo, Semaphore, Guacamole, Uptime Kuma and the registry import.
- **⋯ › Set up** opens all the fields in a single form.
- A link opens an assistant directly: `/integrations?assistant=smtp` (or `teams`, `odoo`, `semaphore`, `guacamole`, `kuma`, `registre`).

## What is sent, and when {#ce-qui-est-envoye-et-quand}

This is where you learn which messages {app} sends, through which channel, and in which language each person receives them.

| Message | Channels | Triggered by |
|---|---|---|
| **Request to the administrators** | Odoo ticket (if needed), email to the **email recipients**, Teams card | [Lab](labo.md) extension (with ticket); new critical [Health](sante.md) points (without ticket) |
| **Message to a person** | Email | Lab expiry reminders, answer to an extension, manual action expected by an operation |
| **Teams announcement** | Card in the channel | Lab reminders, if “Reminders also in Teams” |
| **Test message** | The channel tested | **Test** |

- The event **Fix released for a waiting vulnerability** sends one email per VM as soon as the fix is released. It is in the Security group, and on by default for email ([Vulnerabilities](rapports.md#failles)).
- The Odoo ticket is created first, so that the email and the card can mention its number.
- Messages carry the **Open in {app}** link if `PUBLIC_URL` is set.
- Each channel has **12 seconds** to answer.

### Language of messages {#langue-des-messages}

- An **email** is written in the language the recipient chose in [My account](compte.md). Without a choice, or for an address without an account, the default language is used ([Settings › Interface](parametres.md#interface)).
- When a message has several recipients, one email is sent per language.
- **Teams**, **Odoo** tickets and **webhooks** are shared: they always use the default language.

## Setting up mail (SMTP) {#regler-la-messagerie-smtp}

Here are all the fields of the form, then the cases that often keep an email from leaving or arriving.

| Field | Role |
|---|---|
| SMTP server | Host name or IP, without `smtp://` or port. |
| Encryption | **STARTTLS** (587), **SSL / TLS** (465) or **None** (internal relay, 25). |
| Port | Empty: the encryption's. |
| Username, password | Empty: relay without authentication. |
| Sender, name | The “From” (`wilco@example.com`, “{app}”). |
| Email recipients | 20 at most, one per line or separated by commas. |

- **Certificate**: the container must recognise the server's certificate. Otherwise, sending fails with “TLS negotiation impossible”.
- **Microsoft 365**: go through a relay, on port 25, with STARTTLS and without a username.
- **Application address**: if it is set neither in [Settings › Security](parametres.md#adresse-application) nor by `PUBLIC_URL`, emails go out without a link. The form, the test email and **Health** say so. Click **Set the address** to fix it.
- **Test mailbox**: with [Mailpit](https://mailpit.axllent.org) or MailHog, emails stay in the mailbox and none goes out. The tile and [Health](sante.md) say so, and **Open the mailbox** lets you read them. For real sending, set another server.
  - The mailbox is looked for on a private address. Its web interface is expected on port `notifications.boite-essai.port` (8025).

## Setting up Microsoft Teams {#regler-microsoft-teams}

Teams posts the messages of {app} in a channel, through a webhook that you create in Teams.

1. In Teams, open **•••** on the channel, then **Workflows** › “Post to a channel when a webhook request is received”.
2. Copy the URL given at the end, paste it into **Webhook URL**, then click **Test**.

This URL is a **secret**, because it is enough to post in the channel. It is encrypted and never shown again.

## Outgoing webhooks {#webhooks-sortants}

**Add a webhook**, under the channels, asks for a name, an address, a format (**JSON**, **Slack**, **Mattermost** or **GitLab trigger**) and an optional secret. Changing the address needs the secret typed again.

- The webhook becomes one more choice under **To**, in the Notification configuration. It receives the same text as the email, with a link to the object's page.
- These webhooks belong to the administrators. Everyone sets their own in [My account](compte.md).
- For a **GitLab trigger**, put the token and the branch in the address (`?token=…&ref=main`). The pipeline receives `WILCO_*` variables.
- The address and the secret are encrypted and never shown again. Left empty, they keep their saved value.
- **Send a test** uses what is typed in the form. **What is sent** shows the JSON body sent.
- A delivery is retried after a 5xx error or no answer, never after a 4xx refusal. The timeout, the retries and the pause are set in the [Settings](parametres.md). Each failure is noted in the log.

### Checking the signature {#verifier-la-signature}

With a secret, each delivery is signed. The receiver relies on these headers:

| Header | Content |
|---|---|
| `X-Wilco-Signature-V1` | `v1=<hex>`: HMAC-SHA256 of “timestamp.body”, computed with the secret. |
| `X-Wilco-Timestamp` | Time of the delivery, in Unix seconds (UTC). |
| `X-Wilco-Delivery` | Identifier of the delivery, the same on each retry. |
| `X-Wilco-Event` | The event. |

- The receiver joins `X-Wilco-Timestamp`, a dot and the body received as is. It computes the HMAC-SHA256 and compares it with `X-Wilco-Signature-V1`.
- It must reject a time that is too old and an identifier already received. Because the time is signed, a captured delivery cannot be replayed later.
- The old `X-Wilco-Signature` header (`sha256=`) does not sign the time. It is still sent but will be removed: move to `X-Wilco-Signature-V1`.

```sh
# Manual test: sign a body and send it the way {app} does
body='{"event":"backup-failed","title":"Backup failed: cob-db1"}'
ts=$(date +%s)
sig="v1=$(printf '%s.%s' "$ts" "$body" | openssl dgst -sha256 -hmac "$SECRET" | sed 's/^.* //')"
curl -s https://receiver.example/hook -H "Content-Type: application/json" -H "X-Wilco-Timestamp: $ts" -H "X-Wilco-Signature-V1: $sig" -d "$body"
```

```python
import hmac, hashlib, time
def signature_is_valid(secret: str, body: bytes, timestamp: str, header: str, max_skew: int = 300) -> bool:
    if abs(time.time() - int(timestamp)) > max_skew:
        return False
    expected = "v1=" + hmac.new(secret.encode(), timestamp.encode() + b"." + body, hashlib.sha256).hexdigest()
    return hmac.compare_digest(expected, header)
```

## Setting up Odoo {#regler-odoo}

With Odoo, a request made to the administrators becomes a helpdesk ticket. You need a technical account and its API key.

| Field | Role |
|---|---|
| Odoo URL | `https://example.odoo.com`, without `/web`. |
| Database | Name of the database. |
| Technical account username | Login of the account that creates the tickets (Helpdesk “User”). |
| API key | **Preferences › Account Security › New API Key**. |
| Ticket model | `helpdesk.ticket` by default. |
| Helpdesk team | `team_id` (optional). |
| Requester email field | `partner_email` by default. |

## Clients space connectors {#connecteurs-de-lespace-clients}

These connectors are used by the [Clients space](clients.md) and its [administration](clients-admin.md). The API calls them with a **service account**. The browser only reaches Guacamole, with the person's account.

- **URL**: give the address as the API reaches it, prefix included and without `/api`.
- **Do not verify the certificate**: keep this for the internal network. Adding the CA to the container is better.
- **Timeout**: each call has 10 seconds to answer.
- **Errors**: a connector that is not set up answers `CONNECTOR_NOT_CONFIGURED` (409). A connector that is unreachable or refuses answers `CONNECTOR_UNAVAILABLE` (502). A message or a log never contains a secret.

### Setting up Semaphore {#regler-semaphore}

| Field | Role |
|---|---|
| Semaphore URL | `https://semaphore.example.com`. |
| Default project | Number of the clients project (optional). |
| Address for the browser | Link on the client page, if different. |
| API token | Token of the service account. |

You need Semaphore 2.10 or above, and a service account that is **Manager of the clients project**.

- {app} **reads** the projects, the templates, the environments with their extra variables, the tasks and their logs. It never reads the secrets.
- {app} **writes** in three cases, always logged:
  - it starts or stops a task, with the variables of the client's environment;
  - it creates or updates a client's environment ([details](clients-admin.md#environnement-semaphore-dun-client));
  - it deletes the environment of an abandoned deployment ([details](clients-admin.md#reprendre-un-deploiement-en-echec)).

### Setting up Guacamole {#regler-guacamole}

| Field | Role |
|---|---|
| Guacamole URL | **With its path** (`https://outils.example.com/guacamole`). |
| Address for the browser | That of the “Open” links, if different. |
| Service account, password | Account of Guacamole's database, without two-factor authentication. |
| Data source | Empty: the account's (`mysql`, `postgresql`…). |

The service account **reads** the clients' connections. It only **writes** for the **lab RDP** ([details](labo-admin.md#rdp-navigateur)): one connection per VM, which only its owner can read. These writes are logged.

| What the application does | Right required from the service account (Guacamole 1.5) |
|---|---|
| Create a connection in the lab group | “Create new connections” and **edit** the group (simplest: create the `Labo` group with this account). |
| Update or delete the connection | Nothing more. |
| Give read access to the owner | “Administer system”, or the right on each account. |

**Test** only checks reading. To check writing, try the **RDP** button of a lab VM. The **Open** and **RDP** links carry no token.

### Setting up Uptime Kuma {#regler-uptime-kuma}

| Field | Role |
|---|---|
| Uptime Kuma URL | `https://status.example.com`, without `/status/…`. |
| Status pages | Identifiers of the pages read (`clients`), 10 at most. |
| Address for the browser | Link on the client page, if different. |

{app} reads the **published status pages**, without an account or a key, and writes nothing. A probe missing from these pages is not seen: publish a page with **one group per client**.

### Setting up Gatus {#regler-gatus}

Gatus watches the clients' probes. It runs wherever you like, and {app} works without it. Enter the address of its API: {app} reads the states and the 30-day availability from it.

- **Letting {app} write the probes**: give the Docker host, already connected, and the path of the `wilco.yaml` file. {app} puts one group per client in it and never touches the rest of your configuration. This write needs no arming and is audited. Without a location, the YAML is shown for you to copy.
- **Secrets**: none is written to the file. The Teams webhook, the webhook and the SSH passwords are `${WILCO_...}` environment variables, to set on the Gatus side. Their list comes with the YAML.
- **Gatus unreachable**: Health says so, and nothing is blocked.

#### Probe types {#sondes-gatus}

You can watch HTTP(S), TCP, UDP, SCTP, ICMP, DNS, SSH, STARTTLS, TLS, gRPC or WebSocket, the expiration of a domain or a certificate, and external endpoints.

- Type the address without a scheme (`host:port`). {app} adds the Gatus one (`tcp://`, `sctp://`, `grpc://`, `wss://`…) and refuses a scheme of another type.
- **gRPC** uses the standard health check (`grpc.health.v1`, condition `[BODY].status == SERVING`). Tick “Encrypted server” for `grpcs://` and, if needed, “Do not verify the certificate”.
- **Domain expiration** is checked every 5 minutes or more: this is a Gatus limit.

#### Migrating and pausing {#migrer-et-mettre-en-pause}

- **Migrate Uptime Kuma to Gatus**, on the Uptime Kuma tile, copies its probes to Gatus, grouped by client. The client comes from the “client” tag or the group, and you can change it. Uptime Kuma is not modified, and probes with no equivalent stay there.
- **Pausing a probe** stops its checks and its alerts, for example before stopping, migrating or restoring a client VM. Click the pause icon in the list, or **Pause** in the Probes block of a VM page for all its probes. **Resume** starts them again.

### Setting up Terrakube {#regler-terrakube}

Terrakube keeps the clients' OpenTofu state. {app} reads it, and only writes the network of a client launched by [Compose an environment](clients-admin.md#composer-un-environnement).

1. Type the **Terrakube API address** (e.g. `https://api-terrakube.example.com`) and the **Token** (Terrakube › Settings › Tokens).
2. Click **Test**: the number of workspaces visible with this token is shown.

{app} only reads the VLANs, the pools and the machines of each state, never a secret. The token only goes to this address. The result shows in [Detected clients](clients-admin.md#clients-detectes), and the setting `clients.terrakube.cache` controls how often it is read again.

## Maintenance SSH key {#cle-ssh-de-maintenance}

The Proxmox API can neither update a node nor put it into HA maintenance. With this key, the [maintenance wizard](outils.md#maintenance-dun-noeud) does it. Without it, the wizard guides you to do it by hand. The key also reads the VMs' listening ports.

Everything is set up in the **Proxmox nodes** section:

1. Click **Create the key**. A single key serves the whole application.
2. Click **Copy the command**, then paste it **as root on each node and each PBS**. It installs the `/usr/local/sbin/wilco-maint` script and adds the key, **limited to this script**.
3. Click **Check**. {app} reads the state of the key and the script on all online nodes and PBS, without changing anything. Each machine has its line: *key in place*, *key missing*, *unreachable* or *old script: update it*.
4. Tick nodes or PBS, then click **Try**. The **host key fingerprint** is remembered, then required at each connection. If a node was reinstalled, click **Forget**, then **Try**.
5. Compare the fingerprint shown with the one the machine gives (`ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub`), then tick **Compared on …**. This is done once per machine. Until then, {app} reads it but changes nothing on it. An API key cannot tick it.

Each command that changes something goes through the **production lock** and is audited.

### What the script can do {#ordres-du-script}

**View the command** shows the whole script. If a node does not have the required version, the action answers “SSH key not ready”.

| Use | What limits it |
|---|---|
| Read the state of a node, update it, put it into HA maintenance | |
| Remove the lock left on a VM by a crashed backup or migration | Refused as long as the node has not been tried. |
| [Add a node](datacenters.md#ajouter-un-noeud) | Undoing only takes away what the script set. |
| [Remove a node](outils.md#retirer-un-noeud) from the cluster | The script acts from another node. |
| [Update the packages](fiche-vm.md#mettre-a-jour-les-paquets) of a VM or a container, with apt, dnf or Windows Update | The update carries on in the VM, without waiting. |
| Install the QEMU agent in new VMs | The storage chosen in the Settings must accept the “snippets” content (Proxmox › Datacenter › Storage › local › Content). |
| Repair Corosync, the QDevice, a ZFS pool or disk space from [Health](sante.md) | Only `__replicate_` snapshots can be deleted. |
| Create or delete an OSD, troubleshoot [Ceph](ceph.md#osd), [make room](ceph.md#faire-de-la-place) in it | A folder is set aside, never deleted. The old `ceph.conf` is kept in `/var/lib/ceph/wilco-ceph.conf.<date>`. An MDS does not hand over without a standby MDS. |
| Install the [Ceph](ceph.md) packages alone, read the disk wait times | A key tried on the node is needed. No service is restarted. |
| Purge old kernels | The running kernel, the newest one and the pinned one stay. A simulation first checks that nothing else goes. |
| Rename an ISO, or copy it to another storage | The copy is compared (sha256), and the script never deletes the original. |
| Create the folder of a “Directory” storage | Only under /mnt, /media, /srv, /data, /backup or /var/lib/vz. It is never deleted. |
| Change the features of an LXC container | Whitelist. An NFS or CIFS mount needs a privileged container. |
| Restart the services of a PBS | |
| Give the recovery codes of root@pam | They are returned only once. |
| Open the [root shell of a node](securite.md) | The order is signed and arming is checked again. The installation command must be pasted again once per cluster. |

### Keeping the script up to date {#script-a-jour}

- The script has its own version number, separate from that of {app}. **Update the script** installs the one that {app} contains, and {app} does so automatically before a command that changes something. A newer script is never rolled back.
- The tools missing on the node (iostat, traceroute) are then installed in the background.
- The very first script cannot update itself: paste the installation command again.
- A node's page, Health and the **Administration ▾** menu of a datacenter also open the [script window](datacenters.md#script-de-la-cle-ssh), for several nodes at once.

### Automatic update at startup {#mise-a-jour-au-demarrage}

Set `WILCO_SCRIPTS_AUTO=true` in the docker compose `.env` file (`false` by default). Shortly after each start, {app} then updates the scripts older than itself, one server at a time. The wait is set by *Server scripts: wait at startup* (60 s).

- **No arming is asked for**: the variable is the administrator's consent for this single action. It is audited under the *{app} (démarrage)* account.
- A server is skipped in these cases:
  - it is offline or in maintenance;
  - a job is running on its datacenter or its PBS;
  - its key was never accepted, or its script must be pasted again.
- The summary arrives in the admins' bell and names the servers that failed. The API log also notes it, on a `SCRIPTS-AUTO:` line.
- A datacenter served by a connector in its own VM refuses this action.

![The summary in the admins' bell](../images/integrations-6-en.png)

## Identities {#identites}

The **Identities** card sets how the team and the clients sign in. The “Entra ID and sign-in providers” link of [Settings › Security › Sign-in](parametres.md) also leads there. Secrets are encrypted and never shown again.

### Connecting Entra ID {#connecter-entra-id}

1. Check that {app} has an HTTPS address ([Settings › Security › Application address](parametres.md#adresse-application)). Otherwise, the window offers **Set the address**.
2. Click **Connect to Entra ID**, then type the code shown at Microsoft, with a tenant administrator account. {app} never sees the password.
3. Let {app} create the application, its permissions and its secret. The seven steps are ticked one by one, up to the **Sign-in test**.

- The sign-in page then offers “Sign in with your Entra ID account”.
- After an error, **Resume** restarts from the failed step and keeps the application already created. **Other account** is for an account that lacks the rights.
- The pill says **Connected**, **To resume** or **Not connected**. Once connected, the button becomes **Retry**.
- A return address registered at Microsoft and unknown to {app} is flagged in orange. {app} never removes it by itself: remove it at Microsoft if it is no longer used.

### Several installations on one tenant {#plusieurs-installations}

- The **Installation label** gives each installation its own Azure application. It is optional and has 20 characters at most: letters, digits and dashes.
- Without a label, the application is the one tagged `WilcoTeamSignIn`. With the label `lab`, it is `WilcoTeamSignIn-lab`. Its name in Azure does not change.
- To change the label, edit it then click **Retry**. {app} looks for or creates the new application, and leaves the old one untouched. A tenant administrator then gives consent once, at the **Permissions granted** step.

If the application already serves another {app} address, nothing is written at Microsoft and the window asks you what to do:

- **Create a separate application for this installation** is the recommended choice. A label is proposed from the address.
- **Share: add my address** keeps the same application for both installations.
- **Replace: remove the other installation's address** cuts off the other installation: it can no longer sign in with Entra ID. The window asks you to type its address again, and the action is audited.

[Health](sante.md) also reports a shared application, with **Set up**.

### Teams app {#appli-teams}

For {app} to send personal notifications in Teams ([My account](compte.md)), install its small app, once per tenant:

1. Click **Download the Teams app**, next to **Retry**. The button appears when Entra ID is connected, and the public https address must be set.
2. Upload the zip in **Teams admin center › Apps › Manage apps › Upload a custom app**.
3. Install it for the people concerned, through a **setup policy** (Apps › Setup policies) or one by one.

- If Entra ID was connected without the `TeamsActivity.Send` permission, click **Retry** once: it is requested and granted.
- If the app is missing for a person, **Test** says so.

### Other providers and directory {#autres-fournisseurs}

- **Enter manually** sets the same provider field by field.
- **Providers** (Beta) accepts Entra ID, Google, Keycloak, Authentik or another one, through **Add a provider**.
- Add the return address `/signin/callback` at the provider. A provider set up with the old address `/connexion/retour` still works. Add the new one there, then click **Switch to the English address**: the test is run again.
- **Directory** sets up and tests Active Directory (LDAP).

### Client directory {#annuaire-des-clients}

The client portal has its own Microsoft Entra External ID directory, separate from the team's. As long as it does not exist, the portal opens no real sign-in.

- **Connect to Entra ID** creates the directory and sets it up for the portal. **Resume the creation** continues an interrupted creation.
- The card shows the directory, the authority, the application ID and the secret's expiry date. **Renew the secret** creates a new one.
- The portal's state is **Real sign-in active** or **Real sign-in pending**. {app} retries every 2 seconds, and **Re-read the state** reads it right away.
- The addresses registered at Microsoft are the portal's `/signin-oidc` and `/signout-callback-oidc`.
- The settings are in [Settings › Security › Client portal](parametres.md) (`securite.portail.annuaire.*`). One of them sets the alert before the secret ends ([Health](sante.md)).

Each client has a local account in this directory, member of the `client-<name>` group that {app} maintains. Only that group opens that client in the portal. These accounts are managed from the [client page](clients.md#compte-du-portail).

{app} acts with your own Microsoft sign-in, kept in memory only. Your account must be able to manage the groups and users of the directory: Groups Administrator and User Administrator roles, or the account that created it.

## Reverse proxy {#reverse-proxy}

In the **Reverse proxy** section, **Add a proxy** connects Traefik through the URL of its API, or HAProxy over SSH. HAProxy uses the key above, on a read-only account. **Save** reads the proxy at once, and its sites show on the [Reverse proxy](reverse-proxy.md) page.

## Testing {#tester}

**Test** uses what is typed in the form, or the saved settings. An empty secret takes the saved one.

- **Mail**: a test email is sent, to you by default.
- **Teams**: a test card is posted.
- **Odoo**: the connection, the model and the fields are checked, **without creating anything**.
- **Semaphore**: the projects, the templates and the environments are read, and **nothing is started**.
- **Guacamole**: the connections and the groups are read, and **nothing is written**.
- **Uptime Kuma**: each page and its probes are read.
- **Webhook**: a test message is sent, signed if it has a secret.

Only a test of the saved settings counts as the **last test**. Changing a setting clears it, except for the email recipients and the sender name. Settings and tests are logged, never the secret.

## Notification log {#journal-des-notifications}

The log keeps each attempt, with its date, channel, recipient, subject, status, reference and author. You can filter it and open the details of a line. Through the API: `GET /api/notifications` and `GET /api/notifications/summary`.

| Status | Meaning |
|---|---|
| **Sent** | Accepted by the server. |
| **Failed** | Refusal or no answer; the error is kept. |
| **Channel inactive** | Not configured or disabled: nothing attempted. |

## Connectors tab {#onglet-connecteurs}

This **read-only** tab lets you check at a glance what {app} sees in your tools. It shows the templates, environments, their variables and the latest tasks of Semaphore, the connections and sessions of Guacamole, and the probes of Uptime Kuma.

## Security {#securite}

This section is for anyone who has to approve the installation: where the secrets are, what each access is worth, and what {app} can reach.

- **Secrets**: they are encrypted (AES-256-GCM, `ENCRYPTION_MASTER_KEY`) and never leave the API, not even in a log. If this key changes, the page asks you to enter them again.
- **Lab RDP**: a VM's password is kept in **its Guacamole connection**. It never appears in an answer, a log or the audit.
- **SSH key**: it only runs `wilco-maint`, but this script can replace itself. The key therefore amounts to root access: keep it for the application alone.
- **Outgoing addresses**: each connection to a webhook, a service, a datacenter or a PBS is checked again.
  - The loopback, link-local addresses and cloud metadata are refused (“Address refused”), and nothing is sent.
  - The private network stays allowed, for example a datacenter on 10.x or a neighbour container.
  - An OpenID provider must use https, except in the demo.
  - The API startup option `Wilco__Sortant__BouclageAutorise=true` allows the loopback ([Installation](installation.md)), but never for a personal webhook.
- **Firewall**: the `api` container must reach the SMTP server (25, 587, 465), Teams, Odoo, Semaphore, Guacamole and Uptime Kuma over HTTPS, and port 22 of the nodes.

## Demo {#demo}

In the demo, nothing goes to real services. Here is what replaces them and where to read what was sent.

- The channels target **fake services** (`fake-services`, `http://localhost:8090`: `/mail/messages`, `/teams/messages`, `/odoo/tickets`, `/webhook/messages`).
- The connectors target fake Semaphore, Guacamole and Uptime Kuma, which know the clients of the fake “Metz” cluster. Deploying or destroying a client there really creates or deletes its pool and VMs.
- The SSH key is simulated (`Wilco__SimulatedNodeShell`).
