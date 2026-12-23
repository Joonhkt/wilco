namespace Wilco.Api.Services;

/// <summary>Host hardware demo (Wilco:DemoHardware section): fake Redfish (or fake IPMI) of the fake services, one card per node.</summary>
public sealed class HardwareDemoOptions
{
    public const string SectionName = "Wilco:DemoHardware";

    /// <summary>Address of each node's card, "{node}" replaced by its name ("http://bmc.example.com:8090/{node}"); empty: inactive.</summary>
    public string? Address { get; set; }

    public string Username { get; set; } = Entities.Constants.Product.Id;
    public string Password { get; set; } = "";

    /// <summary>Nodes whose name starts like this: iLO card (the others: iDRAC), like the fake Redfish that plays them.</summary>
    public string? IloPrefix { get; set; }

    /// <summary>Firmware catalog put into the Settings if it is still empty.</summary>
    public string? Catalog { get; set; }

    /// <summary>Nodes whose name starts like this: old server with IPMI only (fake IPMI of the fake services), account = node name.</summary>
    public string? IpmiPrefix { get; set; }

    /// <summary>Address of the fake IPMI cards ("bmc.example.com:6623").</summary>
    public string? IpmiAddress { get; set; }

    public string IpmiPassword { get; set; } = "";
}
