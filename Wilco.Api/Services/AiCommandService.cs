using System.Globalization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     "Run" a read command proposed by the AI. The conversation is the person's and targets this VM; the VM is
///     read again (current node); the command is checked again here (<see cref="AiCommandRules.ReadOnlyTokens" />), then by the node script
///     ("run-readonly"). On the node, the "Node maintenance" function on the datacenter is required in addition to "VM console". The SSH
///     key arms and audits (success and failure); a refusal before any launch is audited too. The output (secrets masked, 64 KB at most) is
///     kept with the conversation.
/// </summary>
public interface IAiCommandService
{
    Task<AiCommandRunDto> RunAsync(string datacenterId, int vmId, AiCommandRequest request, AppUser user, CancellationToken ct);
}

internal sealed class AiCommandService(
    IAiExplainService ai,
    IInventoryService inventory,
    NodeSshService ssh,
    IAccessContext access,
    IAuditService audit,
    TimeProvider time) : IAiCommandService
{
    public async Task<AiCommandRunDto> RunAsync(string datacenterId, int vmId, AiCommandRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var target = await ai.TargetAsync(request.ConversationId, user, ct);
        if (target is null || target.VmId != vmId)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.AiCommand_WrongTarget, vmId));

        var context = await inventory.FindFreshGuestAsync(datacenterId, vmId, ct);
        // Same VM number on another datacenter: it is not the conversation's VM.
        if (!string.Equals(context.Datacenter.Id, target.DatacenterId, StringComparison.Ordinal))
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.AiCommand_WrongTarget, vmId));
        var guest = context.Guest;
        // Only spaces are trimmed: a \r or \n at the end of a command gets it refused, never "clean up" then run.
        var command = (request.Command ?? "").Trim(' ');
        var where = AiCommandRules.Where(command, hasGuest: true, hasNode: true);
        var onHost = where == AiCommandWhere.Host;
        var place = onHost ? guest.Node : $"{(guest.Type == GuestType.Lxc ? "CT" : "VM")} {guest.VmId} {guest.Name}";
        var details = string.Format(CultureInfo.CurrentCulture, Messages.AiCommand_Audit, AiCommandRules.CanType(command) ? command : "?", request.ConversationId);
        var auditGuest = onHost ? null : new NodeSshAuditGuest(guest.VmId, guest.Name, guest.Type);

        // Refusal before any launch (outside the allow list, missing node right): audited, nothing goes to the node.
        if (AiCommandRules.ReadOnlyTokens(command, where) is not { } tokens)
            throw await RefuseAsync(ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.AiCommand_NotReadOnly, place)));
        if (onHost && !access.Scope(Capabilities.NodesMaintenance).CoversDatacenter(context.Datacenter.Id))
            throw await RefuseAsync(ApiException.Forbidden(string.Format(CultureInfo.CurrentCulture, Messages.AiCommand_NodeRight, context.Datacenter.Name)));

        var argument = AiCommandRules.Argument(where, guest.Type, guest.VmId, tokens);
        var run = await ssh.RunAsync(context.Datacenter, guest.Node, NodeSshCommand.RunReadonly, user, static _ => Task.CompletedTask, ct, argument,
            auditDetails: details, auditGuest: auditGuest);
        if (!run.Success)
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.AiCommand_Failed, place, run.Error));

        var (output, exit, truncated) = AiCommandRules.ReadOutput(run.Output, AiCommandRules.KeepsEnd(tokens));
        var result = new AiCommandRunDto
        {
            Command = command, Where = where, Target = place, Output = AiExplainRules.RedactSecrets(output), Truncated = truncated, ExitCode = exit,
            At = time.GetUtcNow()
        };
        await ai.RecordRunAsync(request.ConversationId, result, user, ct);
        return result;

        async Task<ApiException> RefuseAsync(ApiException refusal)
        {
            await audit.LogAsync(user, AuditActions.AiCommand, onHost ? AuditEntityTypes.Node : AuditEntityTypes.FromGuest(guest.Type),
                onHost ? guest.Node : guest.VmId.ToString(CultureInfo.InvariantCulture), new AuditContext
                {
                    EntityName = onHost ? guest.Node : guest.Name, Datacenter = context.Datacenter, Success = false,
                    Detail = AuditDetail.Failure(AuditDetail.Of(nameof(Messages.AiCommand_Audit), AiCommandRules.CanType(command) ? command : "?", request.ConversationId), refusal.Message)
                });
            return refusal;
        }
    }
}
