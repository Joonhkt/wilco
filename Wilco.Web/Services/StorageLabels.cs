using Entities.Models;
using static Entities.Localization.Text;

namespace Wilco.Services;

/// <summary>Common labels of the storage windows (contents, retention).</summary>
public static class StorageLabels
{
    /// <summary>Content of a storage in plain words.</summary>
    public static string Content(string content) => content switch
    {
        "images" => T("Disques de VM"),
        "rootdir" => T("Conteneurs"),
        "backup" => T("Sauvegardes"),
        "iso" => "ISO",
        "vztmpl" => T("Modèles"),
        "snippets" => T("Extraits (snippets)"),
        "import" => T("Import"),
        _ => content
    };

    /// <summary>Backup retention choices.</summary>
    public static IReadOnlyList<SelectOption<string>> Retentions =>
    [
        new(StorageRetention.KeepAll, T("Tout garder")), new(StorageRetention.Last3, T("Les 3 dernières")), new(StorageRetention.Last7, T("Les 7 dernières")),
        new(StorageRetention.DailyWeeklyMonthly, T("7 jours, 4 semaines, 6 mois"))
    ];
}
