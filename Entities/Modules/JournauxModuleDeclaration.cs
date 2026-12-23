namespace Entities.Modules;

/// <summary>Logs module: what it brings to the screens (services: <c>Wilco.Api/Modules/Journaux</c>).</summary>
public sealed class JournauxModuleDeclaration : ModuleDeclaration
{
    /// <summary>Pattern alert triggered in the last 24 hours.</summary>
    public const string LogAlertCheck = "log-alert";

    public override string Name => "Journaux";

    public override int Order => 10;

    public override IReadOnlyList<ModulePage> Pages { get; } =
        [new("/logs", "bi-journal-text", "Journaux", Constants.UserRoles.ReadLogs, "Lignes des nœuds, VM et conteneurs, alertes sur motif", "journaux")];

    public override IReadOnlyList<ModuleHealthCheck> HealthChecks { get; } =
    [
        new(LogAlertCheck, ["Un motif surveillé est revenu plus souvent que son seuil dans les journaux : lisez les lignes pour en trouver la cause."],
            "Alerte des Journaux")
    ];
}
