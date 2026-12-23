using Entities.Models;

namespace Wilco.Api.Services;

/// <summary>Datacenter de demonstration (section Wilco:DemoDatacenters).</summary>
public sealed class DemoDatacenterOptions
{
    /// <summary>IT administrator of the demo people (DemoSeeder of Wilco.Demo, demo integrations).</summary>
    internal const string ItAdminLogin = "bruno.petit";

    public string Name { get; set; } = "";
    public string ApiUrl { get; set; } = "";
    public string TokenId { get; set; } = "";
    public string TokenSecret { get; set; } = "";
    public DatacenterProtection Protection { get; set; } = DatacenterProtection.Test;
    public string Description { get; set; } = "";
}
