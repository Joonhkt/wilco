using Entities.Constants;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Arming actions of the MCP tools of the "Sensitive actions: Docker" and "Datacenters" groups: each carries the code of the
///     same on-screen action (docs/numeros.md, no new one: clean up 37, update 81, delete 73, bulk 97, create 71,
///     files and apply 51, roll back 42, copy 72; datacenter changed 75), only holds for the tool that requested it (never recognized
///     by the veto) and names its object in the request: the stack or the container (and the action of a bulk action) on the host VM, or the
///     datacenter that leaves production.
/// </summary>
public static partial class TokenArmingRules
{
    // ------------------------------------------------------------------ outils MCP : Docker
    public const string DockerBulkPower = "docker-bulk-power";
    public const string DockerUpdate = "docker-update";
    public const string DockerRemove = "docker-remove";
    public const string DockerBulkChange = "docker-bulk-change";
    public const string DockerStackCreate = "docker-stack-create";
    public const string DockerFiles = "docker-files";
    public const string DockerApply = "docker-apply";
    public const string DockerRevert = "docker-revert";
    public const string DockerClean = "docker-clean";
    public const string DockerStackCopy = "docker-stack-copy";

    // ------------------------------------------------------------------ outils MCP : datacenters
    public const string DatacenterEdit = "datacenter-edit";

    private static IEnumerable<TokenArmingGesture> SDockerGestures() =>
    [
        new(DockerBulkPower, 97, Messages.TokenArming_Gesture_DockerBulkPower, McpOnly: true, Named: true, FreeName: true),
        new(DockerUpdate, 81, Messages.TokenArming_Gesture_DockerUpdate, McpOnly: true, Named: true, FreeName: true),
        new(DockerRemove, 73, Messages.TokenArming_Gesture_DockerRemove, McpOnly: true, Named: true, FreeName: true),
        new(DockerBulkChange, 97, Messages.TokenArming_Gesture_DockerBulkChange, McpOnly: true, Named: true, FreeName: true),
        new(DockerStackCreate, 71, Messages.TokenArming_Gesture_DockerStackCreate, McpOnly: true, Named: true, FreeName: true),
        new(DockerFiles, 51, Messages.TokenArming_Gesture_DockerFiles, McpOnly: true, Named: true, FreeName: true),
        new(DockerApply, 51, Messages.TokenArming_Gesture_DockerApply, McpOnly: true, Named: true, FreeName: true),
        new(DockerRevert, 42, Messages.TokenArming_Gesture_DockerRevert, McpOnly: true, Named: true, FreeName: true),
        new(DockerClean, 37, Messages.TokenArming_Gesture_DockerClean, McpOnly: true),
        new(DockerStackCopy, 72, Messages.TokenArming_Gesture_DockerStackCopy, McpOnly: true, Named: true, FreeName: true),
        new(DatacenterEdit, 75, Messages.TokenArming_Gesture_DatacenterEdit, McpOnly: true, OnDatacenter: true, FreeName: true),
    ];

    /// <summary>Capability checked by the API for these actions (that of the action taken up); null: not an action of these groups.</summary>
    private static string? SDockerCapability(string gesture) => gesture switch
    {
        DockerBulkPower => Capabilities.VmPower,
        DockerUpdate or DockerRemove or DockerBulkChange or DockerRevert or DockerClean or DockerStackCopy => Capabilities.VmConfig,
        DockerStackCreate or DockerFiles or DockerApply => Capabilities.VmCommand,
        DatacenterEdit => Capabilities.Datacenters,
        _ => null
    };
}
