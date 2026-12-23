using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ProbeMigrationRulesTests
{
    private static UptimeMonitorDto Monitor(string? url, string? group = null, params UptimeTagDto[] tags) => new()
    {
        Id = 7, Name = "svc", Url = url, GroupName = group, Tags = tags
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("""Map_WhenAnAddressIsPublished_ShouldDeduceTheTypeFromIt ("https://a.example/health", ProbeType.Http)""", () => Map_WhenAnAddressIsPublished_ShouldDeduceTheTypeFromIt("https://a.example/health", ProbeType.Http)),
            ("""Map_WhenAnAddressIsPublished_ShouldDeduceTheTypeFromIt ("HTTP://a.example", ProbeType.Http)""", () => Map_WhenAnAddressIsPublished_ShouldDeduceTheTypeFromIt("HTTP://a.example", ProbeType.Http)),
            ("""Map_WhenAnAddressIsPublished_ShouldDeduceTheTypeFromIt ("db.example:5432", ProbeType.Tcp)""", () => Map_WhenAnAddressIsPublished_ShouldDeduceTheTypeFromIt("db.example:5432", ProbeType.Tcp)),
            ("""Map_WhenAnAddressIsPublished_ShouldDeduceTheTypeFromIt ("10.0.0.5:22", ProbeType.Tcp)""", () => Map_WhenAnAddressIsPublished_ShouldDeduceTheTypeFromIt("10.0.0.5:22", ProbeType.Tcp)),
            ("""Map_WhenAnAddressIsPublished_ShouldDeduceTheTypeFromIt ("10.0.0.1", ProbeType.Icmp)""", () => Map_WhenAnAddressIsPublished_ShouldDeduceTheTypeFromIt("10.0.0.1", ProbeType.Icmp)),
            ("""Map_WhenAnAddressIsPublished_ShouldDeduceTheTypeFromIt ("host.example", ProbeType.Icmp)""", () => Map_WhenAnAddressIsPublished_ShouldDeduceTheTypeFromIt("host.example", ProbeType.Icmp)),
            ("Map_WhenTheMonitorHasNoAddress_ShouldLeaveItInUptimeKuma (null)", () => Map_WhenTheMonitorHasNoAddress_ShouldLeaveItInUptimeKuma(null)),
            ("""Map_WhenTheMonitorHasNoAddress_ShouldLeaveItInUptimeKuma ("")""", () => Map_WhenTheMonitorHasNoAddress_ShouldLeaveItInUptimeKuma("")),
            ("""Map_WhenTheMonitorHasNoAddress_ShouldLeaveItInUptimeKuma ("   ")""", () => Map_WhenTheMonitorHasNoAddress_ShouldLeaveItInUptimeKuma("   ")),
            ("ClientOf_WhenNeitherTagNorGroupIsUsable_ShouldReturnNull", ClientOf_WhenNeitherTagNorGroupIsUsable_ShouldReturnNull),
            ("ClientOf_WhenAClientTagExists_ShouldPreferItOverTheGroup", ClientOf_WhenAClientTagExists_ShouldPreferItOverTheGroup),
            ("ClientOf_WhenOnlyAGroupExists_ShouldTurnItIntoACode", ClientOf_WhenOnlyAGroupExists_ShouldTurnItIntoACode));

        void Map_WhenAnAddressIsPublished_ShouldDeduceTheTypeFromIt(string url, ProbeType expected)
        {
            var item = ProbeMigrationRules.Map(Monitor(url));

            Assert.Multiple(() =>
            {
                Assert.That(item.Ready, Is.True);
                Assert.That(item.Type, Is.EqualTo(expected));
                Assert.That(item.Target, Is.EqualTo(url));
                Assert.That(item.MonitorId, Is.EqualTo(7));
            });
        }

        void Map_WhenTheMonitorHasNoAddress_ShouldLeaveItInUptimeKuma(string? url)
        {
            var item = ProbeMigrationRules.Map(Monitor(url, "Acme"));

            Assert.Multiple(() =>
            {
                Assert.That(item.Ready, Is.False);
                Assert.That(item.Reason, Is.EqualTo("no-address"));
                Assert.That(item.ClientCode, Is.EqualTo("acme"));
            });
        }

        void ClientOf_WhenNeitherTagNorGroupIsUsable_ShouldReturnNull()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ProbeMigrationRules.ClientOf(Monitor("https://a.example")), Is.Null);
                Assert.That(ProbeMigrationRules.ClientOf(Monitor("https://a.example", "  ", new UptimeTagDto("client", " "))), Is.Null);
                Assert.That(ProbeMigrationRules.ClientOf(Monitor("https://a.example", "***")), Is.Null);
            });
        }

        void ClientOf_WhenAClientTagExists_ShouldPreferItOverTheGroup()
        {
            var code = ProbeMigrationRules.ClientOf(Monitor("https://a.example", "Autre groupe", new UptimeTagDto("Client", "Acme Corp")));

            Assert.That(code, Is.EqualTo("acme-corp"));
        }

        void ClientOf_WhenOnlyAGroupExists_ShouldTurnItIntoACode()
        {
            Assert.That(ProbeMigrationRules.ClientOf(Monitor("https://a.example", " Société_Nord ")), Is.EqualTo("soci-t-_nord"));
        }
    }
}
