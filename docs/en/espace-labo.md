# The Lab space {#lespace-labo}

The lab gives you test environments ready in a few minutes, which you create yourself, with no ticket. Each one keeps a **clean state**: you can always go back to the starting point.

## Getting started {#par-ou-commencer}

From creation to reset, here is the path of an environment.

1. **My lab**: your quota and your environments ([details](labo.md#mon-labo)).
2. **New environment**: what, a size, a name, a duration ([steps](labo.md#etapes)).
3. Connect: the **ssh** command to copy (Linux), or **RDP** and **Password** (Windows) ([details](labo.md#se-connecter)).
4. Before a risky test, a **personal snapshot**; afterwards, **go back to the clean state** ([details](labo.md#snapshots-perso)).

## The lab in pictures {#en-images}

The **Lab** menu in the sidebar leads to every page of the space.

![The lab menu](../images/espace-labo-1-en.png)

**My lab** shows your quota, then one card per environment.

![My lab](../images/espace-labo-2-en.png)

## The lab's words {#les-mots-du-labo}

These six words come up throughout the space and its help.

| Word | What it is |
|---|---|
| Environment | One or more VMs created together, yours. |
| Template | A Proxmox template VM that the lab clones. |
| Model | The recipe of an environment (which VMs, which templates). |
| Clean state | Each VM's return point, taken at creation (with RAM). |
| Personal snapshot | One more return point (three at most). |
| Quota | Environments, reserved RAM and duration allowed by your profile. |

## Good to know {#bon-a-savoir}

- VMs **shut down every evening** at 8 pm if the option is ticked, weekends included.
- An environment lives **7 days** by default, and at most the duration of your quota (30 days without a set quota).
- You can extend it twice yourself. After that, ask the administrators.
- The VMs' password is visible **only to you**, and each reading is logged.
- The [Lab guide](labo.md) gives the full detail.
