using System.Text.Json;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Tests.Connecteur;

/// <summary>Microsoft Graph pagination: <c>@odata.nextLink</c> followed to the end, never outside Graph.</summary>
[TestFixture]
public sealed class GraphPagingTests
{
    private const string Base = "https://graph.microsoft.com/v1.0/";

    private static JsonDocument Page(int first, int count, string? next)
    {
        var items = string.Join(',', Enumerable.Range(first, count).Select(i => $"{{\"id\":\"u{i}\"}}"));
        return JsonDocument.Parse($"{{\"value\":[{items}]{(next is null ? "" : $",\"@odata.nextLink\":\"{next}\"")}}}");
    }

    [Test]
    public async Task ReadAllAsync_WhenThreePagesOf999_ShouldReturnAllItemsAndAskEachPageOnce()
    {
        var asked = new List<string>();
        Task<JsonDocument> Get(string url)
        {
            asked.Add(url);
            return Task.FromResult(url switch
            {
                Base + "groups/g/members" => Page(0, 999, Base + "groups/g/members?$skiptoken=A"),
                Base + "groups/g/members?$skiptoken=A" => Page(999, 999, Base + "groups/g/members?$skiptoken=B"),
                _ => Page(1998, 999, null)
            });
        }

        var items = await GraphPaging.ReadAllAsync(Base + "groups/g/members", Get, Base);

        Assert.Multiple(() =>
        {
            Assert.That(items, Has.Count.EqualTo(2997));
            Assert.That(items.Select(i => i.GetProperty("id").GetString()).Distinct().Count(), Is.EqualTo(2997));
            Assert.That(asked, Has.Count.EqualTo(3));
        });
    }

    [Test]
    public async Task ReadAllAsync_WhenNextLinkLeavesGraph_ShouldRefuseSoTheTokenIsNeverSentElsewhere()
    {
        var asked = 0;
        Task<JsonDocument> Get(string url)
        {
            asked++;
            return Task.FromResult(Page(0, 1, "https://evil.example/steal"));
        }

        _ = await Assert.ThrowsAsync<OidcUnavailableException>(() => GraphPaging.ReadAllAsync(Base + "x", Get, Base));
        Assert.That(asked, Is.EqualTo(1));
    }

    [Test]
    public async Task ReadAllAsync_WhenLinksLoopForever_ShouldStopAtTheLimit()
    {
        Task<JsonDocument> Get(string url) => Task.FromResult(Page(0, 1, Base + "boucle"));
        _ = await Assert.ThrowsAsync<OidcUnavailableException>(() => GraphPaging.ReadAllAsync(Base + "x", Get, Base));
    }
}
