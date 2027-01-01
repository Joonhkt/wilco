using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Parcours;

/// <summary>
///     Journey 5: an account limited to one datacenter. The admin creates an object group (main datacenter only), a role that only reads the infrastructure
///     and a permission group that receives this role on the object group; the stack is restarted with this single group as development
///     identity (variable <c>WILCO_E2E_PILE</c>: the stack script, which accepts <c>restart-e2e [rôles]</c> and keeps the database).
///     Without this variable, the test is skipped. At the end, the stack starts again as admin and everything the test created is deleted.
/// </summary>
[TestFixture]
public sealed class DroitsParcoursTests : ParcoursTest
{
    private const string LimitedRole = "Wilco.Infrastructure";
    private static readonly string[] ReadInfrastructure = ["Infrastructure"];

    [Test]
    public async Task LimitedAccount_WhenRestrictedToOneDatacenter_ShouldSeeOnlyItInInventoryTasksAndVmSheets()
    {
        var pile = Environment.GetEnvironmentVariable("WILCO_E2E_PILE");
        if (string.IsNullOrEmpty(pile) || !File.Exists(pile))
            Assert.Ignore("WILCO_E2E_PILE (script de la pile avec « restart-e2e ») absent : relance en compte limité impossible.");
        var (first, second) = (await Support.StackApi.MainAsync(), await Support.StackApi.SecondAsync());
        var me = (await Http.GetFromJsonAsync<JsonElement>("me/access")).GetProperty("data");
        if (!me.GetProperty("profiles").EnumerateArray().Any(p => p.GetString() == "AdminInfra"))
            Assert.Ignore("pile lancée sans les droits d'admin : relancer par « pile.sh restart-e2e ».");

        var suffix = Guid.NewGuid().ToString("N")[..6];
        var entra = Guid.NewGuid().ToString();
        string? objectGroup = null, role = null, rightsGroup = null;
        long assignment = 0;
        try
        {
            // The admin sees both datacenters: in the Inventory and among the tasks.
            await GotoAsync("/inventory");
            await Expect(Page.GetByText(second.Name, new() { Exact = true }).First).ToBeAttachedAsync(new() { Timeout = 30_000 });
            Assert.That(await TaskDatacentersAsync(), Does.Contain(second.Name).And.Contain(first.Name), "l'admin voit les tâches des deux datacenters");

            // Rights (through the API): object group of main datacenter only, "See the infrastructure" role, linked group, assignment.
            objectGroup = await CreateAsync("rights/objects/groups", new { name = "e2e-p5-" + suffix, members = new[] { new { type = 1, id = first.Id } } });
            role = await CreateAsync("rights/roles", new { name = "e2e-p5-" + suffix, description = "", functions = ReadInfrastructure });
            rightsGroup = await CreateAsync("rights/groups", new { name = "e2e-p5-" + suffix, description = "", entraGroupId = entra });
            using var granted = await Http.PostAsJsonAsync("rights/assignments", new { principalType = 1, principalId = rightsGroup, profile = role, scopeType = 6, scopeId = objectGroup });
            granted.EnsureSuccessStatusCode();
            assignment = (await granted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetInt64();

            // The admin's page closes before the restart (its failed reconnection is not an error of this journey).
            await Page.GotoAsync("about:blank");
            var ignored = ConsoleErrors.Count;
            await RestartAsync(pile, entra);

            // Page 1: Inventory, only the VMs of the main datacenter.
            await GotoAsync("/inventory");
            var main = Page.Locator("main");
            await Expect(Page.GetByText("dev-web-01").First).ToBeVisibleAsync(new() { Timeout = 30_000 });
            await Expect(main).ToContainTextAsync(first.Name);
            await Expect(main).Not.ToContainTextAsync(second.Name);

            // Page 2: page of a VM of the other datacenter, not found (no refusal that says more).
            await GotoAsync($"/datacenters/{second.Id}/vms/101");
            await Expect(Page.GetByText("Page introuvable.")).ToBeVisibleAsync();
            await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "dev-web-01" })).ToHaveCountAsync(0);

            // Page 3: Tasks, those of main datacenter only (page and API).
            await GotoAsync("/tasks?tab=proxmox");
            await Expect(main.GetByRole(AriaRole.Row).Nth(1)).ToBeVisibleAsync(new() { Timeout = 30_000 });
            await Expect(main).Not.ToContainTextAsync(second.Name);
            var seen = await TaskDatacentersAsync();
            Assert.Multiple(() =>
            {
                Assert.That(seen, Does.Contain(first.Name));
                Assert.That(seen, Does.Not.Contain(second.Name), "aucune tâche de l'autre datacenter");
                Assert.That(ConsoleErrors.Skip(ignored), Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors.Skip(ignored)));
            });
        }
        finally
        {
            await RestartAsync(pile, null);
            if (assignment != 0)
                await Http.DeleteAsync("rights/assignments/" + assignment);
            if (rightsGroup is not null)
                await Http.DeleteAsync("rights/groups/" + rightsGroup);
            if (role is not null)
                await Http.DeleteAsync("rights/roles/" + role);
            if (objectGroup is not null)
                await Http.DeleteAsync("rights/objects/groups/" + objectGroup);
        }
    }

    private static async Task<HashSet<string?>> TaskDatacentersAsync()
    {
        using var doc = JsonDocument.Parse(await Http.GetStringAsync("tasks"));
        return doc.RootElement.GetProperty("data").EnumerateArray().Select(t => t.GetProperty("datacenterName").GetString()).ToHashSet();
    }

    private static async Task<string> CreateAsync(string url, object body)
    {
        using var response = await Http.PostAsJsonAsync(url, body);
        var text = await response.Content.ReadAsStringAsync();
        Assert.That(response.IsSuccessStatusCode, Is.True, url + " : " + text);
        return JsonDocument.Parse(text).RootElement.GetProperty("data").GetProperty("id").GetString()!;
    }

    /// <summary>Restarts the stack on the same database: limited account (no role, only the given Entra group), or admin (without group).</summary>
    private static async Task RestartAsync(string pile, string? entraGroup)
    {
        var start = new ProcessStartInfo("bash") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(pile);
        start.ArgumentList.Add("restart-e2e");
        if (entraGroup is not null)
        {
            start.ArgumentList.Add(LimitedRole);
            start.Environment["Authentication__DevGroups"] = entraGroup;
        }
        else
            start.Environment.Remove("Authentication__DevGroups");

        using var process = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        await process.WaitForExitAsync(timeout.Token);
        Assert.That(process.ExitCode, Is.Zero, await output);
    }
}
