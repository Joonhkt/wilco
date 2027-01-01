# Metrics and Prometheus {#mesures-et-prometheus}

[Prometheus](https://prometheus.io) keeps the history of metrics collected at a regular interval. {app} can **read** that history for its charts, and **give it** its own metrics through the `/metrics` page. This page explains these two uses, both optional, and the Loki and Grafana cards that go with them.

## At a glance {#en-resume}

- **[The charts](#graphiques-avec-lhistorique-de-prometheus)**: show finer curves, drawn from Prometheus.
- **[The cards](#cartes-observabilite)**: connect {app} to Loki, Prometheus and Grafana.
- **[The /metrics page](#page-de-mesures-metrics)**: let Prometheus collect {app}'s metrics.
- **[The metrics](#mesures-publiees)**: know what each one means.

## Steps {#etapes}

These steps connect {app} to your monitoring tools, from a single page. Only do those for the tools you have.

1. Open **Administration › Settings › Observability**: three cards, **Loki**, **Prometheus** and **Grafana**.

   ![Prometheus card](../images/metriques-1-en.png)

2. On the **Prometheus** card, switch on **/metrics measures**.

   ![Measures enabled](../images/metriques-2-en.png)

3. Click **Enable and create a token** and copy it right away: it is shown only once.
4. Copy the **address to scrape** and the `scrape_configs` block into Prometheus. The token goes in the file indicated.
5. To read node logs in Loki, click **Edit** on the **Loki** card, type the address, then **Test the connection**.

   ![Loki card](../images/metriques-3-en.png)

6. For the dashboards, add the Grafana **Token**, then **Push to Grafana**.

   ![Grafana card](../images/metriques-4-en.png)

## Good to know {#bon-a-savoir}

- Prometheus, Loki and Grafana are optional. Without them, {app} works the same way.
- A token or a secret is never shown again, you replace it. **New token** stops the old one at once.

## Charts from Prometheus history {#graphiques-avec-lhistorique-de-prometheus}

The charts of the VM page and the node page usually come from Proxmox history, with 70 points per period. With Prometheus, they have many more: one point every 15 s over 1 h, 2 min over 24 h, 10 min over the week, 30 min over the month and 6 h over the year.

1. Install [prometheus-pve-exporter](https://github.com/prometheus-pve/prometheus-pve-exporter) and have Prometheus scrape it. A read-only Proxmox token is enough.
2. In **Settings › Observability**, set the **Prometheus address** (`http://prometheus:9090`).
3. If Prometheus asks for a token (`Authorization: Bearer`), store it with `PUT /api/prometheus/key` (`{"key": "…"}`). It goes to the connector vault, and is never returned nor written to a log.
4. If several clusters are in the same Prometheus, set the **label filter**, for example `cluster="{datacenter}"`. `{datacenter}` becomes the datacenter id in {app}. Only `name="value"` labels are accepted.

The scrape interval must be 60 s at most, because at least two samples are needed per 2-minute window.

### Metrics read {#mesures-lues}

Each metric is read with the label `id="qemu/100"`, `"lxc/100"` or `"node/pve1"`.

| Chart | Exporter metrics |
|---|---|
| CPU | `pve_cpu_usage_ratio` |
| RAM | `pve_memory_usage_bytes`, `pve_memory_size_bytes` |
| VM network | `rate(pve_network_receive_bytes)`, `rate(pve_network_transmit_bytes)` |
| VM disk | `rate(pve_disk_read_bytes)`, `rate(pve_disk_write_bytes)` |
| Node system disk | `pve_disk_usage_bytes`, `pve_disk_size_bytes` |

- The exporter gives no I/O wait, load, swap or node network. Those curves always come from Proxmox.
- If Prometheus does not answer, refuses the query or has fewer than two points, the chart is drawn from Proxmox, with no error message.

## Loki, Prometheus and Grafana cards {#cartes-observabilite}

These three cards are at the top of **Settings › Observability**. The settings stay in the list below, and **Edit** leads there.

- **Loki** keeps the node logs. The card gives its **Address**, stores a **New secret** in the vault, and its **Connection** line tests the read. With no address, node logs are read at the source ([Logs](journaux.md#loki)).
- **Prometheus** comes to read {app}'s metrics. The card creates the collection token, gives the address and the block to copy, and says when Prometheus has collected nothing recently.
- **Grafana** shows the **4 provided dashboards**. It needs the **Token** of a service account (Editor role), kept in the vault. The **Folder** is created at the first push, and the identifiers never change.
- **Push to Grafana** replaces a dashboard that you modified in Grafana. The card warns you beforehand.

## The /metrics page {#page-de-mesures-metrics}

This page gives Prometheus the state of {app} and of your datacenters. It is off by default and then answers 404: enable **/metrics measures** in **Settings › Observability**.

### Who can read it {#droits-metrics}

- The collection token carries the **Metrics (Prometheus)** right only, and reads nothing else.
- It only works if the person who created it has **Audit log** on everything (read-only admin) or is Admin infra. The metrics are those of the datacenters this person sees.
- Seeing the collection state needs **Audit log** or **Settings** on everything. Creating or revoking the token needs **Settings**.

### Configuring Prometheus {#configurer-prometheus}

Create the token on the [Prometheus card](#cartes-observabilite), then add this block to the Prometheus configuration:

```yaml
scrape_configs:
  - job_name: wilco
    scheme: http
    metrics_path: /metrics
    authorization:
      type: Bearer
      credentials_file: /etc/prometheus/wilco.token
    static_configs:
      - targets: ["api:8080"]
```

The address is that of the API on the network of the containers. The interface (port 8443) does not serve this page, and {app} publishes no port for it.

- **Prometheus on the same Docker host**: connect its container to the `wilco_interne` network (name of the Compose project, then `_interne`), and keep `api:8080`.
- **Prometheus on another machine**: put on this network an HTTPS reverse proxy that only forwards `/metrics` to `http://api:8080`, then use its address instead of `api:8080`, with `scheme: https`.

The most costly metrics are kept for 120 s (**Metrics: keep time**). Scraping more often therefore does not load Proxmox. The page is rate-limited like the rest of the API.

### Published metrics {#mesures-publiees}

This table gives each metric, its labels and its meaning.

| Metric | Labels | Meaning |
|---|---|---|
| `wilco_health_findings` | `severity` (critical, warning, info), `datacenter` | [Health](sante.md) points to handle. Empty `datacenter`: point without a datacenter. |
| `wilco_health_checked_timestamp_seconds` | | End of the last full check (Unix seconds). |
| `wilco_datacenter_up` | `datacenter` | 1 if the datacenter answered the last Health check. |
| `wilco_backups_failed_24h` | `datacenter` | vzdump backups that failed in the last 24 h. |
| `wilco_backups_failed_24h_total` | | Same, all datacenters. |
| `wilco_node_loss_ram_margin_bytes` | `datacenter`, `node` | RAM margin if the biggest node fails (negative: shortfall), same computation as the [Load](rapports.md) report. |
| `wilco_node_loss_fits` | `datacenter`, `node` | 1 if what runs fits on the other nodes. |
| `wilco_piece_up` | `kind` (core, database, portal, connector), `piece` | 1 if the part answers (0: cut), see [{app} status](etat-wilco.md). |
| `wilco_piece_last_contact_timestamp_seconds` | `kind`, `piece` | Last contact of a connector or the portal. |
| `wilco_state_alerts` | | Open alerts of the {app} status. |
| `wilco_metrics_part_up` | `part` (health, state, backups, node_loss) | 0 if this part could not be read; the others are still served. |
