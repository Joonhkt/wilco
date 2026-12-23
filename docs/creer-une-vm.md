# Créer une VM

Cette page vous guide pas à pas pour créer une VM depuis l'Inventaire. Comptez quelques minutes avec une image prête : {app} propose déjà un nœud, un réseau et une taille, et vous changez ce que vous voulez.

## Les étapes {#etapes}

Suivez ces sept étapes dans l'ordre du formulaire, du choix du datacenter à la VM prête.

1. Ouvrez **Inventaire**, cliquez **Créer**, puis choisissez le datacenter.

   ![Créer, puis le datacenter](images/creer-une-vm-1.png)

2. Tapez le **Nom** de la VM, et laissez **VM**.

   ![Nom de la VM](images/creer-une-vm-2.png)

3. Choisissez le **Système** : **Image prête** (la plus récente est cochée), **Installer depuis une ISO** ou **Depuis un modèle**.

   ![Système](images/creer-une-vm-3.png)

4. Réglez les **ressources**, puis le **nœud** (le conseillé est coché).

   ![Ressources et nœud](images/creer-une-vm-4.png)

5. Choisissez le **VNet**, puis tapez le dernier nombre de l'IP (ou **Prendre .N**).

   ![Réseau](images/creer-une-vm-5.png)

6. Cliquez **Créer la VM**.

   ![Créer la VM](images/creer-une-vm-6.png)

7. Suivez-la dans le bandeau des tâches, en bas à droite (**1 en cours**) : la VM est prête quand toutes les étapes sont faites.

   ![Mes tâches](images/creer-une-vm-7.png)

## Bon à savoir {#bon-a-savoir}

- Un nom déjà pris propose le suivant libre d'un clic.
- **Nombre** crée jusqu'à 10 VM d'un coup, avec les noms et les IP qui suivent.
- Sans le droit **Création et suppression de VM**, le datacenter est grisé avec sa raison.
- Tous les réglages du formulaire sont dans [Inventaire › Nouvelle VM](inventaire.md#nouvelle-vm).
