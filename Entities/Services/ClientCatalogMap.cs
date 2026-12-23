using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Band of the catalog map: the rows of a band follow one another, a thin line separates two bands.</summary>
public enum ClientCatalogLane
{
    /// <summary>Update and maintenance (on the client page).</summary>
    Fiche,

    /// <summary>Deployment (New client wizard) and destruction (destruction area of the client page).</summary>
    Lifecycle,

    /// <summary>Templates of the clients' Semaphore project that are not in the catalog yet.</summary>
    Proposal
}

/// <summary>Where an operation appears for support staff.</summary>
public enum ClientCatalogPlace
{
    /// <summary>Block of its category on the client page (update, maintenance).</summary>
    Fiche,

    /// <summary>L'assistant Nouveau client.</summary>
    DeployWizard,

    /// <summary>The destruction area of the client page.</summary>
    DestroyZone,

    /// <summary>Disabled operation: on no client page.</summary>
    Disabled,

    /// <summary>Active, but another operation of the same category (deployment, destruction) comes first: never launched.</summary>
    Unused,

    /// <summary>Template not in the catalog yet: the suggested category.</summary>
    Proposal
}

/// <summary>A row of the map: a Semaphore template, the button it becomes (or the suggestion), and where it appears.</summary>
/// <param name="Lane">Band of the map.</param>
/// <param name="Operation">Operation of the catalog (null for a suggestion).</param>
/// <param name="Proposal">Operation suggested for a template not in the catalog yet (null otherwise).</param>
/// <param name="TemplateId">Number of the Semaphore template.</param>
/// <param name="TemplateName">Name of the template.</param>
/// <param name="Category">Category (of the operation or suggested).</param>
/// <param name="Place">Where it appears.</param>
/// <param name="PlaceLabel">Short label of the place ("Page · Maintenance", "New client wizard"…).</param>
public sealed record ClientCatalogMapRow(
    ClientCatalogLane Lane,
    ClientOperationDto? Operation,
    ClientOperationUpsertRequest? Proposal,
    int TemplateId,
    string TemplateName,
    ClientOperationCategory Category,
    ClientCatalogPlace Place,
    string PlaceLabel);

/// <summary>
///     Pure core of the operation catalog map ("from template to button"): each operation placed in its band (client page, life
///     cycle), where it appears (block of the client page, wizard, destruction area, disabled, unused), then the templates not in the
///     catalog yet with the suggested category.
/// </summary>
public static class ClientCatalogMap
{
    private static readonly ClientOperationCategory[] _CategoryOrder =
    [
        ClientOperationCategory.Update, ClientOperationCategory.Maintenance, ClientOperationCategory.Deploy, ClientOperationCategory.Destroy
    ];

    /// <summary>
    ///     Rows of the map: the operations of the catalog by band (active first, then by category, rank and label), then the
    ///     suggestions for the templates missing from the catalog (in template order).
    /// </summary>
    public static IReadOnlyList<ClientCatalogMapRow> Rows(IEnumerable<ClientOperationDto> catalog, IEnumerable<ClientCatalogProposalDto>? proposals = null)
    {
        var operations = catalog.ToList();
        var firstDeploy = ClientOperationRules.First(operations, ClientOperationCategory.Deploy);
        var firstDestroy = ClientOperationRules.First(operations, ClientOperationCategory.Destroy);
        var rows = operations
            .Select(o => Row(o, firstDeploy, firstDestroy))
            .OrderBy(r => r.Lane)
            .ThenBy(r => r.Operation!.Active ? 0 : 1)
            .ThenBy(r => Array.IndexOf(_CategoryOrder, r.Category))
            .ThenBy(r => r.Operation!.SortOrder)
            .ThenBy(r => r.Operation!.Label, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(r => r.Operation!.Id)
            .ToList();

        foreach (var proposal in (proposals ?? []).Where(p => !p.Known))
        {
            var op = proposal.Operation;
            rows.Add(new ClientCatalogMapRow(ClientCatalogLane.Proposal, null, op, op.TemplateId, op.TemplateName, op.Category, ClientCatalogPlace.Proposal, F(Messages.ClientCatalogMap_Place_Proposal, ClientOperationRules.CategoryLabel(op.Category))));
        }

        return rows;
    }

    /// <summary>Band of a category.</summary>
    public static ClientCatalogLane Lane(ClientOperationCategory category) => category switch
    {
        ClientOperationCategory.Deploy or ClientOperationCategory.Destroy => ClientCatalogLane.Lifecycle,
        _ => ClientCatalogLane.Fiche
    };

    private static ClientCatalogMapRow Row(ClientOperationDto operation, ClientOperationDto? firstDeploy, ClientOperationDto? firstDestroy)
    {
        var place = !operation.Active
            ? ClientCatalogPlace.Disabled
            : operation.Category switch
            {
                ClientOperationCategory.Deploy => operation.Id == firstDeploy?.Id ? ClientCatalogPlace.DeployWizard : ClientCatalogPlace.Unused,
                ClientOperationCategory.Destroy => operation.Id == firstDestroy?.Id ? ClientCatalogPlace.DestroyZone : ClientCatalogPlace.Unused,
                _ => ClientCatalogPlace.Fiche
            };
        return new ClientCatalogMapRow(Lane(operation.Category), operation, null, operation.TemplateId, operation.TemplateName, operation.Category, place,
            PlaceLabel(place, operation.Category));
    }

    /// <summary>Short label of the place of an operation.</summary>
    public static string PlaceLabel(ClientCatalogPlace place, ClientOperationCategory category) => place switch
    {
        ClientCatalogPlace.Fiche => F(Messages.ClientCatalogMap_Place_Fiche, ClientOperationRules.CategoryLabel(category)),
        ClientCatalogPlace.DeployWizard => Messages.ClientCatalogMap_Place_DeployWizard,
        ClientCatalogPlace.DestroyZone => Messages.ClientCatalogMap_Place_DestroyZone,
        ClientCatalogPlace.Unused => Messages.ClientCatalogMap_Place_Unused,
        ClientCatalogPlace.Proposal => F(Messages.ClientCatalogMap_Place_Proposal, ClientOperationRules.CategoryLabel(category)),
        _ => Messages.ClientCatalogMap_Place_Disabled
    };

    /// <summary>Tooltip of a card: "Edit "label"", followed by the parameters asked for ("*" if required).</summary>
    public static string EditTitle(string label, IEnumerable<ClientOperationParameter> parameters)
    {
        var asked = ClientOperationRules.Asked(parameters);
        return asked.Count == 0
            ? F(Messages.ClientCatalogMap_Edit, label)
            : F(Messages.ClientCatalogMap_EditWithParameters, label, string.Join(", ", asked.Select(p => p.Required ? p.Label + " *" : p.Label)));
    }
}
