using Entities.Models;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Two Settings tabs no longer silently overwrite each other.</summary>
[TestFixture]
public sealed class SettingsConcurrencyTests
{
    private static ISettingsService SettingsWith(string value)
    {
        var settings = Substitute.For<ISettingsService>();
        settings.List().Returns([new SettingDto { Key = "jobs.recents.max", Group = "Opérations", Label = "Opérations récentes", Default = "50", Value = value }]);
        return settings;
    }

    [Test]
    public void Checked_WhenTheValueShownIsStillTheCurrentOne_ShouldLetTheSaveThrough() =>
        Assert.That(SettingsConcurrency.Checked(SettingsWith("51"), "jobs.recents.max", new SettingUpdateRequest { Value = "52", ExpectedValue = "51" }),
            Is.EqualTo("jobs.recents.max"));

    [Test]
    public void Checked_WhenNoValueWasShown_ShouldNotCheck() =>
        Assert.That(SettingsConcurrency.Checked(SettingsWith("51"), "jobs.recents.max", new SettingUpdateRequest { Value = "52" }), Is.EqualTo("jobs.recents.max"));

    [Test]
    public void Checked_WhenAnotherTabChangedTheValue_ShouldRefuseNamingTheCurrentValue()
    {
        var error = Assert.Throws<ApiException>(() =>
            SettingsConcurrency.Checked(SettingsWith("51"), "jobs.recents.max", new SettingUpdateRequest { Value = "52", ExpectedValue = "50" }));

        Assert.Multiple(() =>
        {
            Assert.That(error!.StatusCode, Is.EqualTo(409));
            Assert.That(error.Message, Does.Contain("51").And.Contain("Opérations récentes"));
        });
    }
}
