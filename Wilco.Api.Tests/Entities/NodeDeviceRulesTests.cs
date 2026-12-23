using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>SMART, PCI/USB hardware and mappings: Proxmox reads, "map" entry, refusals under HA, free slot.</summary>
[TestFixture]
public sealed class NodeDeviceRulesTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static readonly IReadOnlyList<HardwareMappingDto> _Mappings =
    [
        new()
        {
            Name = "gpu-t400", Type = "pci",
            Entries = [new() { Node = "pve1", Path = "0000:01:00.0", VendorDevice = "10de:1ff2", IommuGroup = 14 }]
        },
        new() { Name = "ups", Type = "usb", Entries = [new() { Node = "pve1", VendorDevice = "051d:0002" }] }
    ];

    [TestCase("Reallocated_Sector_Ct", "100", "10", "0", "-", false)]
    [TestCase("Reallocated_Sector_Ct", "100", "10", "8", "-", true)]
    [TestCase("Current_Pending_Sector", "100", "0", "2", "-", true)]
    [TestCase("Wear_Leveling_Count", "5", "5", "1500", "-", true)]
    [TestCase("Temperature_Celsius", "62", "0", "38", "-", false)]
    [TestCase("Power_On_Hours", "90", "0", "18412", "FAILING_NOW", true)]
    public void Watch_WhenAttribute_ShouldFlagSectorsThresholdAndFailure(string name, string value, string threshold, string raw, string fail, bool expected) =>
        Assert.That(NodeDeviceRules.Watch(name, value, threshold, raw, fail), Is.EqualTo(expected));

    [Test]
    public void ParseSmart_WhenAtaAttributes_ShouldCountWatched()
    {
        var smart = NodeDevicesService.ParseSmart("/dev/sda", Json("""
            {"health":"PASSED","type":"ata","attributes":[
              {"id":"  5","name":"Reallocated_Sector_Ct","value":"100","worst":"100","threshold":"010","raw":"0","fail":"-"},
              {"id":"197","name":"Current_Pending_Sector","value":"100","worst":"100","threshold":"000","raw":"2","fail":"-"}]}
            """));

        Assert.That(smart.Health, Is.EqualTo("PASSED"));
        Assert.That(smart.Attributes, Has.Count.EqualTo(2));
        Assert.That(smart.Watch, Is.EqualTo(1));
        Assert.That(smart.Text, Is.Null);
    }

    [Test]
    public void ParseSmart_WhenNvmeText_ShouldKeepText()
    {
        var smart = NodeDevicesService.ParseSmart("/dev/nvme0n1", Json("""{"health":"PASSED","type":"text","text":"Percentage Used: 3%"}"""));

        Assert.That(smart.Attributes, Is.Empty);
        Assert.That(smart.Text, Does.Contain("Percentage Used"));
    }

    [Test]
    public void ParsePci_WhenMappedAndBridge_ShouldMarkStates()
    {
        var pci = NodeDevicesService.ParsePci(Json("""
            [{"id":"0000:00:00.0","class":"0x060000","vendor":"0x8086","device":"0x2020","iommugroup":0},
             {"id":"0000:01:00.0","class":"0x030000","vendor":"0x10de","device":"0x1ff2","vendor_name":"NVIDIA","device_name":"T400","iommugroup":14},
             {"id":"0000:02:00.0","class":"0x020000","vendor":"0x8086","device":"0x1572","iommugroup":-1}]
            """), "pve1", _Mappings);

        Assert.That(pci.Select(p => p.State), Is.EqualTo(new[] { NodeDeviceState.System, NodeDeviceState.Mapped, NodeDeviceState.Free }));
        Assert.That(pci[1].VendorDevice, Is.EqualTo("10de:1ff2"));
        Assert.That(pci[1].Mapping, Is.EqualTo("gpu-t400"));
        Assert.That(pci[1].Name, Is.EqualTo("NVIDIA T400"));
    }

    [Test]
    public void ParseUsb_WhenHubAndMappedUps_ShouldMarkStatesAndPort()
    {
        var usb = NodeDevicesService.ParseUsb(Json("""
            [{"busnum":1,"devnum":1,"usbpath":"1","vendid":"1d6b","prodid":"0002","class":9},
             {"busnum":1,"devnum":4,"usbpath":"1.4","vendid":"051d","prodid":"0002","manufacturer":"APC","product":"Back-UPS","class":0}]
            """), "pve1", _Mappings);

        Assert.That(usb.Select(u => u.State), Is.EqualTo(new[] { NodeDeviceState.System, NodeDeviceState.Mapped }));
        Assert.That(usb[1].Port, Is.EqualTo("1-1.4"));
    }

    [Test]
    public void ParseMappings_WhenMapEntries_ShouldReadOnePerNode()
    {
        var mappings = NodeDevicesService.ParseMappings(Json("""
            [{"id":"nic-10g","map":["node=pve1,path=0000:02:00.0,id=8086:1572,iommugroup=15","node=pve2,path=0000:02:00.0,id=8086:1572"]}]
            """), "pci");

        Assert.That(mappings.Single().Entries.Select(e => e.Node), Is.EqualTo(new[] { "pve1", "pve2" }));
        Assert.That(mappings.Single().Entries[0].IommuGroup, Is.EqualTo(15));
        Assert.That(mappings.Single().Entries[1].IommuGroup, Is.Null);
    }

    [Test]
    public void MapEntry_WhenPciAndUsb_ShouldWriteProxmoxFormat()
    {
        Assert.That(NodeDeviceRules.MapEntry("pci", new HardwareMappingEntryDto { Node = "pve1", Path = "0000:01:00.0", VendorDevice = "10de:1ff2", IommuGroup = 14 }),
            Is.EqualTo("node=pve1,path=0000:01:00.0,id=10de:1ff2,iommugroup=14"));
        Assert.That(NodeDeviceRules.MapEntry("usb", new HardwareMappingEntryDto { Node = "pve1", VendorDevice = "0781:5583", Path = "1-1.2" }),
            Is.EqualTo("node=pve1,id=0781:5583,path=1-1.2"));
    }

    [Test]
    public void MappingRefusals_WhenTwoDevicesOnOneNodeOrBadName_ShouldRefuse()
    {
        var entry = new HardwareMappingEntryDto { Node = "pve1", Path = "0000:01:00.0", VendorDevice = "10de:1ff2" };

        Assert.That(NodeDeviceRules.MappingRefusals(new HardwareMappingCreateRequest { Name = "gpu2", Entries = [entry] }, _Mappings), Is.Empty);
        Assert.That(NodeDeviceRules.MappingRefusals(new HardwareMappingCreateRequest { Name = "gpu2", Entries = [entry, entry] }, _Mappings), Is.Not.Empty);
        Assert.That(NodeDeviceRules.MappingRefusals(new HardwareMappingCreateRequest { Name = "gpu-t400", Entries = [entry] }, _Mappings), Is.Not.Empty);
        Assert.That(NodeDeviceRules.MappingRefusals(new HardwareMappingCreateRequest { Name = "2gpu", Entries = [entry] }, _Mappings), Is.Not.Empty);
        Assert.That(NodeDeviceRules.MappingRefusals(new HardwareMappingCreateRequest { Name = "gpu2", Entries = [] }, _Mappings), Is.Not.Empty);
        Assert.That(NodeDeviceRules.MappingRefusals(new HardwareMappingCreateRequest { Name = "gpu2", Entries = [entry with { Node = "pve1,mdev=1" }] }, _Mappings),
            Is.Not.Empty, "le nom du nœud n'ajoute pas d'option à la chaîne de propriétés");
    }

    [Test]
    public void NextSlot_WhenSomeUsed_ShouldTakeFirstFree()
    {
        Assert.That(NodeDeviceRules.NextSlot(["hostpci0", "hostpci1", "usb0"], "pci"), Is.EqualTo("hostpci2"));
        Assert.That(NodeDeviceRules.NextSlot(["usb0", "usb1", "usb2", "usb3", "usb4"], "usb"), Is.Null);
    }

    [Test]
    public void AddRefusal_WhenHaOrContainerOrMappingElsewhere_ShouldRefuse()
    {
        var request = new GuestDeviceAddRequest { Type = "pci", Mapping = "gpu-t400" };

        Assert.That(NodeDeviceRules.AddRefusal(request, GuestType.Qemu, "app1", null, "pve1", _Mappings), Is.Null);
        Assert.That(NodeDeviceRules.AddRefusal(request, GuestType.Qemu, "app1", "started", "pve1", _Mappings), Does.Contain("app1"));
        Assert.That(NodeDeviceRules.AddRefusal(request, GuestType.Lxc, "ct1", null, "pve1", _Mappings), Is.Not.Null);
        Assert.That(NodeDeviceRules.AddRefusal(request, GuestType.Qemu, "app1", null, "pve2", _Mappings), Is.Not.Null);
        Assert.That(NodeDeviceRules.AddRefusal(request with { Mapping = "nope" }, GuestType.Qemu, "app1", null, "pve1", _Mappings), Is.Not.Null);
    }

    [Test]
    public void DeviceValue_WhenPcie_ShouldAddFlag()
    {
        Assert.That(NodeDeviceRules.DeviceValue(new GuestDeviceAddRequest { Type = "pci", Mapping = "gpu", Pcie = true }), Is.EqualTo("mapping=gpu,pcie=1"));
        Assert.That(NodeDeviceRules.DeviceValue(new GuestDeviceAddRequest { Type = "usb", Mapping = "ups", Pcie = true }), Is.EqualTo("mapping=ups"));
    }
}
