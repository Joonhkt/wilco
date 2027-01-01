# My account: language, identity, password, rights {#mon-compte-langue-identite-mot-de-passe-droits}

**My account** (`/account`) brings together everything that is personal to you in {app}. Here you will find your display preferences, your notifications, your SSH keys, your API keys and the ways to protect your sign-in.

![My account: language, identity, password, rights](../images/page-compte-en.png)

## At a glance {#en-resume}

- **[Identity](#identite)**: see your roles and rights, change your display name and verify your email address.
- **[Preferences](#preferences)**: choose your language, your theme and the display size.
- **[Notifications](#notifications)**: decide where each alert reaches you.
- **[SSH keys](#cles-ssh)**: save the ones that will be placed in your new VMs.
- **[API/MCP keys](#cles-api)**: connect a script or an assistant, with limited rights.
- **[Password](#changer-son-mot-de-passe) and [passkeys](#passkeys)**: protect your sign-in and the arming of productions.

## Steps {#etapes}

These steps go through the settings that are useful when you arrive. None is mandatory, and you can come back to them at any time.

1. Click your name, top right, then **Account settings**.

   ![The account menu](../images/navigation-5-en.png)

2. Under **My SSH keys**, paste your public key, then click **Add**. It will be checked by default in New VM.

   ![My SSH keys](../images/compte-6-en.png)

3. Under **Passkeys**, click **Add**, give it a name, then follow the browser ([details](#passkeys)).

4. Under **Where to receive each alert**, choose the bell, email, Teams or a webhook for each family of alerts.

   ![Notifications](../images/compte-5-en.png)

5. Under **Appearance**, click a theme, then set the **Display size**.

   ![Appearance](../images/compte-3-en.png)

6. Under **Preferences**, choose your **Language**. The page changes at once.

   ![Language](../images/compte-2-en.png)

7. Under **API/MCP keys**, enter a name, an expiry date and rights, then click **Create**. Copy the key: it is shown only once.

   ![API/MCP keys](../images/compte-7-en.png)

## Good to know {#bon-a-savoir}

- These choices apply to you only, and follow you on all your devices.
- With a local account, you change your password here ([rules](#changer-son-mot-de-passe)).
- A key never has more rights than you ([call the API with a key](#appeler-l-api)).
- An automation key can act on its own in production if you give it a [mandate](#mandat).

## The page {#la-page}

This section describes each block of the page: what it sets and what it changes for you.

### Identity and sign-in {#identite}

- The header shows your name, your username and the type of account: local, Entra ID, server configuration or Dev mode.
- **My permissions** lists your roles, then one tile per function with its scope. For an additional right, ask an administrator: it applies without signing in again ([Permissions](droits.md)).
- With a local account, you can change your **display name**. Only an administrator can change the username.
- The **email address** of a local account must be verified. **Send a code** sends you a code that is valid for 15 minutes and 5 tries. Until the address is verified, a banner reminds you without blocking anything. When it changes, the previous address receives an email.

### Appearance and preferences {#preferences}

- The **language** also applies to the emails you receive. If you have not chosen one, the language of the [Settings](parametres.md#interface) is used. Names of VMs, nodes and datacenters are not translated.
- Clicking a **theme** previews it, and **Apply this theme** saves it ([Themes](themes.md)).
- The **display size** goes from 90 to 120%. Consoles, terminals and the wall screen keep their own.
- The **bulk actions bar** can sit at the top or at the bottom of the page.
- **Snapshot before a package update** sets the initial state of the box in the update window. If you change the box when you start the update, your choice is remembered.
- **Operations hidden from “Ongoing”** lists the operations you no longer want to see go by. They stay in the Tasks page, and a failure is always shown ([details](taches-audit.md#masquer)).

### SSH keys {#cles-ssh}

- Your public keys are checked by default in [New VM](inventaire.md#nouvelle-vm), Clone and the [Lab](labo.md), next to the team's keys.
- An RSA key under 2,048 bits is refused, and so is a private key pasted by mistake.

### Notifications {#notifications}

- The grid has one row per family of alerts and one column per channel. Each change is saved at once.
- A greyed family is not open to you with your rights. A column greyed “to set up” is waiting for its destination.
- The **profile** mark shows a value that comes from your role, **mine** a value you changed. **Back to my profile's values** clears your choices ([default values](droits.md#notifications-par-defaut)).
- **My destinations** sets where messages go, and **Test** sends a trial message:
  - **Mail** uses the verified address of your account.
  - **Teams** finds you in Entra ID by your address. It needs the `TeamsActivity.Send` permission and the {app} Teams app installed for you.
  - **Webhook** accepts the JSON, Slack and Mattermost formats, on a public `https://` address. An internal host must be listed in the [allowed internal hosts](parametres.md#notifications). The address is encrypted: to change it, you have to type it again.

## API/MCP keys {#cles-api}

A key is used to call the API or to connect an assistant such as Claude Code ([{app} through Claude](labo-mcp.md)). It acts in your name. This section shows how to choose its rights, manage it and let it write in production.

### Choosing its rights {#droits-d-une-cle}

- **Read everything** is the default. **Write everything** covers what you can change. **Advanced** sets each area, then each tool.
- **Commands in a VM or CT** can only be chosen under **Advanced**. “Write everything” never includes it.
- **Where** limits the key to some of your object groups. A key limited this way has no access to PBS, clients, the audit log, settings or permissions.
- If you lose a right, your keys lose it too. With an Entra ID account, a key keeps the rights you had when it was created: give it a short lifetime.
- A break-glass account, or one from the server configuration, cannot have a key.

### Managing your keys {#gerer-ses-cles}

- The list shows when each key was created and last used, when it expires, and its calls in the last 24 hours.
- **Permissions** changes the rights of a key, **Renew** gives it a new secret and **Revoke** cuts it off. After a renewal, the old secret is refused at once. An operation started by a **revoked** key stops at its next write, but puts back what it had changed (`noout`, HA maintenance). A renewed or expired key lets the operation already started finish.

### Writing in production {#armement-d-une-cle}

- A key cannot arm a datacenter: it requests arming, and a person allows or refuses it.
- Only people whose arming covers every VM concerned can see the request. Without an answer within 10 minutes, it lapses.
- The approval covers that key and those actions only, for 15 minutes by default.
- In Teams, the card has **Allow** and **Refuse**. The button opens the request page, where you confirm, with your passkey if production arming by passkey is on: your phone must be able to reach it.
- Through the MCP server, the tool makes the request itself and returns the link to click ([Arming](labo-mcp.md#armement)). Through the API, use `POST /api/datacenters/{id}/arming-requests`, then read the answer with `GET …/arming-requests/{no.}`.

## Calling the API with a key {#appeler-l-api}

This section is for anyone writing a script: where the key is accepted from, what it cannot open, and an example call.

- **Allowed addresses** limits the key to IP addresses or networks (`10.0.0.0/8, 192.168.1.20`). Leave it empty to accept the key from anywhere.
- A key never opens a console, a Docker terminal or a node shell. It changes neither your account, your email address, your password nor your notification destinations.
- The API only trusts the `X-Forwarded-For` header when it comes from the interface, on the internal network of the stack. If you publish the API, put only the address of the interface in “Trusted proxies of the API” (`securite.proxys-de-confiance`, restart required).

```sh
# Read your keys (never their secret); WILCO_TOKEN = wlc_…
curl -s http://<serveur>:5078/api/me/tokens -H "Authorization: Bearer $WILCO_TOKEN"
# Answer: { "success": true, "data": { … } }; 401 if the key is unknown, expired, revoked or outside the allowed addresses
```

## A key's mandate {#mandat}

A mandate lets a key act **on its own** in production, without asking for approval again. This section shows how to give one, what limits it and what ends it.

1. Click **Give a mandate**, then choose the **actions**, the **object group** and the **duration** (30 days by default).
2. Check the summary, then type the **4-digit code** you received by email and in your bell. It covers that exact mandate, once.

- Actions that open root access (command, script, Docker files, application, cloud-init, password, restored file) are never part of a mandate, even an old one: a person approves them each time.
- A production armed by [passkey](#passkeys) accepts no mandate, and one already given arms nothing there.
- A mandate never goes beyond the rights of the key, nor beyond yours. A key cannot give itself a mandate.
- It ends if the key is revoked, renewed or narrowed, if you lose one of the rights involved, or if the group disappears. The reason is shown in red.
- **Withdraw** ends it at once, without a code, and cuts the action or the job that this mandate had already opened. A reminder arrives 3 days before the end, and **Renew** opens the window again, already filled in.
- If your arming does not cover the group, someone whose arming does can give the mandate from the page of the arming request.
- Every use is logged. **Latest uses** lists them, with a link to the audit log.

## Accounts concerned {#comptes-concernes}

Not all accounts are managed in the same place. This table tells you where to change your name or your password.

| Account | Where to manage it |
|---|---|
| Local account (Permissions page) | Here: name, email address and password. |
| Microsoft Entra ID | In your Microsoft account. |
| Configuration administrator (`LOCAL_ADMIN_USER`) | In the server's `.env` ([Installation](installation.md)). |
| Dev mode (demo) | Nothing to manage: the user is fixed, without a password. |

## First sign-in {#premiere-connexion}

This is what happens when an administrator has just created your local account. The administrator gives you a **temporary password**. When you first sign in, {app} asks you to choose your own before opening any other page. Nobody else knows it: what is logged under your name really comes from you.

## Changing your password {#changer-son-mot-de-passe}

With a local account, you can change your password here whenever you like. In the **Password** section, type the current one, then the new one twice. The rules get ticked as you type:

| Rule | Detail |
|---|---|
| Length | 12 to 200 characters. |
| Variety | 3 types among lowercase, uppercase, digits and symbols. A space counts as a symbol. |
| Username | The password does not contain it. |
| Novelty | It is different from the current one. |

A passphrase works well, for example `Blue horizon 2026 !`. After 5 wrong tries on the current password, the page is blocked for 5 minutes ([Settings](parametres.md)).

## Passkeys {#passkeys}

A passkey (Touch ID, Windows Hello, security key) replaces the 4-digit code to arm a production, if the **Production arming by passkey** setting is on. Test and lab do not change. This section explains what you sign and how to manage your passkeys.

- **What you sign**: the datacenter, the allowed actions, their number and the duration (30 minutes). Nothing else is allowed. A critical action, such as deleting a VM, is signed separately and works only once.
- **When you act**: the window says what will be signed. **Sign with my passkey** arms, then the action button acts. One signature covers 100 objects at most.
- **Consoles and files in production**: opening the screen or the terminal of a VM, or downloading the files of a backup, is signed too. The signature counts for that VM or those files, for 60 minutes ([adjustable](parametres.md)), and arms nothing. **Consoles and files in production: passkey** turns it off.
- **API/MCP key that writes**: sign its scope when you create it, once per production. Deleting a VM or removing a node is never part of it.
- **Request of an API/MCP key**: in production, **Allow** is also signed with your passkey. The signature counts for that request only.
- **New passkey**: it waits for an administrator to countersign it with their own. The very first administrator passkey works straight away.
- **Taking a datacenter or a PBS out of production**: with arming by passkey, saving its form is signed for this change only. Another signature is not enough, and an API key or a configuration import cannot do it.
- **Turning off arming by passkey**: an administrator signs with their passkey, for that one time. With no active administrator passkey, add one here first. An API key or a configuration import cannot turn it off.
- **Lost passkey**: add another one, which an administrator countersigns. If no administrator passkey can be used any more, or if {app} moves to another address, rename `passkeys.json` in the data folder of the server (`/app/data`): the next administrator passkey works straight away, and everyone adds theirs again.
- **Removing a passkey**: click the bin. The last active passkey cannot be removed. While arming by passkey is on, removing the one of another administrator (through the API) is signed with yours.
- **Address**: a passkey is bound to the HTTPS address of {app}. An IP address does not work.

In the demo, the passkey is simulated.

## “View as” {#voir-comme}

An administrator who “views as” you opens this page read-only. All action buttons are greyed out.
