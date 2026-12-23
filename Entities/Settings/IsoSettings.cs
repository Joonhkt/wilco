using Entities.Models;

namespace Entities.Settings;

/// <summary>"ISO" page and CD drive of VMs: storage of the ISOs, size, timeout and margin of an upload or a move, address of the VirtIO drivers.</summary>
public static class IsoSettings
{
    public static readonly SettingDefinition Storage = new(
        "operations.iso.stockage", SettingGroups.Operations, "ISO : stockage",
        "Stockage où la page ISO envoie les images. Vide : celui qui en contient déjà le plus.",
        SettingType.Text, "", Max: 64, Order: 96);

    public static readonly SettingDefinition UploadMaxGb = new(
        "operations.iso.taille-max", SettingGroups.Operations, "ISO : taille maximale d'un envoi",
        "Taille maximale d'une ISO envoyée depuis le poste.",
        SettingType.Integer, "10", Min: 1, Max: 100, Unit: "Go", Order: 97);

    public static readonly SettingDefinition UploadMinutes = new(
        "operations.iso.delai-envoi", SettingGroups.Operations, "ISO : délai d'un envoi",
        "Temps laissé à un envoi depuis le poste jusqu'à Proxmox.",
        SettingType.Integer, "60", Min: 5, Max: 600, Unit: "min", Order: 98);

    public static readonly SettingDefinition RootMarginPercent = new(
        "operations.iso.marge-systeme", SettingGroups.Operations, "ISO : marge du disque système",
        "Part du disque système du nœud laissée libre après un envoi (le fichier y passe avant le stockage).",
        SettingType.Integer, "10", Min: 1, Max: 50, Unit: "%", Order: 98);

    public static readonly SettingDefinition MoveMinutes = new(
        "operations.iso.delai-deplacement", SettingGroups.Operations, "ISO : délai d'un déplacement",
        "Temps laissé à une ISO déplacée ou copiée vers un autre stockage (copie et vérification de la somme), par ISO.",
        SettingType.Integer, "120", Min: 5, Max: 1440, Unit: "min", Order: 99);

    public static readonly SettingDefinition MoveMarginPercent = new(
        "operations.iso.marge-deplacement", SettingGroups.Operations, "ISO : marge du stockage cible",
        "Part du stockage cible laissée libre après un déplacement ou une copie d'ISO.",
        SettingType.Integer, "5", Min: 0, Max: 50, Unit: "%", Order: 99);

    public static readonly SettingDefinition DriversUrl = new(
        "operations.iso.pilotes-virtio", SettingGroups.Operations, "ISO : adresse des pilotes VirtIO",
        "Adresse proposée par « Pilotes VirtIO » (téléchargée par Proxmox).",
        SettingType.Text, "https://fedorapeople.org/groups/virt/virtio-win/direct-downloads/stable-virtio/virtio-win.iso", Max: 500, Order: 99);

    public static readonly SettingDefinition ContentCacheSeconds = new(
        "operations.iso.contenu-garde", SettingGroups.Operations, "ISO : contenu des stockages gardé",
        "La page ISO reprend la liste des fichiers de chaque stockage lue depuis moins de ce délai ; un envoi, une suppression, un renommage ou « Actualiser » la relit. 0 : relue à chaque ouverture.",
        SettingType.Integer, "30", Min: 0, Max: 600, Unit: "s", Order: 99);
}
