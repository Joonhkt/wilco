# Logs {#journaux}

The **Logs** page gathers what the nodes, VMs and containers say. Use it to look for an error without opening each machine, and to be told when a pattern comes back. {app} does not store these logs: it reads them on demand.

![Logs](../images/page-journaux-en.png)

## At a glance {#en-resume}

- **[Read](#lire)**: filter by source, level and period, and search for a text.
- **[The sources](#sources)**: know where each log comes from and who can see it.
- **[The alerts](#alertes)**: be told when a pattern comes back too often.
- **[Loki](#loki)**: read node logs in a database that keeps the history.

## Read the logs {#lire}

These steps go from opening the page to the line you are looking for.

1. Open **Logs** in the **Infra** menu.

   ![The figures at the top](../images/journaux-1-en.png)

2. Set **Sources**, **Level** (Error and Warning by default) and **Period** (24 hours by default, 7 days at most).

   ![Filters and search](../images/journaux-2-en.png)

3. Type some text in the search, then **Enter**. Possible fields: `source:nginx`, `level:error`, `host:pve-paris-1`.

4. Look at the histogram and the **Top 5**: a click on a bar narrows the period, a click on a source or a pattern filters.

   ![Histogram and Top 5](../images/journaux-3-en.png)

5. Read the lines, latest on top. **Context** shows the 20 lines before and after.

   ![Log lines](../images/journaux-4-en.png)

## Good to know {#bon-a-savoir}

- An unreadable source is shown with its cause, and the others are read all the same. Click **Retry** or **Stop reading these sources**.
- Identical lines that follow each other are grouped (“× 14”).
- Only the last 500 lines of each source are read ([adjustable](parametres.md)). The start of the period may therefore be missing for a very busy source.
- For 2 min, a filter reuses the lines already read. **Refresh** reads everything again.

### Arming several datacenters {#armer-plusieurs-datacenters}

The VMs of a read-only datacenter cannot be read. **Arm the 3 datacenters** arms them in a single window, with a single code, then runs the read again.

- The button only appears if you can arm at least one. The others stay marked “no right”.
- A datacenter armed by passkey is marked “passkey required”, with the link to its page.
- Each arming is written to the audit, like a single arming.

## Sources and rights {#sources}

Each kind of source is read through its own path, with its own rights. The API checks your rights again on each one.

- **Node**: {app} reads its system journal through the Proxmox API. The token must carry `Sys.Syslog`, set by the [First steps](premiers-pas.md) script and by “Check rights”.
- **VM**: {app} runs the fixed command of “Last errors” through the QEMU agent (`journalctl -p err`, or the Windows System and Application logs). It needs the right and the arming, and the read is audited, like any command in a VM.
- **Container**: {app} runs `docker logs --timestamps` over the period, through the Docker host connection.

An **Infra admin** sees everything. An operator who runs commands in their VMs only sees the logs of those VMs.

## Create an alert on a pattern {#alertes}

An alert watches for a pattern in the node logs, and tells you when it comes back too often.

1. Search the pattern, then click **Alert on this pattern** (or **Alert** on a node line).

2. In the window, check the **Pattern** (text, `*` for any text, or a regular expression), the **Nodes** and the **Level**.

3. Set the **Threshold** (5 lines in 10 minutes by default), the **Severity** and **To** (mail and Teams, if configured in [Integrations](integrations.md)). The preview says how many times the alert would have fired.

   ![Alert on this pattern](../images/journaux-5-en.png)

4. Click **Create the alert**.

### What an alert does {#ce-que-fait-une-alerte}

- It reads the **nodes** only, every 300 s. It watches neither VMs nor containers.
- When it fires, it appears in the **bell** and in [Health](sante.md), with **See the lines**. It does not fire twice in the same time window.
- If you start from a line, the variable values (addresses, accounts, numbers) become `*`.
- A regular expression has 100 ms at most to analyse a line.
- **My alerts** shows each alert with its number, severity and latest firings. You can pause, edit or remove it, with the right of the notification rules. These actions are audited.

## Read the nodes with Loki (optional) {#loki}

**Loki** is a log database that keeps the history. If it is set, node logs are read there instead of through the Proxmox API. Without Loki, or if it does not answer, they are read at the source, as VMs and containers always are.

- **The setup** is in the “Loki” [Settings](parametres.md): address, tenant, authentication, node label and timeout. The password or token goes in the vault and is never shown. **Test the connection** checks it all.
- **Loki receives** the nodes' syslog through **rsyslog**, relayed by **Alloy** (or promtail). The `host` label must be the short node name in Proxmox. If two datacenters have a node of the same name, Loki cannot tell them apart: these nodes are read at the source.
- **The filters** of the page are sent to Loki as a LogQL query, then the page filters the result again.

### Configuration example {#exemple-loki}

The first block goes on each node, in `/etc/rsyslog.d/50-loki.conf`. The second goes in Alloy, on the collector.

```
# rsyslog : envoie tout le syslog au collecteur, en RFC 5424
*.* action(type="omfwd" target="collecteur" port="1514" protocol="tcp" template="RSYSLOG_SyslogProtocol23Format")
```

```
// Alloy : reçoit le syslog et l'étiquette "host" avec le nom d'hôte
loki.source.syslog "noeuds" {
  listener { address = "0.0.0.0:1514"  protocol = "tcp"  label_structured_data = false
             labels = { job = "syslog" } }
  relabel_rules = loki.relabel.noeuds.rules
  forward_to    = [loki.write.local.receiver]
}
loki.relabel "noeuds" {
  forward_to = []
  rule { source_labels = ["__syslog_message_hostname"]  target_label = "host" }
}
loki.write "local" { endpoint { url = "http://loki:3100/loki/api/v1/push" } }
```
