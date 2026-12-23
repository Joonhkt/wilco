using System.Text.Json;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Response of GET /cluster/nextid: a number or text depending on the Proxmox version.</summary>
[TestFixture]
public sealed class VmIdsTests
{
    [TestCase("104", TestName = "Parse_WhenNumber_ShouldReadIt")]
    [TestCase("\"104\"", TestName = "Parse_WhenText_ShouldReadIt")]
    public void Parse(string json)
    {
        using var document = JsonDocument.Parse(json);

        Assert.That(VmIds.Parse(document.RootElement), Is.EqualTo(104));
    }
}
