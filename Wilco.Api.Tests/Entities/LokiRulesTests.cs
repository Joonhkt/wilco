using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Loki: page filters as LogQL, <c>query_range</c> response as lines, base address.</summary>
[TestFixture]
public sealed class LokiRulesTests
{
    private const string Ok = """
        {"status":"success","data":{"resultType":"streams","result":[
          {"stream":{"host":"pve1"},"values":[["1762160460000000000","Nov  3 10:01:00 pve1 sshd[1]: Connection refused"],["1762160400000000000","pve1 pvedaemon: ok"]]},
          {"stream":{"host":"pve1","job":"syslog"},"values":[["1762160430000000000","kernel: timeout waiting"]]}
        ]}}
        """;

    [Test]
    public void BuildQuery_WhenNoFilter_ShouldSelectTheHostOnly() =>
        Assert.That(LokiRules.BuildQuery("host", "pve1", LogStoreFilter.None), Is.EqualTo("{host=\"pve1\"}"));

    [Test]
    public void BuildQuery_WhenTerms_ShouldAddOneCaseInsensitiveEscapedFilterEach()
    {
        var query = LokiRules.BuildQuery("host", "pve1", new LogStoreFilter(["Connection refused", "a.b(c)"], [], []));

        Assert.That(query, Is.EqualTo("{host=\"pve1\"} |~ \"(?i)Connection refused\" |~ \"(?i)a\\\\.b\\\\(c\\\\)\""));
    }

    [Test]
    public void BuildQuery_WhenHostileNodeName_ShouldQuoteWithoutBreakingOut()
    {
        var query = LokiRules.BuildQuery("host", "x\"} |= \"y\\", LogStoreFilter.None);

        Assert.That(query, Is.EqualTo("{host=\"x\\\"} |= \\\"y\\\\\"}"));
    }

    [Test]
    public void BuildQuery_WhenInvalidLabel_ShouldUseHost() =>
        Assert.That(LokiRules.BuildQuery("ho st}", "pve1", LogStoreFilter.None), Does.StartWith("{host=").And.EndsWith("}"));

    [Test]
    public void BuildQuery_WhenErrorLevel_ShouldFilterOnErrorWords()
    {
        var query = LokiRules.BuildQuery("host", "pve1", new LogStoreFilter([], [LogLineLevel.Error], []));

        Assert.That(query, Does.Contain("|~ \"(?i)(?:\\\\b(error|errors"));
    }

    [Test]
    public void LevelPattern_WhenInfoOrAllOrNone_ShouldPushNothing()
    {
        Assert.Multiple(() =>
        {
            Assert.That(LokiRules.LevelPattern([]), Is.Null);
            Assert.That(LokiRules.LevelPattern([LogLineLevel.Info]), Is.Null);
            Assert.That(LokiRules.LevelPattern([LogLineLevel.Error, LogLineLevel.Info]), Is.Null);
        });
    }

    [Test]
    public void LevelPattern_WhenErrorAndWarning_ShouldMatchWhatThePageCallsErrorOrWarning()
    {
        var pattern = new System.Text.RegularExpressions.Regex(LokiRules.LevelPattern([LogLineLevel.Error, LogLineLevel.Warning])!, System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        Assert.Multiple(() =>
        {
            Assert.That(pattern.IsMatch("sshd: Connection refused"), Is.True);
            Assert.That(pattern.IsMatch("kernel: timeout waiting"), Is.True);
            Assert.That(pattern.IsMatch("pvedaemon: started"), Is.False);
        });
    }

    [Test]
    public void BuildQueryString_WhenBuilt_ShouldCarryNanosecondsLimitAndBackwardDirection()
    {
        var from = DateTimeOffset.UnixEpoch.AddSeconds(10);

        var qs = LokiRules.BuildQueryString("{host=\"a\"}", from, from.AddSeconds(5), 99999);

        Assert.That(qs, Is.EqualTo("query=%7Bhost%3D%22a%22%7D&start=10000000000&end=15000000000&limit=5000&direction=backward"));
    }

    [TestCase("http://loki:3100", "http://loki:3100/")]
    [TestCase(" https://loki.example/base/ ", "https://loki.example/base/")]
    public void BaseAddress_WhenValid_ShouldKeepASingleTrailingSlash(string url, string expected) =>
        Assert.That(LokiRules.BaseAddress(url)!.ToString(), Is.EqualTo(expected));

    [TestCase("")]
    [TestCase("loki:3100")]
    [TestCase("ftp://loki")]
    [TestCase("http://user:pass@loki:3100")]
    public void BaseAddress_WhenEmptyOrUnsafe_ShouldBeNull(string url) => Assert.That(LokiRules.BaseAddress(url), Is.Null);

    // Grafana's token is never sent in clear.
    [TestCase("http://grafana:3000", false)]
    [TestCase("https://grafana.example.com", true)]
    public void SecureBaseAddress_WhenHttpOrHttps_ShouldKeepOnlyHttps(string url, bool kept) =>
        Assert.That(LokiRules.SecureBaseAddress(url) is not null, Is.EqualTo(kept));

    [Test]
    public void ParseResponse_WhenStreams_ShouldMergeSortOldestFirstAndDeduceLevels()
    {
        var entries = LokiRules.ParseResponse(Ok, "host", "pve1");

        Assert.Multiple(() =>
        {
            Assert.That(entries, Has.Count.EqualTo(3));
            Assert.That(entries.Select(e => e.At), Is.Ordered);
            Assert.That(entries[0].At, Is.EqualTo(DateTimeOffset.FromUnixTimeSeconds(1762160400)));
            Assert.That(entries[0].Level, Is.EqualTo(LogLineLevel.Info));
            Assert.That(entries[1].Level, Is.EqualTo(LogLineLevel.Warning));
            Assert.That(entries[2].Level, Is.EqualTo(LogLineLevel.Error));
            Assert.That(entries.Select(e => e.Host), Is.All.EqualTo("pve1"));
        });
    }

    [Test]
    public void ParseResponse_WhenNoHostLabel_ShouldUseTheNodeName()
    {
        var json = """{"status":"success","data":{"result":[{"stream":{},"values":[["1762160400000000000","hello"]]}]}}""";

        Assert.That(LokiRules.ParseResponse(json, "host", "pve9")[0].Host, Is.EqualTo("pve9"));
    }

    [Test]
    public void ParseResponse_WhenEmptyResult_ShouldBeEmpty() =>
        Assert.That(LokiRules.ParseResponse("""{"status":"success","data":{"resultType":"streams","result":[]}}""", "host", "n"), Is.Empty);

    [TestCase("not json")]
    [TestCase("""{"status":"error","data":{}}""")]
    [TestCase("""{"status":"success","data":{"result":"x"}}""")]
    [TestCase("[]")]
    public void ParseResponse_WhenNotASuccessfulLokiAnswer_ShouldThrowFormatException(string json) =>
        Assert.Throws<FormatException>(() => LokiRules.ParseResponse(json, "host", "n"));

    [Test]
    public void ParseResponse_WhenMalformedValues_ShouldSkipThem()
    {
        var json = """{"status":"success","data":{"result":[{"stream":{},"values":[["x","a"],["1762160400000000000"],["1762160400000000000","  "],["1762160400000000000","ok"]]}]}}""";

        Assert.That(LokiRules.ParseResponse(json, "host", "n").Select(e => e.Message), Is.EqualTo(new[] { "ok" }));
    }
}
