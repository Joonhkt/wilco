using Entities.Models;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Support;

internal static class TestData
{
    public static DatacenterRecord Datacenter(string id = "dc1", DatacenterProtection protection = DatacenterProtection.Production) => new()
    {
        Id = id,
        Name = "Paris " + id,
        ApiUrl = "https://pve.example.test:8006",
        TokenId = "manager@pve!test",
        TokenSecret = "secret",
        Protection = protection
    };
}
