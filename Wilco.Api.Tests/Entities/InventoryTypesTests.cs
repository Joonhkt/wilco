using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class InventoryTypesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Toggle_WhenUnchecked_ShouldHideThatTypeOnly", Toggle_WhenUnchecked_ShouldHideThatTypeOnly),
            ("All_ShouldCheckEveryTypeAndWriteNoAddress", All_ShouldCheckEveryTypeAndWriteNoAddress),
            ("Toggle_WhenLastCheckedType_ShouldStayChecked", Toggle_WhenLastCheckedType_ShouldStayChecked),
            ("Only_WhenDoubleClicked_ShouldKeepThatTypeAlone", Only_WhenDoubleClicked_ShouldKeepThatTypeAlone),
            ("""Parse_WhenAddressOrSavedChoice_ShouldReadCheckedTypes ("vm", "vm")""", () => Parse_WhenAddressOrSavedChoice_ShouldReadCheckedTypes("vm", "vm")),
            ("""Parse_WhenAddressOrSavedChoice_ShouldReadCheckedTypes ("docker,modeles", "templates,docker")""", () => Parse_WhenAddressOrSavedChoice_ShouldReadCheckedTypes("docker,modeles", "templates,docker")),
            ("""Parse_WhenAddressOrSavedChoice_ShouldReadCheckedTypes ("modeles,vm,lxc,docker", null)""", () => Parse_WhenAddressOrSavedChoice_ShouldReadCheckedTypes("modeles,vm,lxc,docker", null)),
            ("""Parse_WhenAddressOrSavedChoice_ShouldReadCheckedTypes ("", null)""", () => Parse_WhenAddressOrSavedChoice_ShouldReadCheckedTypes("", null)),
            ("""Parse_WhenAddressOrSavedChoice_ShouldReadCheckedTypes ("rien", null)""", () => Parse_WhenAddressOrSavedChoice_ShouldReadCheckedTypes("rien", null)));

        void Toggle_WhenUnchecked_ShouldHideThatTypeOnly()
        {
            var types = InventoryTypes.All.Toggle(InventoryType.Templates);

            Assert.Multiple(() =>
            {
                Assert.That(types.Key, Is.EqualTo("vm,lxc,docker"));
                Assert.That(types.Keeps(GuestType.Qemu, template: true), Is.False);
                Assert.That(types.Keeps(GuestType.Qemu, template: false), Is.True);
            });
        }

        void All_ShouldCheckEveryTypeAndWriteNoAddress()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryTypes.All.IsAll, Is.True);
                Assert.That(InventoryTypes.All.Key, Is.Null);
            });
        }

        void Toggle_WhenLastCheckedType_ShouldStayChecked() =>
            Assert.That(InventoryTypes.Only(InventoryType.Docker).Toggle(InventoryType.Docker).Key, Is.EqualTo("docker"));

        void Only_WhenDoubleClicked_ShouldKeepThatTypeAlone() =>
            Assert.That(InventoryTypes.Only(InventoryType.Lxc).Key, Is.EqualTo("lxc"));

        void Parse_WhenAddressOrSavedChoice_ShouldReadCheckedTypes(string value, string? key) =>
            Assert.That(InventoryTypes.Parse(value).Key, Is.EqualTo(key));
    }
}
