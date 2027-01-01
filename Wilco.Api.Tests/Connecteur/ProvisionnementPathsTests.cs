using Wilco.Connecteur.Identite;

namespace Wilco.Api.Tests.Connecteur;

/// <summary>Invariant 14: the provisioning token only touches the users of the wilco realm and reads groups, ACLs and roles; never an ACL write.</summary>
[TestFixture]
public sealed class ProvisionnementPathsTests
{
    private static KeyValuePair<string, string?> F(string key, string value) => new(key, value);

    [TestCase("access/users?full=1")]
    [TestCase("access/users/jules%40example.net%40wilco")]
    [TestCase("access/users/jules%40example.net%40wilco/token")]
    [TestCase("access/groups")]
    [TestCase("access/groups/wilco-admin-infra")]
    [TestCase("access/acl")]
    [TestCase("access/roles")]
    public void Autorise_WhenReadingAllowedPaths_ShouldBeTrue(string path) =>
        Assert.That(ProvisionnementPaths.Autorise(HttpMethod.Get, path), Is.True);

    [TestCase("access/domains")]
    [TestCase("access/tfa")]
    [TestCase("access/permissions")]
    [TestCase("access/users/root%40pam")]
    [TestCase("access/users/x%40pve/token")]
    [TestCase("cluster/resources")]
    [TestCase("nodes/pve1/qemu")]
    [TestCase("access/users/../domains")]
    [TestCase("access/ticket")]
    [TestCase("access/users?full=1;enabled=0")]
    public void Autorise_WhenReadingOtherPaths_ShouldBeFalse(string path) =>
        Assert.That(ProvisionnementPaths.Autorise(HttpMethod.Get, path), Is.False);

    // Proxmox also reads URL parameters; a query on a write, or other than "full" on a read, is refused.
    [TestCase("PUT", "access/users/jules%40example.net%40wilco?groups=admins")]
    [TestCase("POST", "access/users?userid=jules%40example.net%40wilco&groups=admins")]
    [TestCase("PUT", "access/users/jules%40example.net%40wilco/token/t?privsep=0")]
    [TestCase("GET", "access/acl?path=/&roles=Administrator")]
    public void Autorise_WhenAclInQuery_ShouldRefuse(string method, string path) =>
        Assert.That(ProvisionnementPaths.Autorise(new HttpMethod(method), path, [new("userid", "jules@example.net@wilco")]), Is.False);

    [TestCase("PUT")]
    [TestCase("POST")]
    [TestCase("DELETE")]
    public void Autorise_WhenWritingTheAcl_ShouldBeFalse(string method)
    {
        var verbe = new HttpMethod(method);
        Assert.Multiple(() =>
        {
            Assert.That(ProvisionnementPaths.Autorise(verbe, "access/acl", [F("path", "/"), F("roles", "Administrator"), F("groups", "wilco-x")]), Is.False);
            Assert.That(ProvisionnementPaths.Autorise(verbe, "access/acl"), Is.False);
            Assert.That(ProvisionnementPaths.Autorise(verbe, "access/groups/wilco-admin-infra"), Is.False);
            Assert.That(ProvisionnementPaths.Autorise(verbe, "access/roles"), Is.False);
        });
    }

    [Test]
    public void Autorise_WhenCreatingAUserOfTheWilcoRealmInAWilcoGroup_ShouldBeTrue() =>
        Assert.That(ProvisionnementPaths.Autorise(HttpMethod.Post, "access/users", [F("userid", "jules@example.net@wilco"), F("groups", "wilco-admin-infra"), F("comment", "oid")]), Is.True);

    [TestCase("jules@pve", "wilco-admin-infra")]
    [TestCase("root@pam", "wilco-admin-infra")]
    [TestCase("jules@example.net@wilco", "Administrators")]
    [TestCase("jules@example.net@wilco", "wilco-admin-infra,admins")]
    public void Autorise_WhenCreatingAUserOutsideTheRealmOrTheGroups_ShouldBeFalse(string userId, string groups) =>
        Assert.That(ProvisionnementPaths.Autorise(HttpMethod.Post, "access/users", [F("userid", userId), F("groups", groups)]), Is.False);

    [Test]
    public void Autorise_WhenChangingOrDeletingAUserOrItsTokens_ShouldFollowTheRealm()
    {
        const string id = "access/users/jules%40example.net%40wilco";
        Assert.Multiple(() =>
        {
            Assert.That(ProvisionnementPaths.Autorise(HttpMethod.Put, id, [F("groups", "wilco-lecture-infra")]), Is.True);
            Assert.That(ProvisionnementPaths.Autorise(HttpMethod.Put, id, [F("groups", "admins")]), Is.False);
            Assert.That(ProvisionnementPaths.Autorise(HttpMethod.Delete, id), Is.True);
            Assert.That(ProvisionnementPaths.Autorise(HttpMethod.Post, id + "/token/wilco", [F("privsep", "0")]), Is.True);
            Assert.That(ProvisionnementPaths.Autorise(HttpMethod.Delete, id + "/token/auto"), Is.True);
            Assert.That(ProvisionnementPaths.Autorise(HttpMethod.Delete, "access/users/root%40pam"), Is.False);
            Assert.That(ProvisionnementPaths.Autorise(HttpMethod.Post, "access/users/x%40pve/token/wilco", [F("privsep", "0")]), Is.False);
        });
    }

    [Test]
    public async Task SendAsync_WhenPathIsOutsideTheList_ShouldThrowBeforeAnyRequest()
    {
        var inner = new CountingTransport();
        var transport = new TransportProvisionnement(inner);

        _ = await Assert.ThrowsAsync<InvalidOperationException>(() => transport.SendAsync(HttpMethod.Put, "access/acl", [F("path", "/")], null, TimeSpan.FromSeconds(1), CancellationToken.None));
        _ = await Assert.ThrowsAsync<InvalidOperationException>(() => transport.SendAsync(HttpMethod.Get, "nodes/pve1/status", null, null, TimeSpan.FromSeconds(1), CancellationToken.None));
        Assert.That(inner.Calls, Is.Zero);
    }

    private sealed class CountingTransport : Wilco.Connecteur.Proxmox.IProxmoxTransport
    {
        public int Calls { get; private set; }

        public Task<System.Text.Json.JsonElement> SendAsync(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string?>>? form, Func<HttpContent>? body,
            TimeSpan timeout, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(default(System.Text.Json.JsonElement));
        }

        public Task<Wilco.Connecteur.Proxmox.ProxmoxDownload> DownloadAsync(string path, IReadOnlyDictionary<string, string?>? query, TimeSpan timeout, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Wilco.Connecteur.Proxmox.EntryPointProbe>> ProbeEntryPointsAsync(TimeSpan timeout, CancellationToken ct) => throw new NotSupportedException();
    }
}
