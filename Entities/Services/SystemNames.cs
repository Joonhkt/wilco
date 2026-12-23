namespace Entities.Services;

/// <summary>
///     Name of an operating system without its build (Vulnerabilities report: one group per system, not per build):
///     "Windows Server" "2022 (build 20348.2700)" → "Windows Server 2022"; Ubuntu and Alpine keep two numbers ("22.04", "3.19"),
///     the others the first one ("Debian 12", "AlmaLinux 9"). The rest ("build 20348.2700", "12.5") is shown in the VM row. Pure core, tested.
/// </summary>
public static class SystemNames
{
    /// <summary>System version, without build: "2022", "2012 R2", "22.04", "12".</summary>
    public static string Version(string name, string version)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(version);
        var bare = WithoutBuild(version);
        if (name.StartsWith("Windows", StringComparison.OrdinalIgnoreCase))
            return bare;
        var parts = bare.Split('.');
        var kept = name.StartsWith("Ubuntu", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Alpine", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
        return string.Join('.', parts.Take(kept));
    }

    /// <summary>Group name: "Windows Server 2022", "Debian 12".</summary>
    public static string Name(string name, string version) => $"{name} {Version(name, version)}".Trim();

    /// <summary>
    ///     What distinguishes the VM in its group: "build 20348.2700" (Windows), the full version ("12.5") if it goes further; null otherwise.
    /// </summary>
    public static string? Build(string name, string version)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(version);
        var open = version.IndexOf("(build ", StringComparison.Ordinal);
        if (open >= 0)
            return version[(open + 1)..].TrimEnd(')').Trim();
        var bare = version.Trim();
        return bare.Length > 0 && bare != Version(name, version) ? bare : null;
    }

    private static string WithoutBuild(string version)
    {
        var open = version.IndexOf("(build ", StringComparison.Ordinal);
        return (open >= 0 ? version[..open] : version).Trim();
    }
}
