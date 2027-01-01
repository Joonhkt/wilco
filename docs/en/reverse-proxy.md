# Reverse proxy

The **Reverse proxy** page answers a simple question: which server serves this site name? {app} reads the configuration of your Traefik and HAProxy proxies, and links each site to its VM. An administrator can also add, change or remove sites there, but {app} never touches a site written by hand.

![Reverse proxy](../images/page-reverse-proxy-en.png)

## At a glance {#en-resume}

- **[See the sites](#la-page)**: follow a site from its name to its VM and its application.
- **[Change a site](#modifier-un-site)**: add it, edit it or remove it, with a preview of the lines written.
- **[Connect a proxy](#donner-lacces)**: give {app} read-only access, or read and write access.
- **[Close Traefik's API](#api-ouverte)**: protect it when it answers the whole network.
- **[Declare a proxy](#declarer)**: add the one that {app} did not find by itself.

## See a proxy's sites {#la-page}

These steps show how to read the diagram of a proxy, then find a site in the list.

1. Open **Reverse proxy**, in the menu of the Infra space, under **Docker**.

2. Find the proxy frame: name, address, label (“public”, “internal”), domains served and read badge (**read through its API**, **read through SSH**).

   ![A proxy and its sites](../images/reverse-proxy-1-en.png)

3. Read each line: **site** → server **IP:port**, then the application. A click opens the details, with **Open the site** and **VM page**.

4. A group of one application (Terrakube, Bookstack…) folds with **Collapse** and unfolds with **+ n sites**.

5. For a table view, click **List**: search, **Proxy**, **Application** and **Certificate** filters, sort by column and **CSV** export.

   ![The List view](../images/reverse-proxy-4-en.png)

## Good to know {#bon-a-savoir}

- The last read is kept for 5 minutes. The button on the right reads everything again at once.
- A site served without TLS opens as `http://`, the others as `https://`.
- The *API open without a password* badge asks you to [close Traefik's API](#api-ouverte).
- An account limited to pools or VMs only sees the sites that lead to **its** VMs, without the proxy's address, domains or ports.

## Change a site {#modifier-un-site}

You can publish a VM under a site name without opening the proxy's configuration. You need the “Permissions and accounts” function on everything and a proxy that is **Read and written** ([Connect a proxy](#donner-lacces)).

1. Click **Add a site** in the proxy frame, or **⋯** › **Edit** / **Remove** at the end of a site.

2. Fill in the window: site name(s), destination server (a VM or CT of the inventory, or **Other address**) and its port, certificate, entry point (Traefik) or frontend (HAProxy), proxy middlewares (optional).

3. Click **See the preview** to read the exact lines of the file that change (green added, red removed). Passwords, accounts and keys are masked there.

4. Arm, then click **Add the site** (**Save**, **Remove the site**).

- A site written by hand stays read-only, and its **⋯** menu is greyed out.
- To change the site that {app} is opened by, the window asks you to type its name.
- If the file changed since the preview, nothing is written: preview again.
- Each change is written to the audit log.

### What is written on the proxy {#fichiers-ecrits}

- **Traefik**: each site has its own file, `wilco-site-<site>.yml`, in the folder of the `file` provider. {app} waits for Traefik to take the router, or to stop serving it after a removal. Otherwise, the new file is removed, or the previous one put back.
- **HAProxy**: the sites are blocks marked `# wilco begin <site>` … `# wilco end <site>` in `haproxy.cfg`. `haproxy -c` checks the file before any reload. {app} then makes sure that HAProxy runs with the new file. The previous one is kept in `haproxy.cfg.wilco-prev`, and put back otherwise.

### Several sites at once {#plusieurs-sites}

In the **List** view, tick sites written by {app}, then click **Change the target** (same IP:port for all) or **Remove**. The other names of a site are ticked with it. There is a single window and a single arming.

- With **Traefik**, a refused site is put back as it was and the others stay changed. The window says which one.
- With **HAProxy**, it is all or nothing.

### Prepare the proxy server {#ecriture-acces}

**Connect** › **Read and write** prepares everything. This part explains what is installed, for anyone who has to check it or fix a refusal.

{app} connects over SSH with its key, on the write account (`wilco` by default). Its only sudo rule allows one root script:

```
wilco ALL=(root) NOPASSWD: /usr/local/lib/wilco/proxy-<tag>
```

- The **tag** (12 hex digits) is specific to each {app} instance. Its key, its script and its `/etc/sudoers.d/wilco-proxy-<tag>` file never touch those of another instance.
- The script only accepts to read, write and remove the sites of {app}. The proxy's paths are written in it.
- The **key** only gives access to this script, without a shell or port forwarding. Its line in `authorized_keys` starts with `restrict,command="/usr/local/lib/wilco/proxy-<tag> gate"`.
- **The proxy folder** and its parents must be owned by root, not writable by group or others (`chown root:root`, `chmod 755`). This is checked at installation and on every write.
- **Traefik**: its API must answer {app}. Its static configuration must be in YAML and contain `providers.file.directory`, a folder under `/etc/traefik/`. TOML is not supported. If this folder changes, run **Connect** again.
- **HAProxy**: the script only writes the lines of the {app} sites, after the hand-written `use_backend` lines. It refuses to touch or move the other lines.
- **Connection made by an old version of {app}**: reading goes on.
  - **HAProxy**: writing waits until you run **Connect** › **Read and write** again.
  - **Traefik**: writing goes on. To limit the key, use **Remove write access**, then **Read and write**.
  - If you do it by hand, replace the script **before** the line of the key: the old script would refuse everything.

When the script refuses, nothing is changed and the code says why:

| Code | Reason |
|---|---|
| 2, 13 | The script does not know this order: run **Connect** again. |
| 4 | `haproxy.cfg` is a link, is not owned by root, or is writable by group or others. |
| 8 | The file exceeds the “Reverse proxy: size of a written file” setting. |
| 9 | A line does not come from {app} or is out of its place, the name is already served by a hand-written line, or the address is forbidden (loopback, link-local, multicast). |
| 10 | The configuration changed in the meantime: read it again. |
| 11 | Another write is running: try again. |
| 12 | HAProxy is stopped: start it first. |
| 48 | At installation, the proxy folder is not closed as required. |

**Protect the {app} key like an administration access to the proxy.** The write account can route any traffic, and writing `haproxy.cfg` amounts to full power on that server. Keep this account for {app} only.

- With HAProxy, a name served only by `default_backend` can be taken by an {app} site.
- With Traefik, the script does not filter the YAML of a site.

The old `/etc/sudoers.d/wilco-proxy` file, shared by all instances, is no longer used. Delete it by hand once every instance is connected again.

## Connect a proxy {#donner-lacces}

This is where you give {app} access to a proxy, or reduce it. The frame of each proxy shows its level: **Read**, **Read and written**, or **Not read** with the reason.

1. Click **Connect** in the proxy frame (or on its row, **List** view).

2. Choose **Read-only** or **Read and write**. Writing requires the “Permissions and accounts” function on everything.

3. In **Deposit the key**, choose **Automatic** or **Manual**, then start with the button next to **Close**.

### Automatic or manual {#deposer-la-cle}

- **Automatic** runs the script as root through the QEMU agent, with the arming of the datacenter. The proxy must be a running Linux VM, with `sudo`, in a managed datacenter. You also need “VM command” on this VM.
- **Manual** gives the same script, to paste as root on the server, then **Check**. {app} changes nothing itself, so no arming is asked for. It is the only choice for a container, or when the agent does not answer.
- The script contains no secret and is safe to run again. **View the script** shows exactly what will run.
- {app} checks that the address is still that of this VM. If several VMs have the same address, the automatic mode is refused (“ambiguous address”).
- Each connection is written to the audit log, whether it succeeds or not.
- The server's host key is remembered at the first read, then required.

### What each level installs {#niveaux}

- **Read-only, HAProxy**: {app} reads `haproxy.cfg` over SSH through the `wilco-ro` account, created if missing. Its key only allows this read. The file must be a `.cfg` under `/etc/haproxy/`, and this account must differ from the write account. The `acl` package is installed if needed.
- **Read-only, Traefik**: there is nothing to install, {app} reads its API.
  - If the API does not answer, open it [by hand](#api-ouverte): {app} never touches the static configuration.
  - If it asks for an account, create a read account in Traefik (basicAuth), then save it in [the proxy declaration](#declarer).
- **Read and write**: {app} adds the write account, its key and its sudo rule, then tries reading and writing, and checks that each key refuses any other order. Another instance that used an old `wilco-maintenance` key must run **Connect** again.
- **Remove write access**: this action shows when you choose **Read-only** on a **Read and written** proxy. It removes the sudo rule, the script and the keys of this instance. The account and its other keys stay.

If the window of a site is refused by the account, it also offers **Install the write account**.

### What is read in HAProxy {#lecture-haproxy}

{app} reads the `frontend` and `listen` sections (`acl … hdr(host)` or SNI, `use_backend … if`, `default_backend`) and the `server ip:port` lines. An `unless` condition or a map file (`-f`, `map`) gives no site.

## Close Traefik's API {#api-ouverte}

Traefik started with `--api.insecure=true` (or `api: insecure: true`) opens its API and dashboard to the whole network, port 8080, without a password. These steps protect it without cutting off reading by {app}.

1. Remove `api.insecure` from Traefik's configuration, then restart it.

2. Serve the API through a router of the dynamic file: service `api@internal`, entry point `websecure`, `basicAuth` middleware (users created with `htpasswd -nb name password`).

3. In **Integrations** › Reverse proxy, set this router's address (`https://traefik.example.com`) and the API account.

The badge and the Health point disappear at the next read.

## Declare a proxy {#declarer}

{app} declares by itself every VM whose [services](rapports.md#services) show Traefik or HAProxy. Declare the others by hand.

1. Open **Administration** › **Integrations** › **Reverse proxy**, then **Add a proxy** (or **Edit**).

2. Choose the type and fill it in:

| Type | Address | Account |
|---|---|---|
| Traefik | URL of its API (`http://192.0.2.10:8080`) | optional (basic authentication), password encrypted, never shown again |
| HAProxy | SSH host (`192.0.2.20`), port 22 by default | read-only account (`wilco-ro`), file read: a `.cfg` file under `/etc/haproxy/` (`/etc/haproxy/haproxy.cfg`) |

3. Click **Save**: the proxy is read at once and the window says whether it is readable.

- Each addition, change or removal is written to the audit log.
- A proxy that you delete is never declared again by itself.

## Settings {#parametres}

These settings are in the [Settings](parametres.md) page. The default values suit most installations.

| Setting | Default | Effect |
|---|---|---|
| Reverse proxy: read kept | 300 s | Last read shown before the proxies are read again. |
| Reverse proxy: read timeout | 15 s | Beyond it, the proxy is said unreadable. |
| Reverse proxy: port probe | 2 s | Probe of ports 80 and 443 of an unreadable proxy. |
| Reverse proxy: addresses never declared automatically | (empty) | Addresses detection ignores; a deleted proxy is added to it. |
| Reverse proxy: groups collapsed above | 12 | Beyond it, the sites of one application fold into a single line. |
| Reverse proxy: write account | `wilco` | SSH account that writes the sites; empty: changes off. |
| Reverse proxy: Traefik configuration | /etc/traefik/traefik.yml | Static file read to find the folder of files: a `.yml` or `.yaml` under `/etc/traefik/`. |
| Reverse proxy: wait after a change | 20 s | Wait for the router after writing, or for its end after a removal; beyond it, the previous file is put back. |
| Reverse proxy: size of a written file | 1024 KB | Beyond it, the script refuses to write; taken into account at the next **Connect**. |
