using Entities.Localization;

namespace Wilco.Api.Tests.Entities;

/// <summary>Catalogs kept per language (<see cref="PerLanguage{T}" />).</summary>
[TestFixture]
[ChangesAppName]
public sealed class PerLanguageTests
{
    /// <summary>A catalog kept per language also follows the application name.</summary>
    [Test]
    public void PerLanguage_WhenTheApplicationIsRenamed_ShouldRebuild()
    {
        var before = AppIdentity.Name;
        var values = new PerLanguage<string>(() => AppIdentity.Name);
        try
        {
            var first = values.Value;
            AppIdentity.Set("Autre nom");
            Assert.That((first, values.Value), Is.EqualTo((before, "Autre nom")));
        }
        finally
        {
            AppIdentity.Set(before);
        }
    }
}
