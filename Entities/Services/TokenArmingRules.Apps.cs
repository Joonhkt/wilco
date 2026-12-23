using Entities.Constants;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Arming action of the MCP tool install_app_template (1788, docs/numeros.md): on the VM, named by the template key; an approval or
///     a mandate only holds for this template.
/// </summary>
public static partial class TokenArmingRules
{
    public const string AppInstall = "app-install";

    private static IEnumerable<TokenArmingGesture> AppGestures() =>
        [new(AppInstall, 88, Messages.TokenArming_Gesture_AppInstall, McpOnly: true, Named: true)];

    /// <summary>Capability that opens this action: "Install an app" (the lab is judged by the service).</summary>
    private static string? AppCapability(string gesture) => gesture is AppInstall ? Capabilities.AppInstall : null;
}
