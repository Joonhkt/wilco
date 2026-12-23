using System.Globalization;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Deletion of the record of a client that was never deployed: what forbids it, and the name to retype.</summary>
public static class ClientSheetDeleteRules
{
    /// <summary>
    ///     The reason for the refusal, or null if the record can go: a destroyed client keeps its record (history), a machine in its pool or a
    ///     past deployment (even a failed one: "Abandon") or one in progress, an attached probe or portal account keep it too (the account
    ///     would open a record recreated under the same code).
    /// </summary>
    public static string? Blocker(string name, bool destroyed, int poolVms, bool hasDeploy, bool runInProgress, bool hasProbes, bool hasPortalAccount) =>
        destroyed ? F(Messages.ClientDelete_Error_Destroyed, name)
        : runInProgress ? F(Messages.ClientDelete_Error_Running, name)
        : poolVms > 0 ? F(Messages.ClientDelete_Error_Vms, name)
        : hasDeploy ? F(Messages.ClientDelete_Error_Deployed, name)
        : hasProbes ? F(Messages.ClientDelete_Error_Probes, name)
        : hasPortalAccount ? F(Messages.ClientDelete_Error_PortalAccount, name)
        : null;

    /// <summary>The client name retyped (shared rule <see cref="ConfirmNameRules" />, the same as on screen).</summary>
    public static bool Confirmed(string name, string? typed) => ConfirmNameRules.Matches(typed, name);

    private static string F(string format, params object[] args) => string.Format(CultureInfo.CurrentCulture, format, args);
}
