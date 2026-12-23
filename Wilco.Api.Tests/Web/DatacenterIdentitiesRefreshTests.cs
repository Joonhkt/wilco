using System.Text.RegularExpressions;

using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Identities block of a datacenter: during the first pass, a single re-read callback pending (no more chains that
///     multiply at each reading), and none after leaving the page.
/// </summary>
[TestFixture]
public sealed partial class DatacenterIdentitiesRefreshTests
{
    [Test]
    public void RefreshLater_WhenTheSheetIsLeftOrReloaded_ShouldKeepOnePendingRecall()
    {
        var source = File.ReadAllText(Path.Combine(DemoCompose.Root, "Wilco.Web", "Pages", "Datacenters", "DatacenterIdentities.razor"));

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.StartWith("@implements IDisposable"));
            Assert.That(source, Does.Contain("_Later.Renew()"), "le rappel d'avant est annulé");
            Assert.That(source, Does.Contain("public void Dispose() => _Later.Dispose();"), "plus aucun rappel après la sortie");
            Assert.That(UntokenedDelay().IsMatch(source), Is.False, "attente annulable");
            Assert.That(Regex.Count(source, @"_ = RefreshLaterAsync\("), Is.EqualTo(1), "un seul point de départ des rappels");
        });
    }

    [GeneratedRegex(@"Task\.Delay\((?:[^(),]|\([^()]*\))*\)")]
    private static partial Regex UntokenedDelay();
}
