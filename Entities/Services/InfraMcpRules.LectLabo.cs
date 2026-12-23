using Entities.Models;
using System.Text.RegularExpressions;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Reads: Lab": the credentials of a Lab VM are told without the password, which never goes out to an agent (the person reads
///     it in the application).
/// </summary>
public static partial class InfraMcpRules
{
    [GeneratedRegex("^(RequestedById|CorrelationId|DatacenterId|\\w+Texts)$", RegexOptions.CultureInvariant)]
    private static partial Regex LaboJobHidden();

    /// <summary>Last job of an environment: its facts and steps, without the internal identifiers (person, request, datacenter: their names are there).</summary>
    public static string LaboJobText(JobDto? job, int limit) => Describe(job, limit, hidden: LaboJobHidden());

    /// <summary>
    ///     Lab pool: the datacenter and the environment by their name, without internal identifiers; the VM number only when it is known
    ///     (0: VM of another person, nothing to say).
    /// </summary>
    public static string LaboPoolText(LaboPoolDto pool, int limit)
    {
        ArgumentNullException.ThrowIfNull(pool);
        return Describe(new
        {
            pool.Configured, pool.Pool, Datacenter = pool.Datacenter?.Name,
            Vms = pool.Vms.Select(v => new
            {
                v.Name, VmId = v.VmId > 0 ? v.VmId : (int?)null, v.Status, v.Node, v.MemTotal, v.EnvironmentName, v.DeployedBy, v.ExpiresAt, v.DeleteAt,
                v.Mine, v.Shared
            }).ToList()
        }, limit);
    }

    /// <summary>Account of the VM and the reason why the password is absent; never the password itself.</summary>
    public static string LaboCredentials(LaboCredentialsDto credentials)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        return string.Format(C, Messages.Mcp_Lect_LaboCredentials, credentials.User);
    }

    /// <summary>
    ///     Lab quotas with the name of their role (the role code if its name is unknown), rebuilt like the API: built-in roles first
    ///     (in the order of <paramref name="builtIn" />), then the others by name.
    /// </summary>
    public static IReadOnlyList<LaboQuotaDto> LaboQuotasWithRoleNames(IReadOnlyList<LaboQuotaDto> quotas, Func<string, string?> roleName, IReadOnlyList<string> builtIn)
    {
        ArgumentNullException.ThrowIfNull(quotas);
        ArgumentNullException.ThrowIfNull(roleName);
        ArgumentNullException.ThrowIfNull(builtIn);
        return [.. quotas.Select(q => q with { RoleName = roleName(q.Profile) ?? q.Profile })
            .OrderBy(q => builtIn.ToList().IndexOf(q.Profile) is var rank and >= 0 ? rank : int.MaxValue)
            .ThenBy(q => q.RoleName, StringComparer.CurrentCultureIgnoreCase)];
    }
}
