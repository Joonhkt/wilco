using Entities.Constants;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Arming actions of the MCP tools of the "Sensitive: clients and portal" groups: each carries the code of the same on-screen
///     action (docs/numeros.md, object 51, no new one) and only holds for the tool that requested it (never recognized by the veto). From the
///     page of a client, the request targets the client (<see cref="Models.TokenArmingTarget.Client" />); taking over a detected client and deploying the
///     network of a client target the datacenter, like their screen. The object is named: the button, the operation, the task, the VM or the code.
/// </summary>
public static partial class TokenArmingRules
{
    // ------------------------------------------------------------------ outils MCP : clients
    public const string ClientRelaunch = "client-relaunch";
    public const string ClientSequence = "client-sequence";
    public const string ClientCheck = "client-check";
    public const string ClientRun = "client-run";
    public const string ClientRunStop = "client-run-stop";
    public const string ClientDestroy = "client-destroy";
    public const string ClientStart = "client-start";
    public const string ClientShutdown = "client-shutdown";
    public const string ClientReboot = "client-reboot";
    public const string ClientDeployRetry = "client-deploy-retry";
    public const string ClientSheetDelete = "client-sheet-delete";
    public const string ClientTakeOver = "client-take-over";
    public const string ClientNetwork = "client-network";

    private static IEnumerable<TokenArmingGesture> SClientsGestures() =>
    [
        Named(ClientRelaunch, 52, Messages.TokenArming_Gesture_ClientRelaunch),
        Named(ClientSequence, 51, Messages.TokenArming_Gesture_ClientSequence),
        Named(ClientCheck, 93, Messages.TokenArming_Gesture_ClientCheck),
        Named(ClientRun, 52, Messages.TokenArming_Gesture_ClientRun),
        Named(ClientRunStop, 54, Messages.TokenArming_Gesture_ClientRunStop),
        Named(ClientDestroy, 73, Messages.TokenArming_Gesture_ClientDestroy),
        Named(ClientStart, 11, Messages.TokenArming_Gesture_ClientStart),
        Named(ClientShutdown, 12, Messages.TokenArming_Gesture_ClientShutdown),
        Named(ClientReboot, 13, Messages.TokenArming_Gesture_ClientReboot),
        Named(ClientDeployRetry, 58, Messages.TokenArming_Gesture_ClientDeployRetry),
        Named(ClientSheetDelete, 74, Messages.TokenArming_Gesture_ClientSheetDelete),
        Named(ClientTakeOver, 79, Messages.TokenArming_Gesture_ClientTakeOver),
        Named(ClientNetwork, 56, Messages.TokenArming_Gesture_ClientNetwork)
    ];

    /// <summary>Action on a client or on the clients' datacenter: the object (button, operation, VM, code) freely named in the request.</summary>
    private static TokenArmingGesture Named(string id, int function, string label) => new(id, function, label, McpOnly: true, OnDatacenter: true, FreeName: true);

    /// <summary>Capability (Permissions page) of the API action that each action of these groups takes up; null for an unknown action.</summary>
    private static string? SClientsCapability(string gesture) => gesture switch
    {
        ClientRelaunch or ClientCheck or ClientRun or ClientRunStop or ClientStart or ClientShutdown or ClientReboot => Capabilities.ClientsOperate,
        ClientSequence => Capabilities.ClientsUpdate,
        ClientDestroy => Capabilities.ClientsDestroy,
        ClientDeployRetry or ClientNetwork => Capabilities.ClientsDeploy,
        ClientSheetDelete or ClientTakeOver => Capabilities.ClientsRegistry,
        _ => null
    };
}
