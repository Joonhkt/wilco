using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>Width of a widget in the dashboard grid (12 columns): quarter, half, three quarters, full width.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WidgetSize>))]
public enum WidgetSize
{
    Small,
    Medium,
    Large,
    Full
}

/// <summary>A widget placed on a dashboard: its type (catalog), its size and its settings (target datacenter, period…).</summary>
public sealed record WidgetPlacement
{
    /// <summary>Identifier of the widget in the layout (two widgets of the same type can coexist).</summary>
    public string Id { get; init; } = "";

    /// <summary>Type de widget (<c>Entities.Services.DashboardCatalog</c>).</summary>
    public string Type { get; init; } = "";

    public WidgetSize Size { get; init; } = WidgetSize.Medium;

    /// <summary>Settings declared by the type (key → value); a missing key takes the default value of the setting.</summary>
    public IReadOnlyDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>();
}

/// <summary>Where the displayed layout comes from.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DashboardLayoutSource>))]
public enum DashboardLayoutSource
{
    /// <summary>Saved by the person.</summary>
    Personal,

    /// <summary>Default layout of their role, saved by an admin.</summary>
    RoleDefault,

    /// <summary>Layout shipped with the application for their role.</summary>
    BuiltIn
}

/// <summary>Layout of a dashboard for a person.</summary>
public sealed record DashboardLayoutDto
{
    /// <summary>Dashboard ("home" for the home page).</summary>
    public required string Board { get; init; }

    /// <summary>Widgets in display order, already filtered by the person's rights.</summary>
    public IReadOnlyList<WidgetPlacement> Widgets { get; init; } = [];

    public DashboardLayoutSource Source { get; init; }

    /// <summary>Role whose default layout applies (also for a personal layout: the one "back to the default" leads to).</summary>
    public string? Role { get; init; }

    public DateTimeOffset? UpdatedAt { get; init; }
    public string? UpdatedBy { get; init; }

    /// <summary>Widgets saved but removed from the display: the person no longer has the right they require (or the type is gone).</summary>
    public int Hidden { get; init; }
}

/// <summary>Saving a layout (personal or default of a role).</summary>
public sealed record DashboardLayoutRequest
{
    public IReadOnlyList<WidgetPlacement> Widgets { get; init; } = [];
}

/// <summary>Default layout of a role (admin settings page).</summary>
public sealed record DashboardDefaultDto
{
    /// <summary>Role (<c>DevOps</c>, <c>Proxmox</c>, <c>Support</c>, <c>Wilco.Pilotage</c>); IT gets the DevOps one.</summary>
    public required string Role { get; init; }

    /// <summary>Display name of the role ("Infra admin" for DevOps, "Management" for Wilco.Pilotage).</summary>
    public required string Label { get; init; }

    public IReadOnlyList<WidgetPlacement> Widgets { get; init; } = [];

    /// <summary>True if an admin saved it; false: the one shipped with the application.</summary>
    public bool Saved { get; init; }

    public DateTimeOffset? UpdatedAt { get; init; }
    public string? UpdatedBy { get; init; }

    /// <summary>When saving: widgets removed because this role does not have the right they require.</summary>
    public int Dropped { get; init; }
}
