using System.Net;
using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Infra admin given on two datacenters one after the other: a datacenter does not give admin (Permissions on "all"), each scope
///     is given immediately, none is merged into a pending request.
/// </summary>
public sealed partial class AttackSweepIntegrationTests
{
    [Test]
    public async Task AdminGain_WhenTwoDatacenterScopesAreGiven_ShouldGiveEachOne()
    {
        var target = await ActivateAsync("gain.deux", "Gain Deux Périmètres");
        await AdminUserAsync("conf.gain.deux", "Conf Gain Deux");

        using var first = await SendRawAsync(HttpMethod.Post, "/api/rights/assignments", Grant(target.Id, _A));
        using var second = await SendRawAsync(HttpMethod.Post, "/api/rights/assignments", Grant(target.Id, _B));
        var given = (await GetAsync<IReadOnlyList<AssignmentDto>>(_Admin, "/api/rights/assignments"))
            .Where(a => a.PrincipalId == target.Id && a.Profile == Profiles.AdminInfra).Select(a => a.ScopeId).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(given, Is.EquivalentTo(new[] { ObjectGroupRules.BuiltInId(_A.Id), ObjectGroupRules.BuiltInId(_B.Id) }));
        });

        static AssignmentRequest Grant(string id, DatacenterDto dc) => new()
        {
            PrincipalType = PrincipalType.User, PrincipalId = id, Profile = Profiles.AdminInfra, ScopeType = ScopeType.Group,
            ScopeId = ObjectGroupRules.BuiltInId(dc.Id), ScopeLabel = dc.Name
        };
    }
}
