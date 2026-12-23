using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Bell of the header, in the markup: always there, to the left of the tasks; red badge for new ones, nothing
///     when the API does not answer; "Mark all read" and "Mark read" greyed out under "View as"; a small icon on each button;
///     My account › Notifications (anchor of the panel footer); the Relocation reminder leads to the relocation page, where its actions are.
/// </summary>
[TestFixture]
public sealed partial class NotificationBellMarkupTests
{
    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path]));

    private static string Bell() => Read("Wilco.Web", "Shared", "Components", "Layout", "NotificationBell.razor");

    [Test]
    public void BellAndMyAccount_EveryButton_ShouldCarryASmallIcon()
    {
        var bare = new[] { Bell(), Read("Wilco.Web", "Pages", "Jobs", "RelocationKeptLine.razor") }
            .SelectMany(m => Button().Matches(m).Select(b => b.Value))
            .Where(b => !b.Contains("class=\"bi ", StringComparison.Ordinal) && !b.Contains("<i class=\"bi", StringComparison.Ordinal))
            .ToList();

        Assert.That(bare, Is.Empty, "une petite icône Bootstrap Icons avant le texte de chaque bouton");
    }

    [GeneratedRegex(@"<button\b[^>]*>(?:(?!</button>).)*</button>", RegexOptions.Singleline)]
    private static partial Regex Button();
}
