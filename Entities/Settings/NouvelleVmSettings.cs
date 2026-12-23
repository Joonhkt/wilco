using Entities.Models;

namespace Entities.Settings;

/// <summary>
///     "New VM…" of the inventory: range of VM IPs (also for Clone and Relocate), DHCP range never proposed,
///     vCPU, RAM and disk proposed (their bounds are the accepted ones); proposed cloud-init values (Cloud-init window of the VM page).
/// </summary>
public static class NouvelleVmSettings
{
    public static readonly SettingDefinition VmIpFrom = new(
        "operations.nouvelle-vm.ip-debut", SettingGroups.Operations, "IP des VM : de",
        "Dernier nombre de la première IP d'une VM (Nouvelle VM, Cloner, Déménager) ; en dessous, l'IP est refusée.",
        SettingType.Integer, "2", Min: 1, Max: 254, Public: true, Order: 89);

    public static readonly SettingDefinition VmIpTo = new(
        "operations.nouvelle-vm.ip-fin", SettingGroups.Operations, "IP des VM : à",
        "Dernier nombre de la dernière IP d'une VM (comprise) ; au-delà, l'IP est refusée. Jamais avant « IP des VM : de ».",
        SettingType.Integer, "254", Min: 1, Max: 254, Public: true, Order: 89);

    public static readonly SettingDefinition DhcpStart = new(
        "operations.nouvelle-vm.dhcp-debut", SettingGroups.Operations, "Nouvelle VM : début de la plage DHCP",
        "Dernier nombre de l'IP à partir duquel les adresses vont au DHCP.",
        SettingType.Integer, "151", Min: 2, Max: 254, Order: 90);

    public static readonly SettingDefinition DhcpEnd = new(
        "operations.nouvelle-vm.dhcp-fin", SettingGroups.Operations, "Nouvelle VM : fin de la plage DHCP",
        "Dernier nombre de l'IP laissé au DHCP (compris). Fin avant début : aucune plage.",
        SettingType.Integer, "199", Min: 2, Max: 254, Order: 91);

    public static readonly SettingDefinition Cores = new(
        "operations.nouvelle-vm.vcpu", SettingGroups.Operations, "Nouvelle VM : vCPU proposés",
        "vCPU proposés à la création d'une VM (modifiables).",
        SettingType.Integer, "2", Min: 1, Max: 64, Unit: "vCPU", Order: 92);

    public static readonly SettingDefinition MemoryGb = new(
        "operations.nouvelle-vm.ram", SettingGroups.Operations, "Nouvelle VM : RAM proposée",
        "RAM proposée à la création d'une VM (modifiable).",
        SettingType.Integer, "4", Min: 1, Max: 512, Unit: "Go", Order: 93);

    public static readonly SettingDefinition DiskGb = new(
        "operations.nouvelle-vm.disque", SettingGroups.Operations, "Nouvelle VM : taille du disque proposée",
        "Taille du disque proposée à la création d'une VM (modifiable) ; le stockage doit avoir cette place.",
        SettingType.Integer, "50", Min: 8, Max: 4096, Unit: "Go", Order: 94);

    public static readonly SettingDefinition DiskGbStep = new(
        "operations.nouvelle-vm.pas-disque", SettingGroups.Operations, "Nouvelle VM : pas du disque",
        "Taille ajoutée ou retirée par les flèches + / − du disque.",
        SettingType.Integer, "5", Min: 1, Max: 100, Unit: "Go", Order: 94);

    public static readonly SettingDefinition MemoryGbStep = new(
        "operations.nouvelle-vm.pas-ram", SettingGroups.Operations, "Nouvelle VM : pas de la RAM",
        "RAM ajoutée ou retirée par les flèches + / − de la RAM.",
        SettingType.Integer, "1", Min: 1, Max: 64, Unit: "Go", Order: 94);

    public static readonly SettingDefinition CoresStep = new(
        "operations.nouvelle-vm.pas-vcpu", SettingGroups.Operations, "Nouvelle VM : pas des vCPU",
        "vCPU ajoutés ou retirés par les flèches + / − d'une VM (1 pour un LXC).",
        SettingType.Integer, "2", Min: 1, Max: 16, Unit: "vCPU", Order: 94);

    public static readonly SettingDefinition MemoryChoices = new(
        "operations.nouvelle-vm.ram-choix", SettingGroups.Operations, "Nouvelle VM : RAM en un clic",
        "Tailles de RAM proposées en pastilles pour une VM, en Go, séparées par des virgules (saisie libre à côté).",
        SettingType.Text, "2,4,8,16,32,64,128", Max: 100, Order: 94);

    public static readonly SettingDefinition LxcMemoryChoices = new(
        "operations.nouveau-lxc.ram-choix", SettingGroups.Operations, "Nouveau LXC : RAM en un clic",
        "Tailles de RAM proposées en pastilles pour un LXC, en Go, séparées par des virgules (saisie libre par 0,5 Go à côté).",
        SettingType.Text, "1,2,4,8,16,32", Max: 100, Order: 94);

    public static readonly SettingDefinition ExtraDisksMax = new(
        "operations.nouvelle-vm.disques-en-plus", SettingGroups.Operations, "Création : disques en plus, au plus",
        "Disques de données ajoutés au premier dans la fenêtre de création.",
        SettingType.Integer, "4", Min: 0, Max: 12, Unit: "disques", Order: 94);

    public static readonly SettingDefinition SeriesMax = new(
        "operations.nouvelle-vm.serie-max", SettingGroups.Operations, "VM d'un coup, au plus",
        "Nouvelle VM : nombre de VM créées en une fois (noms et IP suivants, une opération) ; à 1, une seule VM.",
        SettingType.Integer, "10", Min: 1, Max: 50, Unit: "VM", Public: true, Order: 94);

    public static readonly SettingDefinition CpuRatioWarning = new(
        "operations.nouvelle-vm.vcpu-par-coeur-orange", SettingGroups.Operations, "Création : vCPU par cœur en orange",
        "Rapport vCPU attribués / cœurs réels d'un nœud qui passe en orange (×3 : trois vCPU par cœur).",
        SettingType.Integer, "3", Min: 1, Max: 20, Unit: "×", Order: 94);

    public static readonly SettingDefinition CpuRatioFull = new(
        "operations.nouvelle-vm.vcpu-par-coeur-plein", SettingGroups.Operations, "Création : vCPU par cœur, anneau plein",
        "Rapport vCPU attribués / cœurs réels qui remplit l'anneau d'un nœud, en rouge.",
        SettingType.Integer, "4", Min: 1, Max: 20, Unit: "×", Order: 94);

    public static readonly SettingDefinition CpuTypeCacheMinutes = new(
        "operations.nouvelle-vm.type-cpu-relecture", SettingGroups.Operations, "Type de CPU : relecture des nœuds",
        "Processeurs des nœuds gardés ce temps pour choisir le type de CPU d'une VM (meilleur commun à tous les nœuds).",
        SettingType.Integer, "60", Min: 1, Max: 1440, Unit: "min", Order: 94);

    public static readonly SettingDefinition CloudInitUser = new(
        "operations.nouvelle-vm.cloud-init-utilisateur", SettingGroups.Operations, "Cloud-init : utilisateur proposé",
        "Compte proposé dans la fenêtre Cloud-init quand la VM n'en a pas.",
        SettingType.Text, "debian", Max: 32, Public: true, Order: 95);

    public static readonly SettingDefinition CloudInitDns = new(
        "operations.nouvelle-vm.cloud-init-dns", SettingGroups.Operations, "Cloud-init : serveurs DNS proposés",
        "Serveurs DNS proposés quand la VM n'en a pas, séparés par des virgules. Vide : ceux du nœud.",
        SettingType.Text, "", Max: 200, Public: true, Order: 96);

    public static readonly SettingDefinition CloudInitDomain = new(
        "operations.nouvelle-vm.cloud-init-domaine", SettingGroups.Operations, "Cloud-init : domaine de recherche proposé",
        "Domaine de recherche proposé quand la VM n'en a pas. Vide : celui du nœud.",
        SettingType.Text, "", Max: 253, Public: true, Order: 97);

    public static readonly SettingDefinition CloudInitUpgrade = new(
        "operations.nouvelle-vm.cloud-init-mise-a-jour", SettingGroups.Operations, "Cloud-init : mise à jour des paquets proposée",
        "Cochée d'office : les paquets sont mis à jour au premier démarrage.",
        SettingType.Boolean, "true", Public: true, Order: 98);

    public static readonly SettingDefinition ReadyAddressSeconds = new(
        "operations.nouvelle-vm.attente-ip", SettingGroups.Operations, "Prêt à l'emploi : attente de l'IP",
        "Nouvelle VM depuis un modèle prêt à l'emploi : temps laissé à l'agent QEMU pour donner l'IP de la VM démarrée (« prête : IP ») ; 0 : pas d'attente.",
        SettingType.Integer, "180", Min: 0, Max: 1800, Unit: "s", Order: 98);

    public static readonly SettingDefinition DiskWriteBack = new(
        "operations.nouveau-disque.write-back", SettingGroups.Operations, "Nouveau disque : cache write back",
        "Coché d'office sur chaque nouveau disque (case « Avancé ») : écritures plus rapides ; si le nœud tombe, les dernières sont perdues.",
        SettingType.Boolean, "true", Public: true, Order: 94);
}
