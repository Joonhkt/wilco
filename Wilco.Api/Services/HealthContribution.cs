using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>
///     Health checks brought by a module: every concrete class of the assembly that implements this interface is
///     registered by default (like the <see cref="IHealthFix" /> actions) and read by <see cref="HealthService" /> for each datacenter, isolated
///     like the other checks (an exception gives "check not possible"). Its identifiers and explanations are declared in
///     <c>Entities/Modules</c> (<see cref="Entities.Modules.ModuleDeclaration.HealthChecks" />); its "Set up" action, if it has one, is an
///     <see cref="IHealthFix" /> of the module.
/// </summary>
internal interface IHealthContribution
{
    /// <summary>Name of the check for "Checks not done" (text in the current language).</summary>
    string Name { get; }

    /// <summary>Adds the items of this datacenter (texts in functions: called once per language).</summary>
    Task CheckDatacenterAsync(DatacenterRecord dc, HealthService.AddFinding add, CancellationToken ct);
}
