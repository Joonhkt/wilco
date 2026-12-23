# Release notes

## 1.0.0-beta.3

#### Changes

##### Everywhere

- Tiles, cards and headers: consistent icon sizes.
- Clients space: hidden by default, to be shown in Settings.

##### Dashboard

- Datacenter map: larger node tiles.

##### Help

- Every page: shorter, with an introduction, a summary and the current screens.
- English help: screenshots in English.

##### Installation

- Demo: its own settings file, its own data, and an answer on this machine only.
- Images: local by default, no prefix to set.

#### Bug fixes

##### Installation

- Demo images: never written in the settings of a real installation any more, which they would have opened without sign-in.
- Remote connector: start commands corrected in the help.

##### Everywhere

- Number rows: wrongly tighter with the shipped theme.
- Number rows: the first tile no longer touches the edge.
- “…” menus: open next to their button, even with reduced motion.
- English: wrong or untranslated labels fixed.

##### Permissions

- Built-in roles: named in the language of the person, also in the bell.

##### Help

- “Getting started” tiles: no longer empty in English.

#### Known limits

- Client portal: in French only for now.

## 1.0.0-beta.2

Stabilisation and requests from the first review.

- App templates: templates defined in Tools (command line, file to download or file on the server), installed in a VM through the QEMU guest agent, on screen or by MCP; “Manage app templates” and “Install an app” permissions; single-use download link; parameters passed as read-only variables, values checked against a list of allowed characters; on a datacenter armed by passkey, installation on screen only, every command signed.
- Ceph: a single tile in Tools › Nodes, then the action; “Make room” (RBD trash, rebalancing, monitor compaction and logs, snapshots listed); take an OSD out or put it back, with the min_size guard of Health; “Ceph” menu on the node page.
- Tools: “Add a node” tile.
- Reverse proxy and Docker: write account installed through the QEMU guest agent (account and group created if needed); without the agent, a ready-to-paste command and “Check”.
- Health: warnings of the same type grouped with their count; “Maintenance of the whole datacenter” from a group; kernel purge that says what it did and what the system kept; node maintenance script flagged as needing an update by its fingerprint.
- Operations: hide an operation from “In progress” (PBS verifications hidden by default); wider “My tasks”, with “+ N more”.
- Vulnerabilities and Services: datacenter bar like Inventory (from two datacenters); Services by VM; banner for the machines awaiting a patch.
- Theme: typography and fonts in the theme zip, also on the portal.
- Windows: wider confirmations; CPU and RAM in a separate window; loading indicator after 1 s, waiting message after 5 s; reconnection with the page indicator.
- Notifications: backups with warnings in the bell; expiry of a permission request reported to the requester.
- Security: datacenter check before an in-place restore; MCP approval per tool; lab capacity without node details for those without infrastructure access; secrets never in the logs or the audit.
- Fixes: lab settings displayed immediately, Integrations loaded card by card, English texts and plurals, help aligned with the screens.

## 1.0.0-beta.1

- 1.0.0-beta.1: first public release.

The application help (features, installation, development) is in [`docs/`](docs/README.md).
