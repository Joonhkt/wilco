extern alias WilcoWeb;

using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using RowTable = WilcoWeb::Wilco.Shared.Components.SortableTable.SortableTable<Wilco.Api.Tests.Web.SortRow>;

namespace Wilco.Api.Tests.Web;

/// <summary>Test row of a sortable table.</summary>
public sealed record SortRow(string Name);

/// <summary>Sortable table rendered for real: the opening sort applies from the first render, rows already loaded.</summary>
[TestFixture]
public sealed partial class SortableTableTests
{
    private static IServiceProvider Services() => new ServiceCollection()
        .AddSingleton(Substitute.For<IJSRuntime>()).AddSingleton(Substitute.For<AuthenticationStateProvider>()).BuildServiceProvider();

    private static Dictionary<string, object> Parameters(string sortColumn, bool descending = false)
    {
        RenderFragment<RowTable.SortContext> header = sort => sort.Header("Nom", r => r.Name);
        RenderFragment<SortRow> row = r => b =>
        {
            b.OpenElement(0, "td");
            b.AddContent(1, r.Name);
            b.CloseElement();
        };
        return new Dictionary<string, object>
        {
            ["Items"] = (IEnumerable<SortRow>)[new("gamma"), new("alpha"), new("beta")], ["HeaderTemplate"] = header, ["RowTemplate"] = row, ["ColumnCount"] = 1,
            ["DefaultSortColumn"] = sortColumn, ["DefaultSortDescending"] = descending
        };
    }

    private static int At(string html, string name) => html.IndexOf(name, StringComparison.Ordinal);

    [Test]
    public async Task DefaultSort_WhenItemsPreloaded_ShouldApplyAtFirstRender()
    {
        await using var table = await ComponentHarness<RowTable>.CreateAsync(Services(), Parameters("Nom_0"));

        var html = table.Html;
        Assert.That(At(html, "alpha"), Is.GreaterThan(0).And.LessThan(At(html, "beta")), "alpha avant beta dès le premier rendu");
        Assert.That(At(html, "beta"), Is.LessThan(At(html, "gamma")));
    }

    [Test]
    public async Task DefaultSort_WhenDescending_ShouldApplyAtFirstRender()
    {
        await using var table = await ComponentHarness<RowTable>.CreateAsync(Services(), Parameters("Nom_0", descending: true));

        var html = table.Html;
        Assert.That(At(html, "gamma"), Is.GreaterThan(0).And.LessThan(At(html, "beta")));
        Assert.That(At(html, "beta"), Is.LessThan(At(html, "alpha")));
    }

    // <summary>The opening sort names the column "titre_rang": "VM" alone matches no column and never sorts.</summary>
    [GeneratedRegex(@"DefaultSortColumn=""([^""@]*)""")]
    private static partial Regex SortColumnLiteral();

    [Test]
    public void DefaultSortColumn_WhenWrittenAsALiteral_ShouldNameTheColumnWithItsRank()
    {
        var wrong = Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), "Wilco.Web"), "*.razor", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => SortColumnLiteral().Matches(File.ReadAllText(f)).Select(m => (File: Path.GetFileName(f), Column: m.Groups[1].Value)))
            .Where(c => !Regex.IsMatch(c.Column, @"^.+_\d+$"))
            .Select(c => $"{c.File} : {c.Column}")
            .ToList();

        Assert.That(wrong, Is.Empty);
    }
}
