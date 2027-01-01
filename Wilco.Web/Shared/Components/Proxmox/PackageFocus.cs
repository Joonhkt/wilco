using Entities.Services;
using static Entities.Localization.Text;

namespace Wilco.Shared.Components.Proxmox;

/// <summary>Package opened from a vulnerability: its name, the fixing version, the packages of the same source, the fixed vulnerabilities.</summary>
public sealed record PackageFocus(string Package, string? Version, IReadOnlyList<string> Packages, int Fixes)
{
    /// <summary>Opened from a Windows vulnerability (MSRC): KBs, not packages.</summary>
    public bool IsKb => Packages.All(p => p.StartsWith("KB", StringComparison.Ordinal));

    public string Hint =>
        IsKb ? (Packages.Count == 1 ? T("la KB qui corrige, elle seule") : T("les {0} KB qui corrigent, elles seules", Packages.Count))
        : Version is { } v ? T("vers {0}", v) : T("vers la version qui corrige");

    public string Detail
    {
        get
        {
            // "Fix" of the checked VMs (report): their packages or KBs, without a common vulnerability count.
            if (Fixes == 0)
                return ObjectList.Values(Packages);
            var others = Packages.Where(p => p != Package).ToList();
            var fixes = Fixes == 1 ? T("corrige 1 faille") : T("corrige {0} failles", Fixes);
            return others.Count == 0 ? fixes : IsKb ? T("{0}, avec {1}", fixes, ObjectList.Values(others)) : T("{0}, avec {1} (même source)", fixes, ObjectList.Values(others));
        }
    }
}
