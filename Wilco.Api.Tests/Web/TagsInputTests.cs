extern alias WilcoWeb;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Shared.Components.Proxmox;

namespace Wilco.Api.Tests.Web;

/// <summary>Tag input rendered for real: a typed comma or semicolon validates the tag, without staying in the box.</summary>
[TestFixture]
public sealed class TagsInputTests
{
    private static async Task<(ComponentHarness<TagsInput> Input, List<IReadOnlyList<string>> Changes)> OpenAsync(params string[] already)
    {
        var changes = new List<IReadOnlyList<string>>();
        var changed = EventCallback.Factory.Create<IReadOnlyList<string>>(new object(), tags => changes.Add(tags));
        var input = await ComponentHarness<TagsInput>.CreateAsync(new ServiceCollection().AddSingleton(Substitute.For<IJSRuntime>()).BuildServiceProvider(),
            new Dictionary<string, object> { ["Value"] = (IReadOnlyList<string>)already, ["ValueChanged"] = changed });
        return (input, changes);
    }

    [TestCase("web,")]
    [TestCase("web;")]
    public async Task Comma_ShouldCommitTag(string typed)
    {
        var (input, changes) = await OpenAsync();
        await using var _ = input;

        await input.InvokeAsync("OnInputAsync", new ChangeEventArgs { Value = typed });

        Assert.Multiple(() =>
        {
            Assert.That(changes.Select(c => string.Join('|', c)), Is.EqualTo(new[] { "web" }));
            Assert.That(input.Field<string>("_Text"), Is.Empty, "la virgule ne reste pas dans la zone");
        });
    }

    [Test]
    public async Task Comma_WhenSeveralTagsArePasted_ShouldCommitAllButTheLastOne()
    {
        var (input, changes) = await OpenAsync("api");
        await using var _ = input;

        await input.InvokeAsync("OnInputAsync", new ChangeEventArgs { Value = "web, db ,cache" });

        Assert.Multiple(() =>
        {
            Assert.That(changes.Select(c => string.Join('|', c)), Is.EqualTo(new[] { "api|web|db" }));
            Assert.That(input.Field<string>("_Text"), Is.EqualTo("cache"));
        });
    }

    [Test]
    public async Task Input_WhenNoSeparatorIsTyped_ShouldOnlyKeepTheText()
    {
        var (input, changes) = await OpenAsync();
        await using var _ = input;

        await input.InvokeAsync("OnInputAsync", new ChangeEventArgs { Value = "we" });

        Assert.Multiple(() =>
        {
            Assert.That(changes, Is.Empty);
            Assert.That(input.Field<string>("_Text"), Is.EqualTo("we"));
        });
    }

    [Test]
    public async Task Comma_WhenTheTagIsInvalid_ShouldKeepTheTextAndNotCommit()
    {
        var (input, changes) = await OpenAsync();
        await using var _ = input;

        await input.InvokeAsync("OnInputAsync", new ChangeEventArgs { Value = "Web Server," });

        Assert.That(changes, Is.Empty);
    }
}
