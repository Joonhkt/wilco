# Journaux

La page **Journaux** réunit ce que disent les nœuds, les VM et les conteneurs. Elle sert à chercher une erreur sans ouvrir chaque machine, et à être prévenu quand un motif revient. {app} n'enregistre pas ces journaux : il les lit à la demande.

![Journaux](images/page-journaux.png)

## En résumé {#en-resume}

- **[Lire](#lire)** : filtrer par source, niveau et période, et chercher un texte.
- **[Les sources](#sources)** : savoir d'où vient chaque journal et qui peut le voir.
- **[Les alertes](#alertes)** : être prévenu quand un motif revient trop souvent.
- **[Loki](#loki)** : lire les journaux des nœuds dans une base qui garde l'historique.

## Lire les journaux {#lire}

Ces étapes vont de l'ouverture de la page à la ligne que vous cherchez.

1. Ouvrez **Journaux** dans le menu **Infra**.

   ![Les chiffres du haut](images/journaux-1.png)

2. Réglez **Sources**, **Niveau** (Erreur et Avertissement d'office) et **Période** (24 heures d'office, 7 jours au plus).

   ![Filtres et recherche](images/journaux-2.png)

3. Tapez un texte dans la recherche, puis **Entrée**. Champs possibles : `source:nginx`, `niveau:erreur`, `hôte:pve-paris-1`.

4. Regardez l'histogramme et les **Top 5** : un clic sur une barre resserre la période, un clic sur une source ou un motif filtre.

   ![Histogramme et Top 5](images/journaux-3.png)

5. Lisez les lignes, les plus récentes en haut. **Contexte** montre les 20 lignes d'avant et d'après.

   ![Lignes du journal](images/journaux-4.png)

## Bon à savoir {#bon-a-savoir}

- Une source illisible est affichée avec sa cause, et les autres se lisent quand même. Cliquez **Réessayer** ou **Ne plus lire ces sources**.
- Les lignes identiques qui se suivent sont regroupées (« × 14 »).
- Seules les 500 dernières lignes de chaque source sont lues ([réglable](parametres.md)). Le début de la période peut donc manquer pour une source très bavarde.
- Pendant 2 min, un filtre reprend les lignes déjà lues. **Actualiser** relit tout.

### Armer plusieurs datacenters {#armer-plusieurs-datacenters}

Les VM d'un datacenter en lecture seule ne peuvent pas être lues. **Armer les 3 datacenters** les arme dans une seule fenêtre, avec un seul code, puis relance la lecture.

- Le bouton n'apparaît que si vous pouvez en armer au moins un. Les autres restent marqués « pas le droit ».
- Un datacenter armé par passkey est marqué « passkey requise », avec le lien vers sa page.
- Chaque armement est inscrit dans l'audit, comme un armement seul.

## Sources et droits {#sources}

Chaque sorte de source se lit par son propre chemin, avec ses propres droits. L'API revérifie vos droits sur chacune.

- **Nœud** : {app} lit son journal système par l'API Proxmox. Le jeton doit porter `Sys.Syslog`, que posent le script de [Premiers pas](premiers-pas.md) et « Vérifier les droits ».
- **VM** : {app} lance par l'agent QEMU la commande fixe de « Dernières erreurs » (`journalctl -p err`, ou les journaux Système et Application de Windows). Il faut le droit et l'armement, et la lecture est auditée, comme toute commande dans une VM.
- **Conteneur** : {app} lance `docker logs --timestamps` sur la période, par la connexion de l'hôte Docker.

Un **Admin infra** voit tout. Un opérateur qui lance des commandes dans ses VM ne voit que leurs journaux.

## Créer une alerte sur un motif {#alertes}

Une alerte surveille un motif dans les journaux des nœuds, et vous prévient quand il revient trop souvent.

1. Cherchez le motif, puis cliquez **Alerter sur ce motif** (ou **Alerter** sur une ligne d'un nœud).

2. Dans la fenêtre, vérifiez le **Motif** (du texte, `*` pour n'importe quel texte, ou une expression régulière), les **Nœuds** et le **Niveau**.

3. Réglez le **Seuil** (5 lignes en 10 minutes d'office), la **Gravité** et **Vers** (mail et Teams, s'ils sont configurés dans [Intégrations](integrations.md)). L'aperçu dit combien de fois l'alerte aurait sonné.

   ![Alerter sur ce motif](images/journaux-5.png)

4. Cliquez **Créer l'alerte**.

### Ce que fait une alerte {#ce-que-fait-une-alerte}

- Elle lit les **nœuds** seuls, toutes les 300 s. Elle ne surveille ni les VM ni les conteneurs.
- Quand elle se déclenche, elle apparaît dans la **cloche** et la [Santé](sante.md), avec **Voir les lignes**. Elle ne sonne pas deux fois dans la même fenêtre de temps.
- Si vous partez d'une ligne, les valeurs variables (adresses, comptes, nombres) deviennent `*`.
- Une expression régulière a 100 ms au plus pour analyser une ligne.
- **Mes alertes** montre chaque alerte avec son numéro, sa gravité et ses derniers déclenchements. Vous pouvez la mettre en pause, la modifier ou la retirer, avec le droit des règles de notification. Ces gestes sont audités.

## Lire les nœuds avec Loki (facultatif) {#loki}

**Loki** est une base de journaux qui garde l'historique. S'il est réglé, les journaux des nœuds y sont lus au lieu de passer par l'API Proxmox. Sans Loki, ou s'il ne répond pas, ils sont lus à la source, comme le sont toujours les VM et les conteneurs.

- **Le réglage** se fait dans les [Paramètres](parametres.md) « Loki » : adresse, locataire, authentification, étiquette du nœud et délai. Le mot de passe ou le jeton va au coffre et n'est jamais affiché. **Tester la connexion** vérifie le tout.
- **Loki reçoit** le syslog des nœuds par **rsyslog**, relayé par **Alloy** (ou promtail). L'étiquette `host` doit être le nom court du nœud dans Proxmox. Si deux datacenters ont un nœud du même nom, Loki ne les distingue pas : ces nœuds sont lus à la source.
- **Les filtres** de la page partent à Loki en requête LogQL, puis la page filtre encore le résultat.

### Exemple de configuration {#exemple-loki}

Le premier bloc va sur chaque nœud, dans `/etc/rsyslog.d/50-loki.conf`. Le second va dans Alloy, sur le collecteur.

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
