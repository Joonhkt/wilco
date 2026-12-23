namespace Wilco.Api.Tests.Services;

/// <summary>
///     Entry nodes of the connection list: server cards (icon, short name, colored ping), never a line of
///     text; the one in service wears a crown and a ring; the full address remains in a tooltip and for screen readers.
/// </summary>
[TestFixture]
public sealed class ConnectionEntriesMarkupTests
{
    [Test]
    public void ConnectionPills_WhenEntriesAreListed_ShouldShowServerCardsWithACrownOnTheOneInUse()
    {
        var markup = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Shared/Components/Layout/ConnectionPills.razor"));
        var faults = new List<string>();
        foreach (var (part, why) in new[]
                 {
                     ("infra-entries", "liste de cartes"),
                     ("bi-hdd-rack-fill", "icône de serveur"),
                     ("infra-entry-crown", "couronne du nœud en service"),
                     ("En service (principal)", "infobulle de la couronne"),
                     ("ConnectivityRules.EntryShortName", "nom court"),
                     ("ConnectivityRules.EntryLatencyState", "ping coloré par le seuil réglé"),
                     ("ConnectivityRules.EntryVersionsDiffer", "version par carte seulement si elle diffère"),
                     ("title=\"@tip\"", "adresse complète en infobulle"),
                     ("visually-hidden", "texte complet pour les lecteurs d'écran")
                 })
        {
            if (!markup.Contains(part, StringComparison.Ordinal))
                faults.Add($"ConnectionPills.razor : {why} (« {part} »)");
        }

        if (markup.Contains("infra-item-entry", StringComparison.Ordinal))
            faults.Add("ConnectionPills.razor : l'ancienne ligne de texte « infra-item-entry » est revenue");
        Assert.That(faults, Is.Empty, string.Join("\n", faults));
    }
}
