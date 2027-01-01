# Docker

**Docker**, in the Infrastructure space menu, brings together the containers and Compose stacks of all your VMs. You connect a host there, then you start, update, edit and troubleshoot its stacks without opening an SSH session.

![Docker](../images/page-docker-en.png)

## At a glance {#en-resume}

- **[Connect a host](#connecter)**: give {app} access, read-only or read and write.
- **[See the containers and stacks](#conteneurs-et-piles)**: follow their state, their CPU and their RAM, by host or by stack.
- **[Act](#actions)**: start, stop, restart or delete, one by one or in bulk.
- **[Update](#mises-a-jour)**: find the outdated images, and [go back](#version-d-avant) if needed.
- **[Edit a stack](#pile)**: change its `compose.yaml` and its `.env`, then apply them.
- **[Troubleshoot](#journaux)**: read the logs live and open a terminal.
- **[Clean up](#disque)**: recover the space of useless images.

## Connect a host, then manage its stacks {#etapes}

These steps start from a VM where Docker is already installed and end with the logs of a stack.

1. Open **Docker**: the VMs where Docker was seen are offered under **Docker hosts to connect**.

   ![Docker hosts to connect](../images/docker-1-en.png)

2. Click **Connect**, then check the **address** (an IP of this VM) and the **stacks folder**. Then choose the **level**: **Read only** or **Read and write**.

   ![Address and level](../images/docker-2-en.png)

3. In **Deposit the key**, choose **Automatic**, then click **Connect**: {app} installs its key through the QEMU agent. Without a QEMU agent, **Automatic** is greyed out and a light red frame says why: choose **Manual** and paste the command.

4. In **Manual**, click **Check**, then **Save**. The host and its stacks appear.

   ![Test succeeded](../images/docker-3-en.png)

5. Read the list: one row per stack, its state (“2 / 2 running”), its CPU and RAM. A click unfolds its containers.

   ![The stacks](../images/docker-4-en.png)

6. Click **⋯** on a stack: **Start**, **Stop**, **Restart**, **Update**, **Logs**, **Terminal**...

   ![A stack's menu](../images/docker-5-en.png)

7. Click a stack's name for its page: **Summary**, **Containers**, **compose.yaml**, **.env**, **Logs**, **Terminal**.

   ![A stack's page](../images/docker-6-en.png)

8. Open the **Logs** tab: the whole stack or one container, live, with **Search**, **Pause** and **Download**.

   ![A stack's logs](../images/docker-7-en.png)

## Good to know {#bon-a-savoir}

- In production, every action asks for **arming** in its window. Each one is an audited operation.
- **Check for updates** finds the stacks whose image changed. Tick them, then click **Update**.
- An account limited to pools or VMs only sees the Docker hosts that are **its** VMs. A host that is not a known VM is reserved for accounts that see the whole datacenter.

## Connecting a host {#connecter}

This section details what {app} installs on the VM, what it checks, and what to do when the key no longer works. You need the **VM configuration** function.

The VMs and LXC containers offered are those where the [services](rapports.md) read saw Docker. By default, the account is `wilco` and the stacks folder `/opt/stacks` ([setting](parametres.md)).

- **The address** must be an **IP of this VM**, and of it alone. A host name or the IP of another VM is refused, and the error lists the possible IPs.
- **The host fingerprint** is remembered at the first connection. A different fingerprint is then refused. If the VM was reinstalled, click **Forget**, then connect it again.
- **Tick the fingerprint** once you have compared it on the VM (`ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub`), once per server. Until then, {app} reads the stacks but refuses any action.

### Depositing the key {#deposer-la-cle}

{app} has a single key for the whole application. The installation creates the account and the `docker` group if they are missing, adds the public key to the account, then puts this account in the `docker` group. In **Read and write**, it also creates the stacks folder if it is missing, and gives it to this account if root owns it and it holds only stacks.

- **Automatic** does everything as root through the QEMU agent: the installation, the test and the saving. Arming is asked for in production.
- **Manual** gives the same command, to paste as root on the VM. {app} writes nothing itself, so no arming is asked for. The command contains no secret and is safe to run again.
- **Automatic** is impossible in these cases, and the window says which one:
  - the VM is stopped, runs Windows, or its agent does not answer;
  - the maintenance SSH key is missing on the node;
  - the address is not that of the VM;
  - Docker or sudo is missing.
- **Check** shows the Docker version, the number of stacks and the host fingerprint, without saving anything.

### If the key is refused {#cle-refusee}

The key can disappear, for example when the VM is reinstalled.

- An armed action then installs the key again through the QEMU agent, and retries **once only**. The installation is logged, like the action.
- If the agent cannot do it, or if you do not have the **VM configuration** function, the refusal and its reason are shown.
- A simple read never writes: the host page shows the refusal and **Connect automatically**.

### Read-only or read and write {#niveau}

The level is chosen at the top of **Connect**. The host page then shows **Read** or **Read and written**.

- **Read and write** is the default. The account joins the `docker` group, which amounts to root access on this host.
- **Read-only** leaves the account out of the `docker` group. Its key only opens a reading script. Every write action is greyed out and refused by the API, terminal included.
- **Remove write access** turns a **Read and written** host to read-only. **Switch to read and write** does the opposite.
- {app} never adds write access silently. It is only saved if a write test passes.
- If you change the stacks folder of a **Read** host, run **Read-only** again in **Connect**. Otherwise, the host is in error.

### What read-only allows {#script-de-lecture}

The key is limited to one command, without a terminal or forwarding: `command="sudo -n /usr/local/lib/{app}/docker-read-<tag> \"$SSH_ORIGINAL_COMMAND\"",restrict …`.

- The sudo rule `{app} ALL=(root) NOPASSWD: /usr/local/lib/{app}/docker-read-<tag>` allows only this script. It is in `/etc/sudoers.d/{app}-docker-<tag>`, and the script is in a folder owned by root.
- The script reads the Docker version, the containers, the stacks, the images, the disk space, the logs and the available updates. It also reads the compose and `.env` files of the stacks folder, with the rights of the account and never those of root.
- It checks each argument at each call and refuses everything else.
- The account must have `/bin/sh` as its shell. This is the case for an account created by {app}.
- **View the script** shows exactly what the agent runs and what you paste.

## Disk space and cleanup {#disque}

A host's page shows the space taken by the images, the containers, the volumes and the build cache: **Docker uses X GB**.

**Clean up** only removes untagged images and the build cache. Containers, images in use and volumes are never touched. You need the **VM configuration** function and, in production, arming.

## Containers and stacks {#conteneurs-et-piles}

Here is how to read the list, filter it and find a container in it. It has one tab per datacenter, and the browser remembers the last view you chose.

### The three views {#vues}

- **Stacks**, the default view, shows one row per stack. A click unfolds its containers, and **Expand all** or **Collapse all** acts on the whole list.
  - A **failed** stack unfolds by itself, in red: one of its containers keeps restarting, is dead or “unhealthy”.
  - A stack whose containers are all paused is **paused**, in orange. A stack without a container is marked “empty” and greyed.
  - Standalone containers form a separate grey block. Two stacks with the same name on two VMs stay separate (“web · VM”).
- **Containers** shows each container, with its host under the name.
- **By host** puts the containers under their VM, with its load. The **Stacks** button also groups them by stack.

### Reading and searching {#lire-et-chercher}

- Under the image name, “installed on” gives the creation date of the container, and “version of” the date its publisher built the image. The CSV export contains both.
- A click on the Image header changes the sort: by name, oldest to newest, or the opposite. This sort does not exist in the Stacks view.
- The filters cover the status, the stack, the host and the image. The global search (**Space**) also finds a container by its name, its stack or its image.
- A **right click** on a container opens its actions. An action outside your functions is hidden, and an action that its state does not allow is greyed out.
- Each host is read again in the background every 60 seconds ([adjustable](parametres.md)). **Read again** does it right away, and so does the end of an action.

### The hosts {#hotes}

- The name of a host opens its page, with its connection (**Test**, **Edit**, **Forget**), its stacks and its containers.
- An unreadable host says so on its row, with the reason and the last read. Its containers are greyed.
- The “hosts” tile of the **By host** view turns red when a host has failed.
- The VMs to connect are also listed in the **By host** view. In read-only, they say “to be connected by an administrator”.
- A tab without Docker offers the VMs to connect, or **New Docker-ready VM**.

### Creating or copying a stack {#creer-ou-copier}

- **New stack** opens the [stack creation](inventaire.md#nouvelle-vm) form. Choose a datacenter first. You need the **VM configuration** and **VM command** functions.
- **Copy to another host**, in a stack's menu, follows three steps: **Destination**, **Variables and volumes**, **Copy**. The volumes are created **empty**, and the original stack stays untouched. At least one other Docker host must be connected.

## Actions {#actions}

The **⋯** menu of a stack or a container holds these actions. The table gives the command that runs and the function you need.

| Action | Stack | Container | Function |
|---|---|---|---|
| Start, Stop, Restart | `up -d`, `stop`, `restart` | `docker start`, `stop`, `restart` | VM lifecycle |
| Force stop, Force restart | `kill`, `restart -t 0` | `docker kill`, `restart -t 0` | VM lifecycle |
| Update | `pull` then `up -d` | same, its service only | VM configuration |
| Delete (name to type again) | `down` (files kept; empty stack: its whole folder is deleted, data included) | `docker rm -f` | VM configuration |

- The window shows the VM and its datacenter, and asks for **arming** in production.
- The stack of {app} itself can only be restarted here: stop, update or delete it from its server.
- The Compose output can be read in **Operations**. The action is audited, whether it succeeds or not.
- Force stop and Force restart can also be scheduled for each stack of a host, in Tools › Scheduler.

### Acting on several containers {#actions-groupees}

Tick containers: the **bulk actions** bar offers to start, stop, restart, update or delete them. There is a single window and a single arming, then one operation per host. A container ticked then hidden by a filter is still targeted: the bar and the window name it.

### Checking for updates {#mises-a-jour}

**Check for updates** compares each image with its registry, without pulling or restarting anything. The stacks concerned get the **Update** badge, and the **Update available** filter keeps only them.

- An image has no badge if it is pinned by its digest (`@sha256`), built on the host, or if its registry does not answer.
- The time given to the registry is set in the [Settings](parametres.md). The result is kept until {app} restarts.

### Going back to the previous version {#version-d-avant}

**Roll back to the previous version**, on a stack's page, puts back the images that were running before the last successful update, then restarts the services.

- If the images in use cannot be read, the update does not start.
- Only one way back is kept, and it disappears once used. An update that fails or brings no new image does not erase it.
- The `compose.yaml` file is not modified: the next update takes the new image again.
- If the old image was removed from the host, by **Clean up** for example, it is downloaded again from the registry.
- You need the **VM configuration** function and, in production, arming.

## A stack's page {#pile}

The name of a stack opens its page, where you can control it, read its resources and edit its files.

- **Summary** shows the running containers, the CPU, the RAM and the **Resources**: host, folder, files, images, ports, volumes and networks. A click on a container opens its logs.
- **compose.yaml** and **.env** open an editor.
- **Logs** and **Terminal** are described [below](#journaux).

### Editing the files {#modifier-les-fichiers}

- **Save** checks the file with `docker compose config` before writing it. If it is refused, nothing changes and the error shows under the editor.
- **Save and apply** also pulls the images and restarts the services. After a simple **Save**, **Update** is what applies the file.
- The rights and the owner of the files are kept. If that is not possible, nothing is written and {app} says it. A new `.env` is 0600. The maximum size is a [setting](parametres.md).
- A stack made of several compose files (`-f a.yml -f b.yml`) has no editor.
- The **compose changed** badge says that the host's file is no longer the applied one. You can **Show the difference**, **Restore the applied one** or **Apply the host's one**.

### The functions you need {#fonctions}

- Without **VM configuration**, the file tabs are missing. Without **VM console**, the logs and the terminal are.
- Editing the files, copying a stack and opening the terminal also need **VM command**, which gives root in the VM. Without it, the files stay read-only.

## Logs and terminal {#journaux}

Here are the two tools to understand a failure without leaving {app}. They need the **VM console** function and close at the console's maximum duration.

- **Logs** follows a stack or a container live, starting from the last lines ([setting](parametres.md)).
  - **Search the logs** keeps only the lines that contain the text.
  - **Pause** freezes the screen without losing anything, and **Download** saves the lines received.
  - **Explain** has the AI read the last lines.
- **Terminal** opens bash, or else sh, in a running container. It never gives a shell on the host. `exit` closes it.
  - Closing the window also stops what runs in the terminal, except what `nohup` started.
  - The containers of {app} (core, interface, database, connector, portal) have no terminal and no command here: on their server, use `docker exec`.
  - In production, it asks for arming, in the same window. The logs do not.
  - It is audited like the console of a VM. Input that is too long ([setting](parametres.md)) closes the session.
