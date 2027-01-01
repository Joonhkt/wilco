namespace Entities.Services;

/// <summary>
///     The linked modules (a container per product) are closed unless the configuration of both processes opens them: no route, no port, no page. The core
///     reads it in <c>WilcoOptions.ModulesOpen</c>, the interface by this name.
/// </summary>
public static class OpenModules
{
    /// <summary>Name in the configuration (<c>Wilco__ModulesOpen</c> in the environment). Absent: closed.</summary>
    public const string Key = "Wilco:ModulesOpen";

    /// <summary>Address of their pages, and of each page of a module below it.</summary>
    public const string Pages = "/modules";

    /// <summary>Their routes on the core.</summary>
    public const string Routes = "/api/modules";
}
