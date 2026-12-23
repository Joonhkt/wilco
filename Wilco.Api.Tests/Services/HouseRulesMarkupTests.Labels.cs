using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     A select list inside a <c>&lt;label&gt;</c> reopens after the choice (the click bubbles up to the label, which reactivates the control).
/// </summary>
public sealed partial class HouseRulesMarkupTests
{
    [Test]
    public void Razor_WhenSelectListInsideLabel_ShouldNeverHappen()
    {
        var offenders = WebFiles(".razor")
            .Where(f => LabelWithSelect().IsMatch(Razor(f)))
            .Select(WebRelative)
            .ToList();
        Assert.That(offenders, Is.Empty, "SingleSelect/MultiSelect jamais dans un <label> (la liste resterait ouverte) : un <div> avec AriaLabel sur la liste");
    }

    [GeneratedRegex(@"<label\b[^>]*>(?:(?!</label>).)*?<(?:SingleSelect|MultiSelect)\b", RegexOptions.Singleline)]
    private static partial Regex LabelWithSelect();
}
