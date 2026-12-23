using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Connectors;

/// <summary>A Terrakube JSON:API resource: identifier and attributes (organization, workspace, history, job).</summary>
internal sealed record TerrakubeItem(string Id, string? Name, string? Output, DateTimeOffset? Created, string? Status, bool Deleted, string? Key = null, int? Step = null);

/// <summary>
///     Pure reading of Terrakube responses: JSON:API lists (<c>{"data":[{"type","id","attributes"}]}</c>) and OpenTofu state, of which only
///     the useful resources are kept (VNets, subnets, pools, VMs and containers: name, number, VLAN, range, pool). Any other attribute
///     (secrets included) is ignored, never copied.
/// </summary>
internal static class TerrakubeJson
{
    /// <summary>Elements of <c>data</c> (list or single object).</summary>
    public static IReadOnlyList<TerrakubeItem> ReadItems(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var data = JsonRead.Prop(doc.RootElement, "data");
        var items = data is { ValueKind: JsonValueKind.Object } single ? [single] : JsonRead.Array(data);
        return
        [
            .. items.Where(i => i.ValueKind == JsonValueKind.Object && JsonRead.StrOrNum(i, "id") is { Length: > 0 }).Select(i =>
            {
                var a = JsonRead.Prop(i, "attributes") ?? default;
                var created = JsonRead.Str(a, "createdDate") is { } text && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var at) ? at : (DateTimeOffset?)null;
                return new TerrakubeItem(JsonRead.StrOrNum(i, "id")!, JsonRead.Str(a, "name"), JsonRead.Str(a, "output"), created, JsonRead.Str(a, "status"),
                    JsonRead.IsTrue(a, "deleted") || JsonRead.IsTrue(a, "disabled"), JsonRead.Str(a, "key"), JsonRead.Int(a, "stepNumber"));
            })
        ];
    }

    /// <summary>JSON:API body of a write: <c>{"data":{"type","id"?,"attributes","relationships"?}}</c>.</summary>
    public static System.Text.Json.Nodes.JsonObject Resource(string type, string? id, System.Text.Json.Nodes.JsonObject attributes,
        System.Text.Json.Nodes.JsonObject? relationships = null)
    {
        var data = new System.Text.Json.Nodes.JsonObject { ["type"] = type };
        if (id is not null)
            data["id"] = id;
        data["attributes"] = attributes;
        if (relationships is not null)
            data["relationships"] = relationships;
        return new System.Text.Json.Nodes.JsonObject { ["data"] = data };
    }

    /// <summary>Outcome of a Terrakube job ("completed", "noChanges": succeeded; "failed", "rejected", "cancelled": failure; otherwise running).</summary>
    public static OpenTofuRunState? RunState(string? status) => status?.ToLowerInvariant() switch
    {
        null or "" => null,
        "completed" or "nochanges" => OpenTofuRunState.Succeeded,
        "failed" or "rejected" or "cancelled" or "unknown" => OpenTofuRunState.Failed,
        _ => OpenTofuRunState.Running
    };

    /// <summary>
    ///     Useful resources of a state: raw format (<c>resources[].instances[].attributes</c>, that of <c>terraform.tfstate</c>) or
    ///     <c>tofu show -json</c> format (<c>values.root_module</c> and its child modules). bpg/proxmox and Telmate providers.
    /// </summary>
    public static OpenTofuState ReadState(string workspace, string body)
    {
        using var doc = JsonDocument.Parse(body);
        var vnets = new List<OpenTofuVnet>();
        var subnets = new List<OpenTofuSubnet>();
        var machines = new List<OpenTofuMachine>();
        var pools = new List<string>();
        foreach (var (type, a) in Resources(doc.RootElement))
        {
            switch (type)
            {
                case "proxmox_virtual_environment_sdn_vnet" when Text(a, "id") is { } id && Number(a, "tag") is { } tag:
                    vnets.Add(new OpenTofuVnet(id, (int)tag, Text(a, "alias")));
                    break;
                case "proxmox_virtual_environment_sdn_subnet" when Text(a, "vnet") is { } vnet && Text(a, "cidr") is { } cidr:
                    subnets.Add(new OpenTofuSubnet(vnet, cidr));
                    break;
                case "proxmox_virtual_environment_pool" when Text(a, "pool_id") is { } pool:
                    pools.Add(pool);
                    break;
                case "proxmox_virtual_environment_vm" when Number(a, "vm_id") is { } vmId:
                    machines.Add(new OpenTofuMachine((int)vmId, Text(a, "name"), Text(a, "pool_id")));
                    break;
                case "proxmox_virtual_environment_container" when Number(a, "vm_id") is { } ctId:
                    var hostname = JsonRead.Array(JsonRead.Prop(a, "initialization")).Select(i => Text(i, "hostname")).FirstOrDefault(h => h is not null);
                    machines.Add(new OpenTofuMachine((int)ctId, hostname, Text(a, "pool_id")));
                    break;
                case "proxmox_vm_qemu" or "proxmox_lxc" when Number(a, "vmid") is { } oldId:
                    machines.Add(new OpenTofuMachine((int)oldId, Text(a, "name") ?? Text(a, "hostname"), Text(a, "pool")));
                    break;
            }
        }

        return new OpenTofuState { Workspace = workspace, Vnets = vnets, Subnets = subnets, Machines = machines, Pools = pools };
    }

    private static IEnumerable<(string Type, JsonElement Attributes)> Resources(JsonElement root)
    {
        foreach (var resource in JsonRead.Array(JsonRead.Prop(root, "resources")))
        {
            if (JsonRead.Str(resource, "mode") is { } mode && mode != "managed" || JsonRead.Str(resource, "type") is not { } type)
                continue;
            foreach (var instance in JsonRead.Array(JsonRead.Prop(resource, "instances")))
                if (JsonRead.Prop(instance, "attributes") is { ValueKind: JsonValueKind.Object } attributes)
                    yield return (type, attributes);
        }

        foreach (var item in Module(JsonRead.Path(root, "values", "root_module")))
            yield return item;
    }

    private static IEnumerable<(string Type, JsonElement Attributes)> Module(JsonElement? module)
    {
        foreach (var resource in JsonRead.Array(JsonRead.Prop(module, "resources")))
            if (JsonRead.Str(resource, "mode") is null or "managed" && JsonRead.Str(resource, "type") is { } type
                                                                    && JsonRead.Prop(resource, "values") is { ValueKind: JsonValueKind.Object } values)
                yield return (type, values);
        foreach (var child in JsonRead.Array(JsonRead.Prop(module, "child_modules")))
            foreach (var item in Module(child))
                yield return item;
    }

    private static string? Text(JsonElement element, string name) => JsonRead.StrOrNum(element, name) is { Length: > 0 } value ? value : null;

    /// <summary>Number of an attribute, written as a number or as text (""3380"").</summary>
    private static long? Number(JsonElement element, string name) =>
        JsonRead.Long(element, name) ?? (long.TryParse(JsonRead.Str(element, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : null);
}
