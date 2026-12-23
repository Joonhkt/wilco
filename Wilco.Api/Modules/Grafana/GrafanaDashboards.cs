using System.Text.Json;
using Entities.Services;

namespace Wilco.Api.Modules.Grafana;

/// <summary>Tableau Grafana fourni : identifiant fixe, titre, JSON, empreinte.</summary>
internal sealed record GrafanaDashboard(string Uid, string Title, string Json, string Hash);

/// <summary>The four provided dashboards (JSON files of <c>Modules/Grafana/Dashboards</c>, embedded), in the order of the screen.</summary>
internal static class GrafanaDashboards
{
    private static readonly string[] _Order = ["wilco-problemes", "wilco-sante", "wilco-sauvegardes", "wilco-marge"];

    public static IReadOnlyList<GrafanaDashboard> All { get; } = Load();

    private static List<GrafanaDashboard> Load()
    {
        var assembly = typeof(GrafanaDashboards).Assembly;
        var list = new List<GrafanaDashboard>();
        foreach (var uid in _Order)
        {
            using var stream = assembly.GetManifestResourceStream($"Grafana.{uid}.json") ?? throw new InvalidOperationException($"Tableau Grafana absent : {uid}");
            using var reader = new StreamReader(stream);
            var json = reader.ReadToEnd();
            using var document = JsonDocument.Parse(json);
            var title = document.RootElement.GetProperty("title").GetString() ?? uid;
            if (document.RootElement.GetProperty("uid").GetString() != uid)
                throw new InvalidOperationException($"Identifiant fixe changé : {uid}");
            list.Add(new GrafanaDashboard(uid, title, json, ObservabiliteRules.Hash(json)));
        }

        return list;
    }
}
