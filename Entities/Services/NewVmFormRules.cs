using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     What the "New VM" window has already judged, field by field (refusals computed by <see cref="NewVmRules" /> and the validator), to
///     say what greys out "Create the VM".
/// </summary>
public sealed record NewVmFormFacts
{
    public string Name { get; init; } = "";
    public string? NameRefusal { get; init; }
    public string? SourceRefusal { get; init; }
    public bool HasVnet { get; init; }

    /// <summary>Last number of the IP accepted by the API (otherwise check in progress, or refused).</summary>
    public bool IpChecked { get; init; }

    public string? IpRefusal { get; init; }
    public bool HasNode { get; init; }
    public string? NodeRefusal { get; init; }
    public string? DiskRefusal { get; init; }
    public bool HasStorage { get; init; }
    public string? StorageRefusal { get; init; }
    public string? CoresRefusal { get; init; }
    public string? MemoryRefusal { get; init; }
}

/// <summary>
///     Last choices of "New VM" for a datacenter (50 GB, 4 GB and nas are no longer proposed every time); the source is no longer
///     one of them: the most recent ready image by default, otherwise the most recent ISO.
/// </summary>
public sealed record NewVmChoices
{
    public string? Vnet { get; init; }
    public string? Node { get; init; }
    public string? Storage { get; init; }
    public int? DiskGb { get; init; }
    public int? Cores { get; init; }
    public int? MemoryGb { get; init; }
    public bool DockerReady { get; init; }

    /// <summary>Name of the last VM created here: the reopened window proposes the next one (web-01 → web-02).</summary>
    public string? Name { get; init; }
}

/// <summary>
///     Pure core of the "New VM" form: what blocks, written under the field then next to the greyed button, in form order;
///     last choices retained, read and written in the browser preferences.
/// </summary>
public static class NewVmFormRules
{
    /// <summary>Key of the last choices of a datacenter in the browser preferences.</summary>
    public static string ChoicesKey(string datacenterId) => $"nouvelle-vm.{datacenterId}";

    /// <summary>Key of the last chosen VNet of a datacenter, retained as soon as it is chosen (without waiting for a successful creation).</summary>
    public static string VnetKey(string datacenterId) => $"nouvelle-vm.vnet.{datacenterId}";

    /// <summary>Key of the last storage chosen by hand of a datacenter, retained as soon as it is chosen.</summary>
    public static string StorageKey(string datacenterId) => $"nouvelle-vm.stockage.{datacenterId}";

    public static string WriteChoices(NewVmChoices choices) => JsonSerializer.Serialize(choices);

    /// <summary>Last choices read, null if nothing is kept or if the text is unreadable.</summary>
    public static NewVmChoices? ReadChoices(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        try
        {
            return JsonSerializer.Deserialize<NewVmChoices>(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    ///     Refused disk size, stated under the field: to be entered, at least the minimum (that of the cloned template if larger), at most the maximum;
    ///     null if it is fine.
    /// </summary>
    public static string? DiskRefusal(int? diskGb, int minGb, int maxGb, string? template) =>
        diskGb is not { } size ? Messages.NewVm_Disk_Missing
        : size < minGb ? template is null ? F(Messages.NewVm_Disk_Min, minGb) : F(Messages.NewVm_Disk_MinTemplate, minGb, template)
        : size > maxGb ? F(Messages.NewVm_Disk_Max, maxGb)
        : null;

    /// <summary>
    ///     What will be created, recalled in the window target: "eval-x (140002) on pve-demo2"; a still unknown name, number or node
    ///     is omitted, never empty parentheses; without a name, the number follows the type: "VM 140002 on pve-demo2".
    /// </summary>
    public static string Scope(string? name, int? vmId, string? node, string kind = "VM") =>
        string.Join(' ', new[]
        {
            TextRules.NullIfBlank(name),
            vmId is not { } id ? null
            : string.IsNullOrWhiteSpace(name) ? $"{kind} {id.ToString(CultureInfo.InvariantCulture)}"
            : $"({id.ToString(CultureInfo.InvariantCulture)})",
            string.IsNullOrWhiteSpace(node) ? null : F(Messages.Ui_NewVm_ScopeNode, node)
        }.OfType<string>());

    /// <summary>Number of VMs to create outside 1 to <paramref name="max" /> (empty, 0, negative, too large): said while typing; null otherwise.</summary>
    public static string? CountRefusal(int? count, int max) =>
        count is { } c && c >= 1 && c <= Math.Max(1, max) ? null : F(Messages.NewVm_Refusal_Count, Math.Max(1, max));

    /// <summary>vCPU or RAM out of bounds: <paramref name="format" /> ("vCPU: from {0} to {1}"), null otherwise.</summary>
    public static string? RangeRefusal(int? value, int min, int max, string format) =>
        value is { } v && v >= min && v <= max ? null : F(format, min, max);

    /// <summary>Refused source: ISO to choose, or image (template) to choose, refused on this node, or invalid initial configuration.</summary>
    public static string? SourceRefusal(NewVmSystem system, bool isoChosen, CloudTemplateDto? template, string? node, string? cloudInitError)
    {
        if (system == NewVmSystem.Iso)
            return isoChosen ? null : Messages.NewVm_Block_Iso;
        if (template is null)
            return system == NewVmSystem.Image ? Messages.NewVm_Block_Image : Messages.NewVm_Block_Template;
        // In-house template to finish by hand: cloned as is; an incomplete ready image remains refused.
        if ((system == NewVmSystem.Template ? TemplateReadinessRules.CloneRefusal(template, node) : NewVmRules.TemplateRefusal(template, node)) is { } refusal)
            return F(Messages.NewVm_Block_TemplateRefusal, Lower(refusal));
        return cloudInitError is null ? null : F(Messages.NewVm_Block_CloudInit, Lower(cloudInitError));
    }

    /// <summary>First thing that greys out "Create the VM", in form order; null if nothing blocks.</summary>
    public static string? Blocker(NewVmFormFacts f) =>
        string.IsNullOrWhiteSpace(f.Name) ? Messages.NewVm_Block_Name
        : f.NameRefusal is not null ? Messages.NewVm_Block_NameInvalid
        : f.SourceRefusal is { } source ? source
        : !f.HasVnet ? Messages.NewVm_Block_Vnet
        : f.IpRefusal is { } ip ? F(Messages.NewVm_Block_Ip, Lower(ip))
        : !f.IpChecked ? Messages.NewVm_Block_IpPending
        : !f.HasNode ? Messages.NewVm_Block_Node
        : f.NodeRefusal is { } node ? F(Messages.NewVm_Block_NodeRefusal, Lower(node))
        : f.DiskRefusal is { } disk ? F(Messages.NewVm_Block_Disk, disk)
        : !f.HasStorage ? Messages.NewVm_Block_Storage
        : f.StorageRefusal is { } storage ? F(Messages.NewVm_Block_StorageRefusal, Lower(storage))
        : f.CoresRefusal ?? f.MemoryRefusal;

    /// <summary>Refusal repeated after "Zone: ": first letter in lowercase, except an acronym ("IP already taken").</summary>
    private static string Lower(string text) =>
        text.Length > 1 && char.IsUpper(text[0]) && !char.IsUpper(text[1])
            ? char.ToLower(text[0], CultureInfo.CurrentCulture) + text[1..]
            : text;
}
