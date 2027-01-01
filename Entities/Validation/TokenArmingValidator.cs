using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Entities.Validation;

/// <summary>
///     Arming request of an API token: known actions, valid VMs, target node for a migration only, bounded duration. The actions of
///     MCP tools (<see cref="TokenArmingGesture.McpOnly" />) can only be requested through these tools ("tool"); an action on the
///     datacenter (create, receive) designates its VM by its name, alone in its request.
/// </summary>
public static class TokenArmingValidator
{
    /// <summary>Maximum length of a VM name in a request (validation bound, like that of a Proxmox name).</summary>
    private const int MaxNameLength = 63;

    public static string? Create(TokenArmingRequestCreate request, long maxMinutes, bool tool = false)
    {
        ArgumentNullException.ThrowIfNull(request);
        // Lists written as "null" in the JSON: empty (never a 500 error further on).
        request = Normalized(request);
        if (request.Gestures is not { Count: > 0 })
            return Messages.Error_TokenArming_NoGesture;
        if (request.Gestures.FirstOrDefault(g => TokenArmingRules.FindGesture(g) is not { } found || (found.McpOnly && !tool)) is { } unknown)
            return string.Format(CultureInfo.CurrentCulture, Messages.Error_TokenArming_UnknownGesture, unknown);
        // Free command: alone in its request, on one VM (and at most one Docker container), with its exact text. Any other action carries the call of its tool, never a text from the API.
        var withContent = request.Gestures.Any(g => TokenArmingRules.FindGesture(g)?.WithContent == true);
        if (withContent
                ? request.Gestures.Count != 1 || request.VmIds is not [_] || request.Names.Count > 1 || !request.Names.All(TokenArmingRules.IsDockerName)
                : request.Content is not null && !tool)
            return Messages.Error_TokenArming_NoObject;
        if (withContent && GuestCommandRules.Problem(request.Content, GuestCommandRules.MaxCommandBytes) is { } problem)
            return problem;
        var onDatacenter = request.Gestures.Count(g => TokenArmingRules.FindGesture(g)?.OnDatacenter == true);
        if (onDatacenter > 0)
        {
            // One name per request, without an existing VM: the request page says what will be created or received.
            // Card pinning: alone in its request, the node and the cards named ("pve1 : enp1s0 → nic0").
            // Action of a Health point: alone too, the point, the target and the action named ("Paris : pve1 → Free").
            var pin = request.Gestures.Contains(TokenArmingRules.NicPin, StringComparer.Ordinal);
            var fix = request.Gestures.Contains(TokenArmingRules.HealthFix, StringComparer.Ordinal);
            // Datacenter object that is not a VM (write MCP tools: HA rule, ISO, job, fingerprint): alone in its request, free name without a comma.
            var free = request.Gestures.Any(g => TokenArmingRules.FindGesture(g)?.FreeName == true);
            return onDatacenter != request.Gestures.Count || request.VmIds is { Count: > 0 } || request.Names is not [{ Length: > 0 } name]
                   || (pin ? request.Gestures.Count != 1 || !TokenArmingRules.IsNicPinName(name)
                       : fix ? request.Gestures.Count != 1 || !TokenArmingRules.IsHealthFixName(name)
                       : free ? request.Gestures.Count != 1 || !TokenArmingRules.IsObjectName(name)
                       : name.Length > MaxNameLength || ProxmoxValidator.GuestName(name) is not null)
                ? Messages.Error_TokenArming_NoObject
                : Minutes(request, maxMinutes);
        }

        // Named item of a VM (Docker container of restart_container): one VM, one name, and this action alone. Free name (Docker and
        // Datacenters MCP tools: stack or containers and their action): without a comma, like a datacenter object. apply_tool tool: a single
        // named tool, on one or several VMs.
        if (request.Names is { Count: > 0 } && !withContent
            && !(request.Gestures.All(g => TokenArmingRules.FindGesture(g)?.Named == true)
                 && (request.VmIds is [_] || (request.Gestures is [TokenArmingRules.ToolApply] && request.VmIds is { Count: > 0 })) && request.Names is [var element]
                 && (request.Gestures.All(g => TokenArmingRules.FindGesture(g)?.FreeName == true)
                     ? TokenArmingRules.IsObjectName(element)
                     : TokenArmingRules.IsDockerName(element))))
            return Messages.Error_TokenArming_NoObject;
        if (request.VmIds is not { Count: > 0 })
            return Messages.Error_TokenArming_NoObject;
        if (request.VmIds.Distinct().Count() > TokenArmingRules.MaxObjects)
            return string.Format(CultureInfo.CurrentCulture, Messages.Error_TokenArming_TooManyObjects, TokenArmingRules.MaxObjects);
        // Any then First: the out-of-bounds number 0 is not taken for "nothing found".
        if (request.VmIds.Any(id => id is < NewVmRules.MinVmId or > NewVmRules.MaxVmId))
            return string.Format(CultureInfo.CurrentCulture, Messages.Error_TokenArming_BadVmId,
                request.VmIds.First(id => id is < NewVmRules.MinVmId or > NewVmRules.MaxVmId));
        if (!string.IsNullOrEmpty(request.TargetNode))
        {
            if (!request.Gestures.Contains(TokenArmingRules.Migrate, StringComparer.Ordinal))
                return Messages.Error_TokenArming_TargetWithoutMigrate;
            if (ProxmoxValidator.NodeName(request.TargetNode) is { } nodeError)
                return nodeError;
        }

        return Minutes(request, maxMinutes);
    }

    /// <summary>The request with its absent lists ("null" in the JSON) replaced by empty lists.</summary>
    public static TokenArmingRequestCreate Normalized(TokenArmingRequestCreate request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Gestures is null || request.VmIds is null || request.Names is null
            ? request with { Gestures = request.Gestures ?? [], VmIds = request.VmIds ?? [], Names = request.Names ?? [] }
            : request;
    }

    private static string? Minutes(TokenArmingRequestCreate request, long maxMinutes) =>
        request.Minutes is { } minutes && (minutes < 1 || minutes > maxMinutes)
            ? string.Format(CultureInfo.CurrentCulture, Messages.Error_TokenArming_Minutes, maxMinutes)
            : null;
}
