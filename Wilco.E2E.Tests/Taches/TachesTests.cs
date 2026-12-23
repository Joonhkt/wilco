using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Taches;

/// <summary>
///     Tasks and operations: a job really run on the fake Proxmox (bulk snapshot of three VMs, slow tasks if the stack runs with
///     <c>FAKEPVE_TASK_SECONDS</c>) is followed on /jobs/{id}, shows up in /tasks (Operations, My actions) and by its number on /operations/{n°}.
/// </summary>
[TestFixture]
public sealed class TachesTests : Support.E2EPageTest
{
    private readonly HttpClient _Http = new()
    {
        BaseAddress = new Uri((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/api/"),
        Timeout = TimeSpan.FromSeconds(30)
    };

        private string _Dc = "";

    [OneTimeSetUp]
    public async Task FindDatacenterAsync()
    {
        try
        {
            using var list = JsonDocument.Parse(await _Http.GetStringAsync("datacenters"));
            var dc = list.RootElement.GetProperty("data").EnumerateArray()
                .FirstOrDefault(d => d.GetProperty("protection").GetString() == "Production" && d.GetProperty("kind").GetString() == "Pve");
            if (dc.ValueKind != JsonValueKind.Object)
                throw new IgnoreException("aucun datacenter Proxmox de production sur la pile locale.");
            _Dc = dc.GetProperty("id").GetString()!;
        }
        catch (HttpRequestException)
        {
            throw new IgnoreException("pile locale absente.");
        }
    }

    [OneTimeTearDown]
    public async Task CleanAsync()
    {
        try
        {
            // The jobs run by the tests sometimes wait for a VM lock: removing the arming too early would make them fail.
            for (var wait = 0; wait < 60 && await RunningJobsAsync() > 0; wait++)
                await Task.Delay(2000);
            await _Http.DeleteAsync($"datacenters/{_Dc}/arming");
        }
        catch (HttpRequestException)
        {
        }

        _Http.Dispose();
    }

    [Test]
    public async Task Job_WhenStartedForReal_ShouldShowItsStepsItsNumberAndTheOperationPage()
    {
        var (id, number, title) = await StartSnapshotJobAsync();

        await GotoAsync($"/jobs/{id}");
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = title })).ToBeVisibleAsync();
        await Expect(Page.GetByText("Lancé par")).ToBeVisibleAsync();

        // The full number and the short number lead to the same page, with the three steps of the batch.
        foreach (var form in new[] { number, number[(number.IndexOf('.', StringComparison.Ordinal) + 1)..] })
        {
            await GotoAsync($"/operations/{form}");
            await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Opération" })).ToBeVisibleAsync();
            await Expect(Page.GetByText("dev-web-01 (101)")).ToBeVisibleAsync();
            await Expect(Page.GetByText("ci-runner-01 (103)")).ToBeVisibleAsync();
            await Expect(Page.GetByRole(AriaRole.Link, new() { Name = "Ouvrir le lot" })).ToBeVisibleAsync();
        }

        Assert.That(ConsoleErrors, Is.Empty);
    }

    [Test]
    public async Task Job_WhileItRuns_ShouldUpdateTheOpenPageWithoutReload()
    {
        var (id, _, _) = await StartSnapshotJobAsync(102);

        await GotoAsync($"/jobs/{id}");
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Interrompre" }).First).ToBeVisibleAsync();
        // The fake Proxmox tasks last several seconds: the page goes by itself from "in progress" to "OK".
        await Expect(Page.GetByText("OK", new() { Exact = true }).First).ToBeVisibleAsync(new() { Timeout = 150_000 });
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Interrompre" })).ToHaveCountAsync(0);
        Assert.That(ConsoleErrors, Is.Empty);
    }

    [Test]
    public async Task Job_WhenInterrupted_ShouldEndAsInterruptedAndKeepWhatIsDone()
    {
        var (id, _, _) = await StartSnapshotJobAsync(101);

        await GotoAsync($"/jobs/{id}");
        await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { Name = "Interrompre" }).First, Page.GetByRole(AriaRole.Dialog));
        await Page.GetByRole(AriaRole.Dialog).GetByRole(AriaRole.Button, new() { Name = "Interrompre" }).ClickAsync();

        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Interrompre" })).ToHaveCountAsync(0, new() { Timeout = 60_000 });
        // The button immediately becomes "Stop requested": the current step runs to its end, the page updates by itself at the end of the job.
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Interruption demandée" })).ToHaveCountAsync(0, new() { Timeout = 60_000 });
        using var job = JsonDocument.Parse(await _Http.GetStringAsync($"jobs/{id}"));
        Assert.That(job.RootElement.GetProperty("data").GetProperty("state").GetString(), Is.EqualTo("Cancelled"));
    }

    [Test]
    public async Task Job_WhenInterruptionIsConfirmed_ShouldSayItAtOnceAndDisableTheButton()
    {
        var (id, _, _) = await StartSnapshotJobAsync(101);

        await GotoAsync($"/jobs/{id}");
        await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { Name = "Interrompre" }).First, Page.GetByRole(AriaRole.Dialog));
        await Page.GetByRole(AriaRole.Dialog).GetByRole(AriaRole.Button, new() { Name = "Interrompre" }).ClickAsync();

        // The steps in progress run to their end: while they last, the page says "stop requested" and the button no longer invites to click again.
        var requested = Page.GetByRole(AriaRole.Button, new() { Name = "Interruption demandée" });
        await Expect(requested.First).ToBeDisabledAsync(new() { Timeout = 15_000 });
        await Expect(Page.GetByText("interruption demandée", new() { Exact = true })).ToBeVisibleAsync();
        // End of the job awaited: the VM stays taken as long as its step lasts, the next test must not find it busy.
        await Expect(requested).ToHaveCountAsync(0, new() { Timeout = 60_000 });
    }

    [Test]
    public async Task Job_WhenCancellingAnUnknownJob_ShouldAnswerNotFound()
    {
        using var unknown = await _Http.PostAsync("jobs/zzz/cancel", null);
        if ((int)unknown.StatusCode == 403)
            Assert.Ignore("pile lancée en lecture seule.");
        Assert.That((int)unknown.StatusCode, Is.EqualTo(404));
    }

    /// <summary>Stack started read only (<c>pile.sh restart Support</c>): neither Stop nor Retry on screen, and the API refuses (403). Other stack: skipped.</summary>
    [Test]
    public async Task Jobs_WhenTheCallerOnlyReads_ShouldShowNoActionAndTheServerShouldRefuseIt()
    {
        using var probe = await _Http.PostAsync("jobs/inconnu/cancel", null);
        if ((int)probe.StatusCode != 403)
            Assert.Ignore("pile lancée avec le droit d'interrompre : relancer par pile.sh restart Support");

        using var history = JsonDocument.Parse(await _Http.GetStringAsync("jobs/history?states=Error&states=Warning&pageSize=5"));
        var failed = history.RootElement.GetProperty("data").GetProperty("items").EnumerateArray().FirstOrDefault();
        if (failed.ValueKind != JsonValueKind.Object)
            Assert.Ignore("aucun job en échec sur la pile locale.");
        var id = failed.GetProperty("id").GetString()!;

        await GotoAsync($"/jobs/{id}");
        await Expect(Page.GetByRole(AriaRole.Heading).First).ToBeVisibleAsync();
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Réessayer" })).ToHaveCountAsync(0);
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Interrompre" })).ToHaveCountAsync(0);
        using var retry = await _Http.PostAsync($"jobs/{id}/steps/0/retry", null);
        Assert.That((int)retry.StatusCode, Is.EqualTo(403));
        using var cancel = await _Http.PostAsync($"jobs/{id}/cancel", null);
        Assert.That((int)cancel.StatusCode, Is.EqualTo(403));
    }

    [Test]
    public async Task Operation_WhenTheNumberIsUnknown_ShouldSayItReadably()
    {
        await GotoAsync("/operations/11411.26B-9999999");
        await Expect(Page.GetByText("Opération introuvable").Or(Page.GetByText("Page introuvable"))).ToBeVisibleAsync();

        using var refused = await _Http.GetAsync("operations/%20");
        Assert.That((int)refused.StatusCode, Is.EqualTo(400));
        using var unknown = await _Http.GetAsync("operations/zzz");
        Assert.That((int)unknown.StatusCode, Is.EqualTo(404));
    }

    [Test]
    public async Task Tasks_WhenOpened_ShouldListTheJobUnderOperationsAndMyActions()
    {
        var (_, number, title) = await StartSnapshotJobAsync(103);
        var shortNumber = number[(number.IndexOf('.', StringComparison.Ordinal) + 1)..];

        await GotoAsync("/tasks");
        await Expect(Page.GetByRole(AriaRole.Link, new() { Name = shortNumber, Exact = true }).First).ToBeVisibleAsync();
        await Expect(Page.GetByText(title).First).ToBeVisibleAsync();

        await GotoAsync("/tasks?tab=mine");
        await Expect(Page.GetByText(title).First).ToBeVisibleAsync();
        // "My actions": only mine, never those of another person.
        Assert.That(await Page.InnerTextAsync("main"), Does.Not.Contain("q11@local"));

        await GotoAsync("/tasks?tab=proxmox");
        await Expect(Page.GetByRole(AriaRole.Columnheader, new() { Name = "Tâche" })).ToBeVisibleAsync();
        Assert.That(ConsoleErrors, Is.Empty);
    }

    [Test]
    public async Task Jobs_WhenSearchedAndFiltered_ShouldKeepOnlyTheMatchingRowsAndSayWhenThereIsNone()
    {
        var (_, number, title) = await StartSnapshotJobAsync(103);
        var shortNumber = number[(number.IndexOf('.', StringComparison.Ordinal) + 1)..];

        await GotoAsync("/tasks");
        var search = Page.GetByRole(AriaRole.Textbox, new() { Name = "N° ou titre de l'opération" });
        await Expect(search).ToBeVisibleAsync();
        // Prerendered page: a keystroke before Blazor takes over is lost, like a click (see ClickUntilVisibleAsync).
        await Page.WaitForFunctionAsync("() => document.querySelector('.job-history') !== null");
        await Page.WaitForTimeoutAsync(2000);
        await search.FillAsync(shortNumber);
        await Expect(Page.GetByRole(AriaRole.Row)).ToHaveCountAsync(2, new() { Timeout = 10_000 });
        await Expect(Page.GetByRole(AriaRole.Row).Nth(1)).ToContainTextAsync(title.Split('«', '»')[1].Trim());

        await search.FillAsync("aucun-job-ne-porte-ce-titre");
        await Expect(Page.GetByText("Aucune opération ne correspond à ces filtres.")).ToBeVisibleAsync(new() { Timeout = 10_000 });

        Assert.That(ConsoleErrors, Is.Empty);
    }

    [Test]
    public async Task Tasks_WhenTheTabIsUnknown_ShouldFallBackToTheOperationsTab()
    {
        await GotoAsync("/tasks?tab=zzz");
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Tâches" })).ToBeVisibleAsync();
        await Expect(Page.GetByText("Tous les outils")).ToBeVisibleAsync();
    }

    private async Task<int> RunningJobsAsync()
    {
        using var doc = JsonDocument.Parse(await _Http.GetStringAsync("jobs/history?state=Running&pageSize=1"));
        return doc.RootElement.GetProperty("data").GetProperty("total").GetInt32();
    }

    private async Task<(string Id, string Number, string Title)> StartSnapshotJobAsync(params int[] vms)
    {
        using var challengeResponse = await _Http.PostAsync($"datacenters/{_Dc}/arming/challenge", null);
        if (challengeResponse.StatusCode == System.Net.HttpStatusCode.Forbidden)
            Assert.Ignore("pile en lecture seule : ce test lance un vrai job (pile.sh restart DevOps).");
        using var challenge = JsonDocument.Parse(await challengeResponse.Content.ReadAsStringAsync());
        var data = challenge.RootElement.GetProperty("data");
        using var armed = await _Http.PostAsJsonAsync($"datacenters/{_Dc}/arming",
            new { challengeId = data.GetProperty("challengeId").GetString(), code = data.GetProperty("code").GetString() });
        armed.EnsureSuccessStatusCode();

        var name = "e2e" + Guid.NewGuid().ToString("N")[..6];
        using var response = await _Http.PostAsJsonAsync("guests/bulk-snapshot-job", new
        {
            targets = (vms.Length == 0 ? [101, 102, 103] : vms).Select(vm => new { datacenterId = _Dc, vmId = vm }),
            name
        });
        response.EnsureSuccessStatusCode();
        using var job = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var d = job.RootElement.GetProperty("data");
        return (d.GetProperty("id").GetString()!, d.GetProperty("operationNumber").GetString()!, d.GetProperty("title").GetString()!);
    }
}
