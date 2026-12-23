using System.Globalization;
using Entities.Resources;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Label of an action launched from its form (without confirmation): reused as is in the toast "…: task launched" and the
///     task banner, it does not ask a question ("Move the disks of eval-2 (1)?: task launched").
/// </summary>
[TestFixture]
public sealed class InFormActionLabelsTests
{
    [Test]
    public void InFormActionLabels_ShouldNeverEndWithAQuestionMark()
    {
        var labels = new[]
        {
            string.Format(CultureInfo.CurrentCulture, Messages.Ui_MoveDisks_Title, 1, "eval-2"),
            string.Format(CultureInfo.CurrentCulture, Messages.Ui_BulkMigrate_Title, 2, "pve-node-02")
        };

        Assert.That(labels.Where(l => l.TrimEnd().EndsWith('?')), Is.Empty);
    }
}
