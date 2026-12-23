namespace Entities.Services;

/// <summary>Audit log limited by datacenter: pure core of what a person can read of it.</summary>
public static class AuditRules
{
    /// <summary>
    ///     Datacenters whose log a person can read: null if they read it in full ("everything"), otherwise their whole datacenters (empty list:
    ///     no entry). Entries without a datacenter or from a PBS server can only be read with "everything".
    /// </summary>
    public static IReadOnlyList<string>? AllowedDatacenters(AccessScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return scope.IsEverything ? null : scope.WholeDatacenters;
    }

    /// <summary>Can this entry be read? Without a datacenter: "everything" only.</summary>
    public static bool Sees(AccessScope scope, string? datacenterId) =>
        scope.IsEverything || (!string.IsNullOrEmpty(datacenterId) && scope.CoversDatacenter(datacenterId));
}
