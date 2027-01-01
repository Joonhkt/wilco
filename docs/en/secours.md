# Break-glass: reaching Proxmox without {app} {#secours}

This page is for the day {app} is stopped, broken or compromised. An administrator must then be able to **log in as root on every Proxmox node and every PBS**, and to **cut {app} off** without it. Prepare it in advance: part of it is filled in and tested before the outage.

## At a glance {#en-resume}

- **[Accesses](#qui-detient-quoi)**: write down where each password is and who holds it.
- **[Get in](#entrer)**: open Proxmox without {app}, even if the 2FA locks you out.
- **[Cut off](#couper)**: take {app}'s accounts and SSH key away, reversibly at first.
- **[Come back](#revenir)**: give {app} its accesses back, then check.
- **[Rehearse](#essai)**: replay the whole procedure on a test datacenter.

## Steps {#etapes}

Here is the order to follow in an emergency. Each step is detailed further down.

1. Open Proxmox without {app}: `https://<node>:8006`, realm **Linux PAM**, user `root`, password then TOTP code.
2. 2FA blocked: type a **recovery code** instead of the TOTP code ([if the 2FA blocks](#tfa-bloquee)).
3. A compromise: **disable the {app} accounts** on one node, then remove its SSH key, **before** investigating.
4. Danger over: re-enable the accounts and paste the key again, then check the *Connection test*.

## Good to know {#bon-a-savoir}

- Nothing running on Proxmox depends on {app}: VMs, HA, backups and Ceph carry on without it.
- {app} keeps neither the root password nor the recovery codes. Keep them elsewhere, with two people ([who holds what](#qui-detient-quoi)).
- Rehearse the cut-off and the return on a test datacenter, with the [test checklist](#essai).

## Who holds what {#qui-detient-quoi}

This table says where each access is and who holds it. Fill it in once, then review it whenever someone joins or leaves the team.

| What | Where it is | Who holds it | Checked on |
|---|---|---|---|
| `root@pam` password of each Proxmox cluster | Envelope or password vault **outside {app}** | At least two people | |
| `root@pam` password of each PBS (a PBS-only account) | Same | Same | |
| The 10 recovery codes of root's 2FA (shown **once** when set, [Health](sante.md) › “Set root's 2FA”) | Paper or safe, **offline** | At least two people | |
| Root's TOTP app (the seed) | Phone of the person who scanned the QR code | One person: the recovery codes cover its loss | |
| An administrator's **personal** SSH key, in `/root/.ssh/authorized_keys`, **unrestricted** (separate from {app}'s) | Administrator's workstation | Each administrator on call | |
| IPMI / iDRAC / iLO access of each node (address, account, password) | Password vault outside {app} (the connector keeps an encrypted copy, unusable without it) | At least two people | |
| {app}'s vault rescue code (shown **only once** when created, [{app} status](etat-wilco.md#code-de-secours-du-coffre)) | Paper or **offline** vault | At least two people | |
| Network path to the nodes and the IPMIs (VPN, jump host, management network) | Network documentation | Network team | |

If {app} is the only door to a piece of information, such as a node password, that information is lost the day {app} goes down. It must exist elsewhere.

### If the vault is lost {#coffre-perdu}

If you lose the connector volume, you lose {app}'s secrets and the audit chain key.

- **With the vault rescue code**, open [{app} status](etat-wilco.md#code-de-secours-du-coffre), then **Restore with the rescue code**. You must arm.
- A secret whose address has changed since the copy is not put back: the page names it, type it again.
- **Without that code**, every secret must be entered again: tokens, maintenance SSH key, cards, integrations. The audit lines from before the loss no longer verify.

## Getting in without {app} {#entrer}

Four doors lead to a node, from the simplest to the lowest level. None depends on {app}.

1. **Proxmox web interface**: open `https://<node>:8006`, realm **Linux PAM**, user `root`. Type the password, then the TOTP code or a recovery code. For a PBS, open `https://<pbs>:8007`, with the same realm and `root`.
2. **SSH**: run `ssh root@<node>` with your personal key, or with the password if `sshd` accepts it (`PermitRootLogin`). {app}'s key is no use here: it only opens its script.
3. **IPMI / iDRAC / iLO console**: open the node's virtual screen and log in as `root` with the password. This door works even if the node's network is down.
4. **Physical console**: plug a keyboard and a screen into the node.

From a node, `pvesh`, `pveum`, `qm`, `pct`, `ha-manager` and `ceph` do everything {app} does. On a PBS, use `proxmox-backup-manager` and `proxmox-backup-client`.

### If root's 2FA locks you out {#tfa-bloquee}

- **You have a recovery code**: it replaces the TOTP code. Each code works only once, so cross it out on the sheet.
- **You have neither code nor phone**, but SSH or IPMI access: on the node, `pveum user tfa list root@pam` gives the identifiers, and `pveum user tfa delete root@pam --id <id>` removes a factor.
- **Too many tries locked the account**: run `pveum user tfa unlock root@pam`.
- Once every factor is removed, root signs in with its password alone. Set the 2FA again the same day (Health › “Set root's 2FA”) and **write down the new codes**.

### If the cluster lost quorum {#sans-quorum}

Without quorum, `/etc/pve` is read-only. You can still sign in, but you can no longer change `authorized_keys`, the accounts or the tokens of the cluster.

- Restore quorum first, by powering the nodes back on ([Health](sante.md)).
- As a last resort, run `pvecm expected 1` on **one** node, do the cut-off, then power the others back on. Recheck these changes once quorum is back.

## What {app} holds on Proxmox {#ce-que-detient}

To cut {app} off, you need to know what it put there. The names are those of [First steps](premiers-pas.md) and of the [architecture](architecture.md#identites-proxmox). `{app-id}` is the installation identifier.

| What | Where | Used for |
|---|---|---|
| User `{app-id}@pve` and its token `{app-id}` | Proxmox VE (whole cluster) | Everything {app} reads and writes |
| User `wilco-provision@pve` and its token `provision` | Proxmox VE | Creating the accounts of the `wilco` realm |
| Users `<person>@wilco` (and `local~…@wilco`, `ldap~…@wilco`) and their tokens `!wilco`, `!auto` | Proxmox VE, `wilco` realm | One Proxmox identity per person |
| User `{app-id}@pbs` and its token `{app-id}` | Each PBS | Reading and operating the PBS |
| **Maintenance SSH key** (comment `wilco-maintenance`), line `restrict,pty,command="/usr/local/sbin/wilco-maint"` | `/root/.ssh/authorized_keys` of each node and PBS. On Proxmox VE this file is **shared by the cluster** (`/etc/pve/priv/authorized_keys`): one line for all nodes | Running the only commands of the signed script, **including a root shell** (`shell`, with a pseudo-terminal) |
| Script `/usr/local/sbin/wilco-maint` and folder `/etc/wilco-maint` | Each node and PBS | The commands the key may run; the state of the 2FA {app} set |

As long as the script is there, the SSH key is therefore equivalent to root access on the node. In a compromise, it is the first thing to remove.

## Cutting {app} off {#couper}

The cut-off has two levels: **reversible** first, because nothing is lost, then **permanent** if the compromise is confirmed. Cut off **before** investigating, and keep a root session open throughout. Before going permanent (step 3), keep the traces (step 4).

### 1. Disable the accounts (reversible) {#desactiver-les-comptes-reversible}

The accounts are shared by the cluster. As root, on **one** node only:

```sh
pveum user modify {app-id}@pve --enable 0
pveum user modify wilco-provision@pve --enable 0
pveum user list --output-format json | python3 -c 'import json, sys; print("\n".join(u["userid"] for u in json.load(sys.stdin) if u["userid"].endswith("@wilco")))' > /root/comptes-wilco.txt
xargs -r -n1 pveum user modify --enable 0 < /root/comptes-wilco.txt
```

A token of a disabled user is refused (401). {app} can no longer read or write, but its tokens keep their secret. To check, `pveum user list | grep -E '{app-id}@pve|wilco-provision|@wilco'` shows `0` in the *Enable* column.

Each **PBS** has its own account, to disable separately:

```sh
proxmox-backup-manager user update {app-id}@pbs --enable 0
```

### 2. Remove {app}'s SSH key (reversible, copy kept) {#retirer-la-cle-ssh-de}

The key file is shared by the cluster: do it on **one** node, then on **each PBS**. The `/etc/pve` file accepts neither `sed -i` nor `chmod`. You therefore write a copy next to it, then put it in place with `mv`.

```sh
ak=$(readlink -f /root/.ssh/authorized_keys)
cp "$ak" "$ak.avant-coupure-$(date +%Y%m%d-%H%M%S)"
grep -v -e 'command="/usr/local/sbin/wilco-maint"' "$ak" > "$ak.new" || true
mv "$ak.new" "$ak"
grep -c 'wilco-maint' "$ak"    # expected: 0
wc -l "$ak.avant-coupure-"* "$ak"   # expected: one line fewer (or more if the old key was set twice)
```

Your other keys stay untouched. On a host outside a cluster, the commands are the same: `ak` is then `/root/.ssh/authorized_keys`.

If the line cannot be removed everywhere right away, also block the script **on each node**, because it is not shared: `chmod 000 /usr/local/sbin/wilco-maint`. To undo: `chmod 755`.

### 3. Permanent (compromise confirmed) {#definitif-compromission-confirmee}

Only do this once the reversible cut-off is in place and the traces are kept. A removed secret **does not come back**: you will need a new token and must enter it again in {app}.

```sh
pveum user token remove {app-id}@pve {app-id}
pveum user token remove wilco-provision@pve provision
proxmox-backup-manager user delete-token {app-id}@pbs {app-id}    # on each PBS
```

- **People's tokens** (`<person>@wilco`): list them with `pveum user token list <user>`, then remove each one with `pveum user token remove <user> <token>`. You can also leave these users disabled.
- **Passwords**: change those of the IPMIs that {app} knew. Also change the root password if {app} ever received it, for example in the “Join” wizard.

### 4. Keep the traces {#garder-les-traces}

Copy these logs before cleaning up:

- **Proxmox tasks**: `/var/log/pve/tasks/` and `pvesh get /cluster/tasks`. The *User* column names {app}'s tokens.
- **SSH logins**: `journalctl -u ssh --since "<date>" | grep 'Accepted publickey'`. {app}'s key has the same fingerprint there as on its *Integrations* page.
- **The log of each PBS**.
- **{app}'s audit log**: it is **chained**, so any edited line breaks the chain ([Architecture](architecture.md)).

## Coming back {#revenir}

Follow these steps after a plain stop or breakdown, or once the compromise is ruled out.

1. **Re-enable the accounts**: `pveum user modify {app-id}@pve --enable 1`, the same for `wilco-provision@pve`, then `xargs -r -n1 pveum user modify --enable 1 < /root/comptes-wilco.txt`. On each PBS: `proxmox-backup-manager user update {app-id}@pbs --enable 1`.
2. **Put the SSH key back**: paste {app}'s install command again ([Integrations › Maintenance SSH key](integrations.md#cle-ssh-de-maintenance)). It adds the line if it is missing and leaves the others alone.
   - You can also restore the copy with `cp "$ak.avant-coupure-<date>" "$ak"`, which overwrites the changes made since.
   - If you had blocked the script, run `chmod 755 /usr/local/sbin/wilco-maint`.
3. **Recreate the tokens you removed permanently** with the commands in [First steps](premiers-pas.md) (`pveum user token add … --privsep 0`), then enter the secret again in *Administration › Datacenters and PBS*.
   - After a compromise, **also change {app}'s SSH key**, with the new install command on each node, and the `ENCRYPTION_MASTER_KEY` encryption key.
4. **Check**: the datacenter's *Connection test* is green and *Health* shows neither “token refused” nor “SSH key”. Try a read action, then read the audit log.

A production outside the stack has its own connector, which keeps its tokens in its vault ([Installation](installation.md#connecteur-distant)). Stopping it with `docker compose stop` cuts {app} off on that side, without touching Proxmox. Steps 1 and 2 of “Cutting off” cut off on the Proxmox side.

## Test checklist {#essai}

This checklist verifies that you know how to get in, cut off and come back. Run it **on a test datacenter, with a second person**, never in production.

- Replay it at least twice a year, and after each cluster or staff change.
- **Keep a root session open** from start to finish, and check the cut-off from a second one.
- Write the result in the report, further down.

| No. | Step | Expected result | Rollback |
|---|---|---|---|
| 0 | On a node: `pvecm status \| grep -i quorate`; `ls -l /root/.ssh/authorized_keys`; `grep -c wilco-maint /etc/pve/priv/authorized_keys` | `Quorate: Yes`; link to `/etc/pve/priv/authorized_keys`; 1 line (or 0 if the key is not set) | None (read) |
| 1 | Browser, `https://<node>:8006`, realm **Linux PAM**, `root`, password from the sheet, TOTP code from the phone | Signed in; the dashboard shows | Sign out |
| 2 | Same login with a **recovery code** from the sheet | Signed in; the code no longer works on a 2nd try | Cross the code out on the sheet; on the test datacenter, set a new 2FA and new codes if the stock runs low |
| 3 | `ssh -o PubkeyAuthentication=no root@<node>` (password) | Root shell, or a clean `sshd` refusal (then note “no SSH password”: door 3 or the personal key is enough) | `exit` |
| 4 | `ssh -i <personal key> root@<node>` | Root shell without a password | `exit` |
| 5 | Node's IPMI / iDRAC console, virtual screen, `root` login | Login prompt then root shell | Close the session, leave the IPMI |
| 6 | PBS: `https://<pbs>:8007` (realm **Linux PAM**) then `ssh root@<pbs>` | Signed in, datastores visible | Sign out |
| 7 | Stop {app}: `docker compose stop api web` (on its host); redo steps 1, 4 and 6 | All works; VMs and HA do not move | `docker compose start api web` |
| 8 | **Mechanism on a throwaway account**: `pveum user add secours-essai@pve && pveum user token add secours-essai@pve t --privsep 0` (note the secret), `pveum aclmod / -user secours-essai@pve -role PVEAuditor`, then `curl -sk -H "Authorization: PVEAPIToken=secours-essai@pve!t=<secret>" https://<node>:8006/api2/json/version` | Reply with the version (the token works); after `pveum user modify secours-essai@pve --enable 0`, **401**; after `--enable 1`, it works again | `pveum user token remove secours-essai@pve t && pveum user delete secours-essai@pve` |
| 9 | **Real reversible cut-off**: step 1 of “Cutting off” (`{app-id}@pve`, `wilco-provision@pve`, `@wilco`, PBS), {app} restarted | In {app}: the datacenter's *Connection test* fails (token refused), Health red; Proxmox carries on; `pveum user list` shows `0` | Step 1 of “Coming back”; *Connection test* green |
| 10 | **Key removal**: step 2 of “Cutting off” on one node, then `grep -c wilco-maint /etc/pve/priv/authorized_keys` on **another** node | `0` on both (shared file); the `.avant-coupure-…` copy exists; your keys are intact (`diff` shows only the removed line); in {app}, the SSH key test is refused; your steps 4 and 5 still work | Step 2 of “Coming back”; {app}'s SSH key test goes green again |
| 11 | Reread the output of step 10 | The `mv` gave no `Operation not permitted` or `Input/output error` (otherwise: quorum or method, see “If the cluster lost quorum”) | None |
| 12 | **Permanent** (test datacenter only): step 3 of “Cutting off” for `{app-id}@pve`, then a new token and the secret entered again in {app} (step 3 of “Coming back”) | After the cut-off, {app} is refused; after the new token, *Connection test* green | The new token **is** the way back; the old secret is lost by design |
| 13 | Read only: `pveum user tfa --help`, `pveum user tfa list root@pam`, `proxmox-backup-manager user --help` | The subcommands this page cites exist in your version (otherwise fix the page) | None |
| 14 | Put the test datacenter back as before: {app} started, accounts and key back, test token deleted | Test datacenter Health without a new alert; `ls /etc/pve/priv/authorized_keys.*`: decide which copies to keep | — |

Here is the report to copy, one per session:

| Date | Who | Steps done | Gaps | Page fixed? |
|---|---|---|---|---|
| | | | | |

If a step fails, **it is the procedure that is wrong**, not the test. Fix this page before relying on it on a day of outage.
