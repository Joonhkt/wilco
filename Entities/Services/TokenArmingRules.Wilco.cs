using Entities.Constants;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Arming actions of the MCP tools that only write in the application but reach a production: connection or removal of a datacenter or a PBS,
///     maintenance SSH key, team keys ticked by default, new client, job, schedules, notifications, Docker connection. The screen does not arm them,
///     a person is already there; a key asks one. Each carries the number of the same on-screen action (docs/numeros.md, no new one).
/// </summary>
public static partial class TokenArmingRules
{
    // ------------------------------------------------------------------ MCP tools: writes in the application
    public const string DatacenterConnection = "datacenter-connection";
    public const string DatacenterDelete = "datacenter-delete";
    public const string PbsConnection = "pbs-connection";
    public const string PbsDelete = "pbs-delete";
    public const string NodeSshKeyDelete = "node-ssh-key-delete";
    public const string TeamKeyDefault = "team-key-default";
    public const string ClientDeploy = "client-deploy";
    public const string JobCancel = "job-cancel";
    public const string MaintenanceUnschedule = "maintenance-unschedule";
    public const string PlannerDelete = "planner-delete";
    public const string PlannerResume = "planner-resume";
    public const string NotificationsSilence = "notifications-silence";
    public const string DockerForget = "docker-forget";

    private static IEnumerable<TokenArmingGesture> WilcoGestures() =>
    [
        Named(DatacenterConnection, 75, Messages.TokenArming_Gesture_DatacenterConnection),
        Named(DatacenterDelete, 73, Messages.TokenArming_Gesture_DatacenterDelete),
        Named(PbsConnection, 75, Messages.TokenArming_Gesture_PbsConnection),
        Named(PbsDelete, 73, Messages.TokenArming_Gesture_PbsDelete),
        Named(NodeSshKeyDelete, 52, Messages.TokenArming_Gesture_NodeSshKeyDelete),
        Named(TeamKeyDefault, 55, Messages.TokenArming_Gesture_TeamKeyDefault),
        Named(ClientDeploy, 88, Messages.TokenArming_Gesture_ClientDeploy),
        Named(JobCancel, 98, Messages.TokenArming_Gesture_JobCancel),
        Named(MaintenanceUnschedule, 87, Messages.TokenArming_Gesture_MaintenanceUnschedule),
        Named(PlannerDelete, 83, Messages.TokenArming_Gesture_PlannerDelete),
        Named(PlannerResume, 86, Messages.TokenArming_Gesture_PlannerResume),
        Named(NotificationsSilence, 57, Messages.TokenArming_Gesture_NotificationsSilence),
        new(DockerForget, 73, Messages.TokenArming_Gesture_DockerForget, McpOnly: true)
    ];

    /// <summary>Capability checked by the API action each one takes up; null: not an action of this group.</summary>
    private static string? WilcoCapability(string gesture) => gesture switch
    {
        DatacenterConnection or DatacenterDelete or PbsConnection or PbsDelete => Capabilities.Datacenters,
        NodeSshKeyDelete => Capabilities.IntegrationsManage,
        TeamKeyDefault => Capabilities.SettingsManage,
        ClientDeploy => Capabilities.ClientsDeploy,
        JobCancel => Capabilities.TasksStop,
        MaintenanceUnschedule or PlannerDelete or PlannerResume or NotificationsSilence => Capabilities.NodesMaintenance,
        DockerForget => Capabilities.VmConfig,
        _ => null
    };
}
