using System.Text.Json;
using Entities.Services;

namespace Wilco.Connecteur.Bmc;

/// <summary>Redfish task read (TaskService/Tasks/{id}, or task monitor): state, status, progress, messages.</summary>
internal sealed record RedfishTask(string? State, string? Status, int? Percent, IReadOnlyList<string?> MessageIds, IReadOnlyList<string> Messages)
{
    public RedfishTaskOutcome Outcome => NodeHardwareRules.TaskOutcome(State, Status, MessageIds);

    /// <summary>Last message of the card (progress, reason for a failure), or the state.</summary>
    public string Summary => Messages.LastOrDefault(m => m.Length > 0) ?? State ?? "?";
}

/// <summary>Redfish action offered by a resource ("#ComputerSystem.Reset"): its target and allowed values (empty: not stated).</summary>
internal sealed record RedfishAction(string Target, IReadOnlyList<string> Allowed);

/// <summary>Reading of Redfish (DMTF) resources in the real format: @odata.id links, collections, actions, inventory, tasks, errors. Pure
/// core.</summary>
internal static class RedfishJson
{
    public static string? Text(JsonElement element, string property) => JsonRead.Str(element, property);

    /// <summary>Link of a property (e.g. "UpdateService": { "@odata.id": "/redfish/v1/UpdateService" }).</summary>
    public static string? Link(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) ? Text(value, "@odata.id") : null;

    /// <summary>Members of a collection ("Members": [{ "@odata.id": … }]).</summary>
    public static IReadOnlyList<string> Members(JsonElement collection) =>
        collection.ValueKind == JsonValueKind.Object && collection.TryGetProperty("Members", out var members) && members.ValueKind == JsonValueKind.Array
            ? [.. members.EnumerateArray().Select(m => Text(m, "@odata.id")).OfType<string>()]
            : [];

    /// <summary>Action of a resource ("Actions": { "#ComputerSystem.Reset": { "target", "ResetType@Redfish.AllowableValues" } }).</summary>
    public static RedfishAction? Action(JsonElement element, string name, string parameter)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty("Actions", out var actions) || actions.ValueKind != JsonValueKind.Object
            || !actions.TryGetProperty(name, out var action) || Text(action, "target") is not { Length: > 0 } target)
            return null;
        IReadOnlyList<string> allowed = action.TryGetProperty($"{parameter}@Redfish.AllowableValues", out var values) && values.ValueKind == JsonValueKind.Array
            ? [.. values.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!)]
            : [];
        return new RedfishAction(target, allowed);
    }

    /// <summary>A firmware of the inventory (SoftwareInventory); "Updateable" absent: assumed true (the card will refuse if need be).</summary>
    public static FirmwareItem? Firmware(JsonElement element)
    {
        if (Text(element, "@odata.id") is not { } id)
            return null;
        var updateable = !element.TryGetProperty("Updateable", out var flag) || flag.ValueKind != JsonValueKind.False;
        return new FirmwareItem(id, Text(element, "Name") ?? Text(element, "Id") ?? id, Text(element, "Version") ?? "", updateable);
    }

    /// <summary>Redfish task; null if the body is not one (empty task monitor).</summary>
    public static RedfishTask? Task(JsonElement? body)
    {
        if (body is not { ValueKind: JsonValueKind.Object } element || Text(element, "TaskState") is not { } state)
            return null;
        int? percent = element.TryGetProperty("PercentComplete", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var value) ? value : null;
        var messages = element.TryGetProperty("Messages", out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().ToList() : [];
        return new RedfishTask(state, Text(element, "TaskStatus"), percent, [.. messages.Select(m => Text(m, "MessageId"))],
            [.. messages.Select(m => Text(m, "Message") ?? "")]);
    }

    /// <summary>Message of a Redfish error: the first of @Message.ExtendedInfo, otherwise error.message; null if the body says nothing about
    /// it.</summary>
    public static string? ErrorMessage(JsonElement? body)
    {
        if (body is not { ValueKind: JsonValueKind.Object } element || !element.TryGetProperty("error", out var error) || error.ValueKind != JsonValueKind.Object)
            return null;
        if (error.TryGetProperty("@Message.ExtendedInfo", out var info) && info.ValueKind == JsonValueKind.Array
                                                                       && info.EnumerateArray().Select(i => Text(i, "Message")).FirstOrDefault(m => !string.IsNullOrWhiteSpace(m)) is { } extended)
            return extended;
        return Text(error, "message");
    }
}
