namespace Entities.Services;

/// <summary>
///     CRUSH rules tab of the Ceph page: "crush-rule-new" (simple replicated rule), "crush-rule-rm" (rule removed, Ceph refuses a
///     rule in use), "crush-rule-rename". Arguments checked by <see cref="CephCrushRuleRules" />, then by the script with the same
///     forms. Messages in ASCII, without accents even in the comments.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that knows the three CRUSH rule commands: any application version (an old integer does not know them).</summary>
    public const int CrushRulesSince = NodeScriptVersion.AppBase;
}
