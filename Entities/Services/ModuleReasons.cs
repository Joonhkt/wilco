using Entities.Resources;

namespace Entities.Services;

/// <summary>What a person reads for the code with which a module refuses or fails: one list, for the core and for the page of the modules.</summary>
public static class ModuleReasons
{
    /// <summary>Null: the code alone does not say enough ("refused", "not-found"), the words of the module are shown.</summary>
    public static string? Sentence(string code) => code switch
    {
        "account-refused" => Messages.Module_Reason_AccountRefused,
        "arming-ended" => Messages.Module_Reason_ArmingEnded,
        "bad-account" => Messages.Module_Reason_BadAccount,
        "bad-address" => Messages.Module_Reason_BadAddress,
        "bad-argument" => Messages.Module_Reason_BadArgument,
        "bad-certificate" => Messages.Module_Reason_BadCertificate,
        "bad-key" => Messages.Module_Reason_BadKey,
        "bad-secret" => Messages.Module_Reason_BadSecret,
        "busy" => Messages.Module_Reason_Busy,
        "certificate" => Messages.Module_Reason_Certificate,
        "changed" => Messages.Module_Reason_Changed,
        "clear-address" => Messages.Module_Reason_ClearAddress,
        "docker-stopped" => Messages.Module_Reason_DockerStopped,
        "door-closed" => Messages.Module_Reason_DoorClosed,
        "first-contact" => Messages.Module_Reason_FirstContact,
        "fixed-place" => Messages.Module_Reason_FixedPlace,
        "forbidden-address" => Messages.Module_Reason_ForbiddenAddress,
        "host-key" => Messages.Module_Reason_HostKey,
        "no-answer" => Messages.Module_Reason_NoAnswer,
        "no-docker" => Messages.Module_Reason_NoDocker,
        "no-folder" => Messages.Module_Reason_NoFolder,
        "no-key" => Messages.Module_Reason_NoKey,
        "no-next-key" => Messages.Module_Reason_NoNextKey,
        "no-right" => Messages.Module_Reason_NoRight,
        "no-secret" or "secret-needed" => Messages.Module_Reason_SecretMissing,
        "no-ssh" => Messages.Module_Reason_NoSsh,
        "node-unreachable" => Messages.Module_Reason_NodeUnreachable,
        "not-now" => Messages.Module_Reason_NotNow,
        "not-released" => Messages.Module_Reason_NotReleased,
        "not-started" => Messages.Module_Reason_NotStarted,
        "other-host-key" => Messages.Module_Reason_OtherHostKey,
        "own-image" => Messages.Error_Module_OwnImage,
        "own-stack" => Messages.Module_Reason_OwnStack,
        "own-unknown" => Messages.Module_Reason_OwnUnknown,
        "port-not-allowed" => Messages.Module_Reason_PortNotAllowed,
        "read-only" => Messages.Module_Reason_ReadOnly,
        "still-needed" => Messages.Module_Reason_StillNeeded,
        "system" => Messages.Module_Reason_System,
        "timeout" or "too-slow" => Messages.Module_Reason_TooSlow,
        "too-many" => Messages.Module_Reason_TooMany,
        "unknown-place" => Messages.Error_Module_UnknownPlace,
        "unreachable" => Messages.Module_Reason_Unreachable,
        "writes-off" => Messages.Module_Reason_WritesOff,
        "wrong-line" => Messages.Module_Reason_WrongLine,
        "wrong-service" => Messages.Module_Reason_WrongService,
        _ => null
    };
}
