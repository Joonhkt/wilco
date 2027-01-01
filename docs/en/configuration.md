# Export and import the configuration {#exporter-et-importer-la-configuration}

A `.zip` file can hold the whole configuration of {app}. It is used to put it back after an incident, or to prepare another {app} without typing everything again. The **Administration › Export / Import** page is for the administrator only.

![Export and import the configuration](../images/page-configuration-en.png)

## At a glance {#en-resume}

- **[Export](#exporter)**: choose what the file carries, with or without the secrets.
- **[Import](#importer)**: check a file, then merge or replace part by part.
- **[Full database](#base-complete)**: restore {app} identically, audit log and accounts included.
- **[Demo](#demo)**: load the demo data.

## Export {#exporter}

You choose the parts to take and what happens to the secrets. The export changes nothing.

1. Open **Administration › Export / Import**: the **Export the configuration** card is on the left.

   ![Export / Import](../images/configuration-1-en.png)

2. Click **Export**, then tick the parts you want (**Settings**, **Datacenters and PBS**, **Rights and groups**, **Themes and brand**, **Schedules**, **Firewall profiles**, **Integrations and SSH keys**, **Full database**).

   ![Parts to export](../images/configuration-2-en.png)

3. Choose the secrets: **Excluded** (the file holds none) or **Encrypted with an export password**.

   ![Secrets excluded or encrypted](../images/configuration-3-en.png)

4. Click **Export**: the `wilco-config-<date>.zip` file downloads (`manifeste.json` and one JSON per part).

### What each part contains {#export-parties}

- **Rights and groups** also carries the object groups.
- **Datacenters and PBS** also carries the Docker hosts: address, account, stacks folder and pinned host key.
- **Integrations and SSH keys** brings together mail, Teams, Odoo, the Clients connectors, the reverse proxy and the Docker and node SSH keys. Private SSH keys only leave encrypted.

### The secrets {#export-secrets}

- A secret is never written in clear: it is encrypted (AES-GCM, key derived from the password) or left out.
- With **Excluded**, datacenters and integrations must be reconnected after the import. SSH keys already in place are kept.
- With **Encrypted with an export password**, the password has at least 8 characters (adjustable in the [Settings](parametres.md)). It is never stored: **once lost, it cannot be recovered**.
- This choice also needs the **Permissions and accounts** function and every datacenter armed, in the same window.

## Import {#importer}

An import always starts with a check: you see what will change before you decide. The file is applied in full, or not at all.

1. Click **Import** then **Browse**, and choose the file: it is checked part by part, nothing changes.
2. If the secrets are encrypted, type the export password, then click **Check**.
3. Each part says what it adds, replaces, leaves unchanged, removes or ignores: untick it to skip it, choose **Merge** or **Replace**.

   ![Checking the file](../images/configuration-4-en.png)

4. Arm every datacenter asked (in the window), then click **Import**: the ticked parts apply at once; if one fails, nothing changes.

### Merging or replacing {#import-modes}

- **Merge** adds and updates. An object group with the same name is matched, not added twice.
- **Replace** also removes what is not in the file. Your own account is always kept (its permissions are those of the file), and so is a datacenter that **Delete** refuses, such as that of the lab. The check names the linked rows a removal would erase.
- A datacenter or a PBS keeps its number. If another one already has it here, it gets the next free number and the check says so.
- A permission or a schedule of the file never takes the place of one that belongs to someone else, or of another schedule here: it is added.
- An imported setting carries the name of the person who imports it and the import date.
- A Docker host added, or whose address or fingerprint changes, waits for you to [tick its fingerprint](docker.md) before any action.
- A schedule added or changed arrives **switched off**, in the name of the person who imports: turn them on again one by one.
- An account disabled or removed by the file loses its API tokens and its passkey signatures, as from the **Permissions** page. A person who loses a permission through the file loses their passkey signatures.
- An administrator already here keeps their password and e-mail address: those of the file are ignored, and the check says so.

### Rights needed {#import-droits}

- Importing the rights needs the **Permissions and accounts** function.
- Importing the rights, the datacenters or the integrations needs every datacenter and every PBS armed.
- The export and the import are recorded in the audit log.
- The check is recorded too. It names the accounts, groups, roles and permissions that the file adds, changes or removes.
- Without the **Permissions and accounts** function or without arming, the check does not compare the secrets of the file with those kept here, and says so.

### Why an import is refused {#import-refus}

- The file gives or removes administration while another administrator exists: do it from the [Permissions](droits.md) page, where they confirm.
- No administrator could sign in any more after the import: for example **Replace** on the permissions with a file without secrets. Export with the secrets encrypted, or choose **Merge**.
- The file has not been checked, or something has changed since: the file, the configuration, the ticked parts or their mode. It then has to be checked again.
- The file comes from a newer version of {app}. An equal or older version is accepted.
- The file is over the maximum size (`securite.configuration.import-max`, [Settings](parametres.md)).
- The file would turn off production arming by passkey, or replaces the whole database while it is on: turn it off first in Settings, with your passkey ([My account](compte.md#passkeys)).
- The file would take a datacenter or a PBS out of production while arming by passkey is on: change its protection in its form first, with your passkey.
- A row is invalid: role with an unknown function, invalid HAProxy path, setting unknown or out of bounds, datacenter in http (outside the demo), unreadable row. The whole file is refused, and the check lists the errors together (`securite.configuration.erreurs-affichees`).

### When an address changes {#import-adresses}

A secret kept here never goes to an address it was not typed for. If the file changes the address, the account or the TLS check of a datacenter, a PBS, an integration or a setting with a secret (Loki, Prometheus, Grafana), the secret is erased. The check says so: type it again after the import.

### What is never imported {#import-jamais}

- The [application address](parametres.md#adresse-application) is not imported, because it changes the links in emails and the sign-in redirect addresses. The Settings part says so, with the **Set the address** button.
- An object group marked “repris” (taken over) in an old file is not imported, nor its objects, nor the rights given on it, because it would widen the rights. An object of a kind unknown here is not imported either. The check and the audit log name them: create them again by hand.

## Full database {#base-complete}

This option takes the whole PostgreSQL database, with the audit log, the tasks, the reports and the accounts. Choose it to move {app} or restore it identically, not to copy a few settings. In both directions, every datacenter must be armed.

- **Export**: tick **Full database**. Secrets are then always **encrypted with the export password**.
- **Import**: tick **Full database**, then type the confirmation code shown once the file has been checked. **The whole database is replaced** and everyone is signed out.
- Before the replacement, {app} backs up the database in the API data folder (`pre-import-<date>.dump.enc`, encrypted with the API key). If the import fails, it is put back on its own.
- The last 3 of these backups are kept for 30 days (`securite.configuration.sauvegardes-gardees`, `securite.configuration.sauvegardes-jours`).
- A file from an older version is migrated after the restore. A newer file is refused before anything is written.
- Only the **rows** of the file are taken, into the tables of {app}. Its functions, triggers and other objects are never run.
- The replacement is refused while a task is running or waiting: the message names them. A task “in progress” that comes from the file is marked interrupted.
- Nothing starts on its own with old dates. The scheduled actions of the file arrive switched off, the snapshots waiting for deletion are kept and the planned maintenances are cancelled. An expired lab environment keeps its grace period.
- A vault secret whose address is no longer the same in the file is erased: type it again.

## Demo {#demo}

To try {app} without Proxmox, the demo image imports the `wilco-demo.zip` package the first time it starts, if the database is empty. On a database without a datacenter, the green **Load the demo data** button of the page does the same thing, as a merge and without arming.
