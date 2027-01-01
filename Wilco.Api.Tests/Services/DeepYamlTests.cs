using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>A YAML text with too many levels is refused like any other broken text.</summary>
[TestFixture]
public sealed class DeepYamlTests
{
    private static readonly string _Deep = "a: " + new string('[', 1500) + new string(']', 1500);

    [Test]
    public void ParseManifest_WhenTheTextHasTooManyLevels_ShouldRefuseIt() => Assert.That(() => AppPackageService.ParseManifest(_Deep), Throws.InstanceOf<ApiException>());

    [Test]
    public void YamlRefusal_WhenTheTextHasTooManyLevels_ShouldRefuseIt() => Assert.That(CloudInitUserDataService.YamlRefusal(_Deep), Is.Not.Null);
}
