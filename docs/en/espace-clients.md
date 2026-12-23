# The Clients space {#lespace-clients}

The Clients space is for monitoring and troubleshooting hosted clients, without going through the infrastructure. It is hidden by default: an administrator shows it with “Clients space” ([Settings](parametres.md)).

## Getting started {#par-ou-commencer}

Start from the list of your clients, then open the page of the one that has an issue.

1. Open **Clients** in the sidebar: **Home** shows the key figures, then the list of your clients ([details](clients.md#laccueil)).

   ![Clients space home](../images/espace-clients-1-en.png)

2. Read the list: those with an issue come first, with their **Alerts**; the **Alerts** filter keeps only them ([details](clients.md#laccueil)). Click a client to open its page.

   ![Client list](../images/espace-clients-2-en.png)

3. On the page, the red banner says what is wrong; the big buttons act on the client, according to your rights ([details](clients.md#la-fiche-dun-client)).

   ![A client's page](../images/espace-clients-3-en.png)

4. Open **Checks**: access chain, availability, volumes, backups ([details](clients.md#controles)).

   ![Checks](../images/espace-clients-4-en.png)

5. Open **Operations**: the catalog operations, followed live ([details](clients.md#operations)).

   ![Operations](../images/espace-clients-5-en.png)

6. Open **History**: who did what, and when ([details](clients.md#historique)).

   ![History](../images/espace-clients-6-en.png)

7. In the **⋯** menu, **Reproduce in the lab** opens a test environment with the client's version ([details](clients.md#reproduire-au-labo)).

   ![Page menu](../images/espace-clients-7-en.png)

## Good to know {#bon-a-savoir}

- A service that is not set up (Semaphore, Guacamole, Uptime Kuma) blocks nothing. The page says so.
- Opening a page calls no service. **Verify all** runs the checks again.
- Under the overview contacts, the **Portal** line gives the client's account for the portal ([details](clients.md#compte-du-portail)).
- The [Clients space guide](clients.md) covers everything step by step.

## Who it is for {#a-qui-il-sert}

These built-in roles open the space, with more or fewer actions.

| Role | What they do |
|---|---|
| Customer support | Their clients: Guacamole, start or stop a VM, restart a service, reproduce in the lab. |
| Client operator | All their clients, updates, **deployment**, **destruction**, **registry** and **operations catalog**. |
| Infra admin | Everything. |

Everyone sees **only their clients**: all of them, those of one datacenter, a single client or one VM. This is set on the Permissions page ([details](clients-admin.md#droits-par-client)).

## The Clients space's words {#les-mots-de-lespace-clients}

This vocabulary is the one used on the screens and in the rest of the help.

| Word | What it is |
|---|---|
| Client | A **registry** entry, linked to its Proxmox **pool** and its datacenter. |
| Code | The short identifier (`acme`), often the pool name: rights and addresses (`/clients/acme`). |
| Registry | The list of clients, imported from Semaphore or from the pools, or taken over from the VLANs ([Detected clients](clients-admin.md#clients-detectes)). |
| Alert | VM stopped, backup missing or old, Uptime Kuma probe down. |
| Last update | The last successful update (Semaphore update templates). |
| Arm | Production: before an action on a VM, you arm the datacenter (code, logged). |
| Operation | A Semaphore template from the catalog, followed live. |
| Levels 1 and 2 | Big buttons: level 1 (“Operate the clients”: restart the application, the VPN, check everything), level 2 (“Update the clients”: restart, stop, start, update the client's application). |
| Checks | VPN, services, certificate, volumes, backups, restore, firewall rules, version: read in the background every 30 min ([details](clients.md#verifications)). |
