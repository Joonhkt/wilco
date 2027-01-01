# Mesures et Prometheus

[Prometheus](https://prometheus.io) garde l'historique de mesures relevées à intervalle régulier. {app} peut **lire** cet historique pour ses graphiques, et **lui donner** ses propres mesures par la page `/metrics`. Cette page explique ces deux usages, tous deux facultatifs, et les cartes Loki et Grafana qui les accompagnent.

## En résumé {#en-resume}

- **[Les graphiques](#graphiques-avec-lhistorique-de-prometheus)** : afficher des courbes plus fines, tirées de Prometheus.
- **[Les cartes](#cartes-observabilite)** : relier {app} à Loki, Prometheus et Grafana.
- **[La page /metrics](#page-de-mesures-metrics)** : laisser Prometheus collecter les mesures de {app}.
- **[Les mesures](#mesures-publiees)** : savoir ce que veut dire chacune.

## Les étapes {#etapes}

Ces étapes relient {app} à vos outils de suivi, depuis une seule page. Faites seulement celles des outils que vous avez.

1. Ouvrez **Administration › Paramètres › Observabilité** : trois cartes, **Loki**, **Prometheus** et **Grafana**.

   ![Carte Prometheus](images/metriques-1.png)

2. Sur la carte **Prometheus**, activez **Mesures /metrics**.

   ![Mesures activées](images/metriques-2.png)

3. Cliquez **Activer et créer un jeton** et copiez-le tout de suite : il ne s'affiche qu'une fois.
4. Copiez l'**adresse à collecter** et le bloc `scrape_configs` dans Prometheus. Le jeton va dans le fichier indiqué.
5. Pour lire les journaux des nœuds dans Loki, cliquez **Modifier** sur la carte **Loki**, tapez l'adresse, puis **Tester la connexion**.

   ![Carte Loki](images/metriques-3.png)

6. Pour les tableaux de bord, ajoutez le **Jeton** de Grafana, puis **Pousser vers Grafana**.

   ![Carte Grafana](images/metriques-4.png)

## Bon à savoir {#bon-a-savoir}

- Prometheus, Loki et Grafana sont facultatifs. Sans eux, {app} marche de la même façon.
- Un jeton ou un secret n'est jamais réaffiché, on le remplace. **Nouveau jeton** coupe l'ancien aussitôt.

## Graphiques avec l'historique de Prometheus {#graphiques-avec-lhistorique-de-prometheus}

Les graphiques de la fiche VM et de la fiche nœud viennent d'habitude de l'historique de Proxmox, avec 70 points par période. Avec Prometheus, ils en ont beaucoup plus : un point toutes les 15 s sur 1 h, 2 min sur 24 h, 10 min sur la semaine, 30 min sur le mois et 6 h sur l'année.

1. Installez l'exporteur [prometheus-pve-exporter](https://github.com/prometheus-pve/prometheus-pve-exporter) et faites-le lire par Prometheus. Un jeton Proxmox en lecture seule suffit.
2. Dans **Paramètres › Observabilité**, réglez l'**adresse de Prometheus** (`http://prometheus:9090`).
3. Si Prometheus demande un jeton (`Authorization: Bearer`), rangez-le avec `PUT /api/prometheus/key` (`{"key": "…"}`). Il va au coffre du connecteur, et n'est jamais renvoyé ni écrit dans un journal.
4. Si plusieurs clusters sont dans le même Prometheus, réglez le **filtre d'étiquettes**, par exemple `cluster="{datacenter}"`. `{datacenter}` devient l'identifiant du datacenter dans {app}. Seules des étiquettes `nom="valeur"` sont acceptées.

L'intervalle de collecte doit être de 60 s au plus, car il faut au moins deux relevés par fenêtre de 2 min.

### Mesures lues {#mesures-lues}

Chaque mesure est lue avec l'étiquette `id="qemu/100"`, `"lxc/100"` ou `"node/pve1"`.

| Graphique | Mesures de l'exporteur |
|---|---|
| CPU | `pve_cpu_usage_ratio` |
| RAM | `pve_memory_usage_bytes`, `pve_memory_size_bytes` |
| Réseau d'une VM | `rate(pve_network_receive_bytes)`, `rate(pve_network_transmit_bytes)` |
| Disque d'une VM | `rate(pve_disk_read_bytes)`, `rate(pve_disk_write_bytes)` |
| Disque système d'un nœud | `pve_disk_usage_bytes`, `pve_disk_size_bytes` |

- L'exporteur ne donne ni l'attente E/S, ni la charge, ni le swap, ni le réseau d'un nœud. Ces courbes viennent toujours de Proxmox.
- Si Prometheus ne répond pas, refuse la requête ou a moins de deux points, le graphique est tiré de Proxmox, sans message d'erreur.

## Cartes Loki, Prometheus et Grafana {#cartes-observabilite}

Ces trois cartes sont en tête de **Paramètres › Observabilité**. Les réglages restent dans la liste dessous, et **Modifier** y mène.

- **Loki** garde les journaux des nœuds. La carte donne son **Adresse**, range un **Nouveau secret** au coffre, et sa ligne **Connexion** teste la lecture. Sans adresse, les journaux des nœuds sont lus à la source ([Journaux](journaux.md#loki)).
- **Prometheus** vient lire les mesures de {app}. La carte crée le jeton de collecte, donne l'adresse et le bloc à copier, et dit quand Prometheus n'a rien collecté récemment.
- **Grafana** affiche les **4 tableaux fournis**. Il faut le **Jeton** d'un compte de service (rôle Éditeur), gardé au coffre. Le **Dossier** est créé à la première poussée, et les identifiants ne changent jamais.
- **Pousser vers Grafana** remplace un tableau que vous avez modifié dans Grafana. La carte vous le signale avant.

## Page de mesures /metrics

Cette page donne à Prometheus l'état de {app} et de vos datacenters. Elle est coupée par défaut et répond alors 404 : activez **Mesures /metrics** dans **Paramètres › Observabilité**.

### Qui peut la lire {#droits-metrics}

- Le jeton de collecte porte le seul droit **Mesures (Prometheus)**, et ne lit rien d'autre.
- Il ne marche que si la personne qui l'a créé a **Journal d'audit** sur tout (admin en lecture) ou est Admin infra. Les mesures sont celles des datacenters que cette personne voit.
- Voir l'état de la collecte demande **Journal d'audit** ou **Paramètres** sur tout. Créer ou révoquer le jeton demande **Paramètres**.

### Configurer Prometheus {#configurer-prometheus}

Créez le jeton sur la [carte Prometheus](#cartes-observabilite), puis ajoutez ce bloc à la configuration de Prometheus :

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

L'adresse est celle de l'API sur le réseau des conteneurs. L'interface (port 8443) ne sert pas cette page, et {app} ne publie aucun port pour elle.

- **Prometheus sur le même hôte Docker** : reliez son conteneur au réseau `wilco_interne` (nom du projet Compose, puis `_interne`), et gardez `api:8080`.
- **Prometheus sur une autre machine** : placez sur ce réseau un proxy inverse en HTTPS qui ne transmet que `/metrics` vers `http://api:8080`, puis mettez son adresse à la place de `api:8080`, avec `scheme: https`.

Les mesures les plus coûteuses sont gardées 120 s (**Mesures : durée de garde**). Les collecter plus souvent ne charge donc pas Proxmox. La page est limitée en débit comme le reste de l'API.

### Mesures publiées {#mesures-publiees}

Ce tableau donne chaque mesure, ses étiquettes et son sens.

| Mesure | Étiquettes | Sens |
|---|---|---|
| `wilco_health_findings` | `severity` (critical, warning, info), `datacenter` | Points à traiter de la [Santé](sante.md). `datacenter` vide : point sans datacenter. |
| `wilco_health_checked_timestamp_seconds` | | Fin de la dernière vérification complète (secondes Unix). |
| `wilco_datacenter_up` | `datacenter` | 1 si le datacenter répond à la dernière vérification de la Santé. |
| `wilco_backups_failed_24h` | `datacenter` | Sauvegardes vzdump en échec sur les dernières 24 h. |
| `wilco_backups_failed_24h_total` | | Idem, tous datacenters. |
| `wilco_node_loss_ram_margin_bytes` | `datacenter`, `node` | RAM de marge si le plus gros nœud tombe (négatif : manque), même calcul que le rapport [Charge](rapports.md). |
| `wilco_node_loss_fits` | `datacenter`, `node` | 1 si ce qui tourne tient sur les autres nœuds. |
| `wilco_piece_up` | `kind` (core, database, portal, connector), `piece` | 1 si la pièce répond (0 : coupée), voir l'[État de {app}](etat-wilco.md). |
| `wilco_piece_last_contact_timestamp_seconds` | `kind`, `piece` | Dernier contact d'un connecteur ou du portail. |
| `wilco_state_alerts` | | Alertes ouvertes de l'État de {app}. |
| `wilco_metrics_part_up` | `part` (health, state, backups, node_loss) | 0 si cette partie n'a pas pu être lue ; les autres restent servies. |
