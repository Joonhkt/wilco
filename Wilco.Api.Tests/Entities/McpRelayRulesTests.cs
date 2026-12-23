using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class McpRelayRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("RetryAfter_WhenTheApiAnswers_ShouldKeepOnlyTheWaitOfA429 (429, 30, 30)", () => RetryAfter_WhenTheApiAnswers_ShouldKeepOnlyTheWaitOfA429(429, 30, 30)),
            ("RetryAfter_WhenTheApiAnswers_ShouldKeepOnlyTheWaitOfA429 (429, null, null)", () => RetryAfter_WhenTheApiAnswers_ShouldKeepOnlyTheWaitOfA429(429, null, null)),
            ("RetryAfter_WhenTheApiAnswers_ShouldKeepOnlyTheWaitOfA429 (401, 30, null)", () => RetryAfter_WhenTheApiAnswers_ShouldKeepOnlyTheWaitOfA429(401, 30, null)),
            ("""Target_WhenApiBaseUrlGiven_ShouldPointAtTheApiRoot ("http://api:8080/api", "http://api:8080/mcp")""", () => Target_WhenApiBaseUrlGiven_ShouldPointAtTheApiRoot("http://api:8080/api", "http://api:8080/mcp")),
            ("""Target_WhenApiBaseUrlGiven_ShouldPointAtTheApiRoot ("http://api:8080/api/", "http://api:8080/mcp")""", () => Target_WhenApiBaseUrlGiven_ShouldPointAtTheApiRoot("http://api:8080/api/", "http://api:8080/mcp")),
            ("""Target_WhenApiBaseUrlGiven_ShouldPointAtTheApiRoot (null, "http://localhost:5078/mcp")""", () => Target_WhenApiBaseUrlGiven_ShouldPointAtTheApiRoot(null, "http://localhost:5078/mcp")),
            ("""Target_WhenApiBaseUrlGiven_ShouldPointAtTheApiRoot ("https://wilco-api.example.local", "https://wilco-api.example.local/mcp")""", () => Target_WhenApiBaseUrlGiven_ShouldPointAtTheApiRoot("https://wilco-api.example.local", "https://wilco-api.example.local/mcp")),
            ("""ForwardsRequestHeader_WhenGivenAHeader_ShouldKeepOnlyTokenAndMcpHeaders ("Authorization", true)""", () => ForwardsRequestHeader_WhenGivenAHeader_ShouldKeepOnlyTokenAndMcpHeaders("Authorization", true)),
            ("""ForwardsRequestHeader_WhenGivenAHeader_ShouldKeepOnlyTokenAndMcpHeaders ("Accept", true)""", () => ForwardsRequestHeader_WhenGivenAHeader_ShouldKeepOnlyTokenAndMcpHeaders("Accept", true)),
            ("""ForwardsRequestHeader_WhenGivenAHeader_ShouldKeepOnlyTokenAndMcpHeaders ("Mcp-Session-Id", true)""", () => ForwardsRequestHeader_WhenGivenAHeader_ShouldKeepOnlyTokenAndMcpHeaders("Mcp-Session-Id", true)),
            ("""ForwardsRequestHeader_WhenGivenAHeader_ShouldKeepOnlyTokenAndMcpHeaders ("MCP-Protocol-Version", true)""", () => ForwardsRequestHeader_WhenGivenAHeader_ShouldKeepOnlyTokenAndMcpHeaders("MCP-Protocol-Version", true)),
            ("""ForwardsRequestHeader_WhenGivenAHeader_ShouldKeepOnlyTokenAndMcpHeaders ("Cookie", false)""", () => ForwardsRequestHeader_WhenGivenAHeader_ShouldKeepOnlyTokenAndMcpHeaders("Cookie", false)),
            ("""ForwardsRequestHeader_WhenGivenAHeader_ShouldKeepOnlyTokenAndMcpHeaders ("X-Wilco-View-As", false)""", () => ForwardsRequestHeader_WhenGivenAHeader_ShouldKeepOnlyTokenAndMcpHeaders("X-Wilco-View-As", false)),
            ("""ForwardsResponseHeader_WhenGivenAHeader_ShouldDropTransportHeaders ("Content-Type", true)""", () => ForwardsResponseHeader_WhenGivenAHeader_ShouldDropTransportHeaders("Content-Type", true)),
            ("""ForwardsResponseHeader_WhenGivenAHeader_ShouldDropTransportHeaders ("Mcp-Session-Id", true)""", () => ForwardsResponseHeader_WhenGivenAHeader_ShouldDropTransportHeaders("Mcp-Session-Id", true)),
            ("""ForwardsResponseHeader_WhenGivenAHeader_ShouldDropTransportHeaders ("WWW-Authenticate", true)""", () => ForwardsResponseHeader_WhenGivenAHeader_ShouldDropTransportHeaders("WWW-Authenticate", true)),
            ("""ForwardsResponseHeader_WhenGivenAHeader_ShouldDropTransportHeaders ("Transfer-Encoding", false)""", () => ForwardsResponseHeader_WhenGivenAHeader_ShouldDropTransportHeaders("Transfer-Encoding", false)),
            ("""ForwardsResponseHeader_WhenGivenAHeader_ShouldDropTransportHeaders ("Connection", false)""", () => ForwardsResponseHeader_WhenGivenAHeader_ShouldDropTransportHeaders("Connection", false)));

        void RetryAfter_WhenTheApiAnswers_ShouldKeepOnlyTheWaitOfA429(int status, int? seconds, int? expected)
        {
            Assert.That(McpRelayRules.RetryAfter(status, seconds is { } s ? TimeSpan.FromSeconds(s) : null),
                Is.EqualTo(expected is { } e ? TimeSpan.FromSeconds(e) : (TimeSpan?)null));
        }

        void Target_WhenApiBaseUrlGiven_ShouldPointAtTheApiRoot(string? apiBaseUrl, string expected)
        {
            Assert.That(McpRelayRules.Target(apiBaseUrl), Is.EqualTo(new Uri(expected)));
        }

        void ForwardsRequestHeader_WhenGivenAHeader_ShouldKeepOnlyTokenAndMcpHeaders(string name, bool expected)
        {
            Assert.That(McpRelayRules.ForwardsRequestHeader(name), Is.EqualTo(expected));
        }

        void ForwardsResponseHeader_WhenGivenAHeader_ShouldDropTransportHeaders(string name, bool expected)
        {
            Assert.That(McpRelayRules.ForwardsResponseHeader(name), Is.EqualTo(expected));
        }
    }
}
