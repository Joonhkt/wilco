namespace Wilco.Api.Tests.Integration;

/// <summary>MCP reads of the report mail, reports and vulnerabilities, against the fake Proxmox: a short text like the API, never an error.</summary>
public sealed partial class InfraMcpIntegrationTests
{
    [Test]
    public async Task LectSante2Reads_WhenTheTokenReads_ShouldAnswerShortLinesLikeTheApi()
    {
        await using var mcp = await ConnectAsync(_Token);

        var answers = new Dictionary<string, string>();
        foreach (var (tool, args) in new (string, Dictionary<string, object?>)[]
                 {
                     ("get_report_mail", []), ("get_report_summary", []), ("refresh_report_backups", []), ("refresh_report", new() { ["report"] = "pra" }),
                     ("refresh_report", new() { ["report"] = "updates" }), ("get_vulnerability_mine", []), ("refresh_vulnerability", []),
                     ("get_vulnerability_mutes", []), ("get_vulnerability_ports", []), ("get_vulnerability_search", new() { ["query"] = "openssl" })
                 })
            answers[tool + args.GetValueOrDefault("report")] = await TextAsync(mcp, tool, args);

        Assert.Multiple(() =>
        {
            Assert.That(answers["refresh_vulnerability"], Does.StartWith("Failles :"));
            Assert.That(answers["get_report_mail"], Is.Not.Empty);
            Assert.That(answers.Values, Has.All.Not.Contain("An error occurred"));
        });
    }

    [Test]
    public async Task LectSante2Tools_WhenTheTokenOwnerLacksTheRoleOfTheAction_ShouldNotListThem()
    {
        await using var reader = await ConnectAsync(_ReaderToken);
        await using var full = await ConnectAsync(_Token);

        var read = (await reader.ListToolsAsync()).Select(t => t.Name).ToList();
        var all = (await full.ListToolsAsync()).Select(t => t.Name).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(all, Does.Contain("get_report_mail").And.Contain("get_report_summary").And.Contain("get_vulnerability_search"));
            Assert.That(read, Does.Contain("get_report_summary"));
            Assert.That(read, Does.Not.Contain("get_report_mail"), "mail de rapport : rôle de gestion des réglages");
        });
    }
}
