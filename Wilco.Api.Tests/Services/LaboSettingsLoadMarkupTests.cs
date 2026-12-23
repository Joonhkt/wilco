using System.Text.RegularExpressions;
using Entities.Localization;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Lab settings: the form shows as soon as the settings and the datacenters are read; quotas, capacity, storages and Guacamole
///     groups are read in parallel, each with its spinner and its error (an unreachable Guacamole no longer holds back the page).
/// </summary>
[TestFixture]
public sealed partial class LaboSettingsLoadMarkupTests
{
    private string _Source = "";

    [OneTimeSetUp]
    public void ReadPage() =>
        _Source = RepositoryFiles.Component(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Web", "Pages", "Labo", "LaboSettingsPage.razor"));

    private string LoadAsyncBody()
    {
        var start = _Source.IndexOf("private async Task LoadAsync()", StringComparison.Ordinal);
        Assert.That(start, Is.GreaterThan(0));
        var end = _Source.IndexOf("/// <summary>", start, StringComparison.Ordinal);
        return _Source[start..end];
    }

    [Test]
    public void SlowReadsStartTogetherBeforeTheFirstAwait()
    {
        var body = LoadAsyncBody();
        var firstAwait = body.IndexOf("await ", StringComparison.Ordinal);
        foreach (var started in new[] { "GetLaboSettingsAsync()", "GetLaboDatacentersAsync()", "ReadQuotasAsync()", "LoadGuacamoleAsync()" })
        {
            var at = body.IndexOf(started, StringComparison.Ordinal);
            Assert.That(at, Is.GreaterThan(0), started);
            Assert.That(at, Is.LessThan(firstAwait), $"{started} doit partir avant le premier await");
        }
    }

    [Test]
    public void FormShowsBeforeTheSlowBlocksAreAwaited()
    {
        var body = LoadAsyncBody();
        var render = body.IndexOf("StateHasChanged();", StringComparison.Ordinal);
        var whenAll = body.IndexOf("Task.WhenAll(", StringComparison.Ordinal);
        Assert.That(render, Is.GreaterThan(0));
        Assert.That(whenAll, Is.GreaterThan(render), "le formulaire se dessine avant d'attendre quotas, capacité, stockages et Guacamole");
        Assert.That(body, Does.Contain("quotasTask").And.Contain("guacamoleTask").And.Contain("capacityTask").And.Contain("storagesTask"));
        // The slow reads are never awaited one by one.
        Assert.That(SequentialSlowAwait().IsMatch(body), Is.False);
    }

    [Test]
    public void EachBlockHasItsOwnLoaderAndError()
    {
        foreach (var flag in new[] { "_GuacamoleLoading", "_CapacityLoading", "_QuotasLoading", "_StoragesLoading" })
            Assert.That(Regex.Count(_Source, Regex.Escape(flag)), Is.GreaterThanOrEqualTo(3), flag);
        foreach (var text in new[] { "Guacamole injoignable : groupes non lus", "Capacité du cluster illisible : {0}", "Quotas illisibles : {0}", "Stockages illisibles : {0}" })
            Assert.That(_Source, Does.Contain($"T(\"{text}\""));
        // The slow blocks do not hold back the form: the page spinner depends only on the settings.
        Assert.That(_Source, Does.Contain("@if (_Settings is null)"));
    }

    [Test]
    public void BlockTextsAreTranslated()
    {
        foreach (var text in new[]
                 {
                     "Guacamole injoignable : groupes non lus", "Lecture des groupes Guacamole", "Lecture des stockages", "Stockages illisibles : {0}",
                     "Lecture de la capacité du cluster", "Capacité du cluster illisible : {0}", "Lecture des quotas", "Quotas illisibles : {0}"
                 })
            Assert.That(Text.English.ContainsKey(text), Is.True, text);
    }

    [GeneratedRegex(@"await\s+_Api\.GetLabo(Quotas|Capacity|Storages|GuacamoleGroups)Async")]
    private static partial Regex SequentialSlowAwait();
}
