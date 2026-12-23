using System.Text.RegularExpressions;

using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Texts of Health, walls, logs and stats: never "(s)" (<see cref="global::Entities.Services.Words" />);
///     a number agrees through a pair of messages ("1 snapshot that is too old will be deleted", "2 snapshots that are too old will be deleted").
/// </summary>
[TestFixture]
public sealed partial class HealthTextsPluralTests
{
    [TestCase("Messages.resx")]
    [TestCase("Messages.en.resx")]
    public void Texts_WhenTheyCount_ShouldNeverWriteAnOptionalPlural(string file)
    {
        var source = File.ReadAllText(Path.Combine(DemoCompose.Root, "Entities", "Resources", file));
        var lazy = Entry().Matches(source).Where(m => m.Groups["value"].Value.Contains("(s)", StringComparison.Ordinal)).Select(m => m.Groups["key"].Value).ToList();

        Assert.That(lazy, Is.Empty);
    }

    [Test]
    public void Of_WhenOneSnapshotOrSeveral_ShouldPickTheAgreedSentence()
    {
        var one = global::Entities.Resources.Messages.Sante_Fix_Snapshots_CauseOne;
        var many = global::Entities.Resources.Messages.Sante_Fix_Snapshots_Cause;

        Assert.Multiple(() =>
        {
            Assert.That(global::Entities.Services.Words.Of(1, one, many), Is.EqualTo(one));
            Assert.That(global::Entities.Services.Words.Of(2, one, many), Is.EqualTo(many));
            Assert.That(string.Format(System.Globalization.CultureInfo.InvariantCulture, many, 2, "a, b"), Does.StartWith("2 snapshots"));
        });
    }

    [GeneratedRegex("""<data name="(?<key>(?:Sante|Health|Wall|Logs|Stats)_[^"]+)" xml:space="preserve"><value>(?<value>.*?)</value>""", RegexOptions.Singleline)]
    private static partial Regex Entry();
}
