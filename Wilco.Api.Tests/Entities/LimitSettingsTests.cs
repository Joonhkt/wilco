using Entities.Models;
using Entities.Settings;

namespace Wilco.Api.Tests.Entities;

/// <summary>Limits moved out of the code to the Settings page: audit log (page, export) and log of a Proxmox task.</summary>
[TestFixture]
public sealed class LimitSettingsTests
{
    [TestCase("securite.audit.page-max", SettingGroups.Security, "500", 10, 5000)]
    [TestCase("securite.audit.export-max", SettingGroups.Security, "10000", 100, 100000)]
    [TestCase("taches.journal.lignes", SettingGroups.Jobs, "5000", 100, 100000)]
    public void Catalog_ShouldDeclareTheLimitWithItsGroupDefaultAndBounds(string key, string group, string expected, double min, double max)
    {
        var definition = SettingsCatalog.Find(key);

        Assert.That(definition, Is.Not.Null, key);
        Assert.Multiple(() =>
        {
            Assert.That(definition!.Group, Is.EqualTo(group));
            Assert.That(definition.Type, Is.EqualTo(SettingType.Integer));
            Assert.That(definition.Default, Is.EqualTo(expected));
            Assert.That((definition.Min, definition.Max), Is.EqualTo(((double?)min, (double?)max)));
            Assert.That(definition.Public, Is.False, "lu par l'API seulement");
        });
    }
}
