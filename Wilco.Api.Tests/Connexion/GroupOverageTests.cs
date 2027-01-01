using System.Net;
using System.Security.Claims;
using System.Text;
using System.Globalization;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Tests.Connexion;

/// <summary>More than 200 Entra ID groups: marker detection, Graph read page by page, per-person memory, failure = fewer rights.</summary>
[TestFixture]
public sealed class GroupOverageTests
{
    private const string Graph = "https://graph.microsoft.com/v1.0";

    [TestCase("hasgroups", "true", true)]
    [TestCase("hasgroups", "True", true)]
    [TestCase("hasgroups", "false", false)]
    [TestCase("_claim_names", "{\"groups\":\"src1\"}", true)]
    [TestCase("_claim_names", "{\"other\":\"src1\"}", false)]
    [TestCase("_claim_names", "pas du json", false)]
    [TestCase("groups", "aaa", false)]
    public void IsOverage_WhenTokenCarriesAMarker_ShouldDetectItOnlyForGroups(string type, string value, bool expected) =>
        Assert.That(GroupOverage.IsOverage([new Claim("sub", "x"), new Claim(type, value)]), Is.EqualTo(expected));

    [Test]
    public void IsOverage_WhenTokenHasNoClaims_ShouldBeFalse() => Assert.That(GroupOverage.IsOverage([]), Is.False);

    [Test]
    public void Cache_WhenWithinTtl_ShouldServeThenForgetAfterwards()
    {
        var time = new FakeTime();
        var cache = new GraphGroupsCache(time);
        cache.Set("p", "U1", [new GraphGroup("g1", "G1")], TimeSpan.FromMinutes(10));

        time.Advance(TimeSpan.FromMinutes(9));
        var hitEarly = cache.TryGet("p", "u1", out var groups);
        time.Advance(TimeSpan.FromMinutes(2));

        Assert.Multiple(() =>
        {
            Assert.That(hitEarly, Is.True);
            Assert.That(groups.Select(g => g.Id), Is.EqualTo(["g1"]));
            Assert.That(cache.TryGet("p", "u1", out _), Is.False);
            Assert.That(cache.TryGet("autre", "u1", out _), Is.False);
        });
    }

    [Test]
    public async Task UserGroupsAsync_WhenGraphPagesTheGroups_ShouldReadEveryPage()
    {
        var handler = new GraphHandler();
        var client = Client(handler, out var provider);

        var groups = await client.UserGroupsAsync(provider, "oid-1", CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(groups, Has.Count.EqualTo(3));
            Assert.That(groups.Select(g => g.Id), Is.EqualTo(["g1", "g2", "g3"]));
            Assert.That(handler.GraphCalls, Has.Count.EqualTo(2));
        });
    }

    [Test]
    public async Task UserGroupsCachedAsync_WhenAskedTwice_ShouldReadGraphOnce()
    {
        var handler = new GraphHandler();
        var client = Client(handler, out var provider);

        await client.UserGroupsCachedAsync(provider, "oid-1", CancellationToken.None);
        var again = await client.UserGroupsCachedAsync(provider, "oid-1", CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(again, Has.Count.EqualTo(3));
            Assert.That(handler.GraphCalls, Has.Count.EqualTo(2));
        });
    }

    [Test]
    public async Task UserGroupsCachedAsync_WhenGraphRefuses_ShouldThrowAndKeepNothing()
    {
        var handler = new GraphHandler { Fail = true };
        var client = Client(handler, out var provider);

        await Assert.ThatAsync(async () => await client.UserGroupsCachedAsync(provider, "oid-1", CancellationToken.None), Throws.TypeOf<GraphPermissionException>());
        handler.Fail = false;
        var later = await client.UserGroupsCachedAsync(provider, "oid-1", CancellationToken.None);

        Assert.That(later, Has.Count.EqualTo(3));
    }

    [Test]
    public async Task GroupMembers_WhenGraphCountsAndPages_ShouldUseTransitiveMembersLikeSignInAndKeepThemBriefly()
    {
        var handler = new GraphHandler();
        var client = Client(handler, out var provider);

        var count = await client.GroupMemberCountAsync(provider, "grp-1", CancellationToken.None);
        var again = await client.GroupMemberCountAsync(provider, "grp-1", CancellationToken.None);
        var people = await client.GroupPeopleAsync(provider, "grp-1", CancellationToken.None);
        await client.GroupPeopleAsync(provider, "grp-1", CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That((count, again), Is.EqualTo((3, 3)));
            Assert.That(handler.EventualCalls, Has.Count.EqualTo(1), "$count demande ConsistencyLevel: eventual");
            // Nested ones included, as at sign-in (token groups and transitiveMemberOf): never /members alone.
            Assert.That(handler.GraphCalls, Has.All.Contains("/transitiveMembers/microsoft.graph.user"));
            Assert.That(handler.GraphCalls, Has.Count.EqualTo(3), "un $count puis deux pages, le reste en mémoire");
            Assert.That(people.Select(p => p.DisplayName), Is.EqualTo(["Ana", "Bob", "Cy"]), "toutes les pages, une ligne par personne");
            Assert.That(people.Select(p => p.Mail ?? p.UserPrincipalName), Is.EqualTo(["ana@x.example", "bob@x.example", "cy@x.example"]));
        });
    }

    [Test]
    public async Task GroupPeopleAsync_WhenAskedAfresh_ShouldReadAgainWithinTheCacheTime()
    {
        var handler = new GraphHandler();
        var client = Client(handler, out var provider);
        await client.GroupPeopleAsync(provider, "grp-1", CancellationToken.None);
        var before = handler.GraphCalls.Count;

        await client.GroupPeopleAsync(provider, "grp-1", CancellationToken.None, fresh: true);

        Assert.That(handler.GraphCalls, Has.Count.GreaterThan(before));
    }

    [Test]
    public async Task GroupMemberCountAsync_WhenPermissionMissing_ShouldThrowPermissionAndKeepNothing()
    {
        var handler = new GraphHandler { Fail = true };
        var client = Client(handler, out var provider);

        await Assert.ThatAsync(async () => await client.GroupMemberCountAsync(provider, "grp-1", CancellationToken.None), Throws.TypeOf<GraphPermissionException>());
        await Assert.ThatAsync(async () => await client.GroupPeopleAsync(provider, "grp-1", CancellationToken.None), Throws.TypeOf<GraphPermissionException>());
        handler.Fail = false;

        Assert.That(await client.GroupMemberCountAsync(provider, "grp-1", CancellationToken.None), Is.EqualTo(3));
    }

    [Test]
    public async Task GroupMemberCountAsync_WhenTheAnswerIsNotANumber_ShouldFailInsteadOfSayingZero()
    {
        var client = Client(new GraphHandler(), out var provider);

        await Assert.ThatAsync(async () => await client.GroupMemberCountAsync(provider, "grp-unknown", CancellationToken.None), Throws.TypeOf<OidcUnavailableException>());
    }

    private static GraphClient Client(GraphHandler handler, out OidcProvider provider)
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(call => int.Parse(call.Arg<SettingDefinition>().Default, CultureInfo.InvariantCulture));
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(handler, false));
        var oidc = new OidcClient(factory, settings, NullLogger<OidcClient>.Instance, new Wilco.Api.Services.EndpointUrlRules(true));
        provider = new OidcProvider("p1", SignInProviderKind.Entra, "Entra", "t", "http://localhost/t/v2.0", "cid", "secret", "openid", null, true);
        return new GraphClient(oidc, factory, new FakeTime());
    }

    private sealed class FakeTime : TimeProvider
    {
        private DateTimeOffset _Now = new(2026, 11, 3, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _Now;
        public void Advance(TimeSpan span) => _Now += span;
    }

    private sealed class GraphHandler : HttpMessageHandler
    {
        public bool Fail { get; set; }
        public List<string> GraphCalls { get; } = [];
        public List<string> EventualCalls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            var body = url switch
            {
                _ when url.EndsWith("openid-configuration", StringComparison.Ordinal) =>
                    "{\"issuer\":\"http://localhost/t/v2.0\",\"token_endpoint\":\"http://localhost/token\",\"jwks_uri\":\"http://localhost/keys\"}",
                _ when url.EndsWith("/keys", StringComparison.Ordinal) => "{\"keys\":[]}",
                _ when url.EndsWith("/token", StringComparison.Ordinal) => "{\"access_token\":\"app-token\"}",
                _ when url.StartsWith(Graph + "/users/oid-1/transitiveMemberOf", StringComparison.Ordinal) && !url.Contains("skiptoken", StringComparison.Ordinal) =>
                    $"{{\"value\":[{{\"id\":\"g1\",\"displayName\":\"G1\"}},{{\"id\":\"g2\",\"displayName\":\"G2\"}}],\"@odata.nextLink\":\"{Graph}/users/oid-1/transitiveMemberOf/microsoft.graph.group?$skiptoken=A\"}}",
                _ when url.Contains("skiptoken=A", StringComparison.Ordinal) => "{\"value\":[{\"id\":\"g3\",\"displayName\":\"G3\"}]}",
                _ when url.EndsWith("/groups/grp-1/transitiveMembers/microsoft.graph.user/$count", StringComparison.Ordinal) => "3",
                _ when url.StartsWith(Graph + "/groups/grp-1/transitiveMembers/microsoft.graph.user?", StringComparison.Ordinal) && !url.Contains("skiptoken", StringComparison.Ordinal) =>
                    $"{{\"value\":[{{\"id\":\"U-1\",\"displayName\":\"Ana\",\"mail\":\"ana@x.example\",\"userPrincipalName\":\"ana@x.example\"}},{{\"id\":\"u-2\",\"displayName\":\"Bob\",\"userPrincipalName\":\"bob@x.example\"}}],\"@odata.nextLink\":\"{Graph}/groups/grp-1/transitiveMembers/microsoft.graph.user?$skiptoken=M\"}}",
                _ when url.Contains("skiptoken=M", StringComparison.Ordinal) => "{\"value\":[{\"id\":\"u-3\",\"displayName\":\"Cy\",\"userPrincipalName\":\"cy@x.example\"},{\"id\":\"u-1\",\"displayName\":\"Ana\",\"userPrincipalName\":\"ana@x.example\"}]}",
                _ => "{}"
            };
            if (url.StartsWith(Graph, StringComparison.Ordinal))
            {
                GraphCalls.Add(url);
                if (request.Headers.TryGetValues("ConsistencyLevel", out var level) && level.Contains("eventual"))
                    EventualCalls.Add(url);
                if (Fail)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("{\"error\":\"denied\"}", Encoding.UTF8, "application/json") });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }
}
