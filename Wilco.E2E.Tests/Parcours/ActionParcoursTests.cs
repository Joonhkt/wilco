using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Parcours;

/// <summary>Journey 1: an armed reboot from the VM page shows up in "My actions" (Tasks) then in the Audit.</summary>
[TestFixture]
public sealed class ActionParcoursTests : ParcoursTest
{
    private const int VmId = 101;

    [Test]
    public async Task Reboot_WhenDoneFromTheVmSheet_ShouldShowInMyActionsThenInTheAudit()
    {
        var main = await Support.StackApi.MainAsync();
        var dc = main.Id;
        await ArmAsync(dc);
        using var guest = JsonDocument.Parse(await Http.GetStringAsync($"datacenters/{dc}/guests/{VmId}"));
        var vmName = guest.RootElement.GetProperty("data").GetProperty("summary").GetProperty("name").GetString()!;
        var auditBefore = await AuditCountAsync(dc, "Reboot");
        await GotoAsync("/tasks?tab=mine");
        var rows = Page.Locator("a.myact-row").Filter(new() { HasText = vmName });
        await Expect(Page.GetByRole(AriaRole.Region, new() { Name = "Mes actions" })).ToBeVisibleAsync();
        await Expect(Page.Locator(".myact-list, .myact-empty").First).ToBeVisibleAsync(new() { Timeout = 30_000 }); // list read (may be empty before)
        var before = (await rows.EvaluateAllAsync<string[]>("els => els.map(e => e.getAttribute('href'))")).ToHashSet();

        // Page 1: VM page, a single action.
        await GotoAsync($"/datacenters/{dc}/vms/{VmId}");
        // The power button of the header: a VM with a waiting configuration has a second "Redémarrer" in its banner.
        var reboot = Page.Locator("button.pw-reboot.pw-main");
        await Expect(reboot).ToBeEnabledAsync();
        var dialog = Page.Locator("dialog[open]");
        await ClickUntilVisibleAsync(reboot, dialog);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Redémarrer" }).ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);

        // Page 2: Tasks › My actions, the VM line appears then the task finishes ("OK" state).
        await GotoAsync("/tasks?tab=mine");
        // The reboot line is the one that was not there before (a line count does not hold: the list is re-read from Proxmox).
        ILocator? row = null;
        for (var i = 0; i < 60 && row is null; i++)
        {
            var hrefs = await rows.EvaluateAllAsync<string[]>("els => els.map(e => e.getAttribute('href'))");
            var added = hrefs.FirstOrDefault(h => !before.Contains(h));
            if (added is not null)
                row = Page.Locator($"a.myact-row[href='{added}']");
            else
                await Task.Delay(500);
        }

        Assert.That(row, Is.Not.Null, "une nouvelle ligne de Mes actions pour la VM");
        await Expect(row!.Locator(".myact-state")).ToHaveTextAsync(new System.Text.RegularExpressions.Regex("^\\s*OK\\s*$"), new() { Timeout = 90_000 });

        // Page 3: Audit, the line names the person, the datacenter and the VM.
        await GotoAsync("/audit");
        var audit = Page.Locator("tr.audit-row").Filter(new() { HasText = vmName }).Filter(new() { HasText = main.Name }).First;
        await Expect(audit).ToBeVisibleAsync(new() { Timeout = 30_000 });
        await Expect(audit).ToContainTextAsync(await Support.StackApi.PersonAsync());
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(await AuditCountAsync(dc, "Reboot"), Is.GreaterThan(auditBefore), "une entrée d'audit « Reboot » de plus");
            Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
        });
    }

    private static async Task<int> AuditCountAsync(string dc, string action)
    {
        using var doc = JsonDocument.Parse(await Http.GetStringAsync($"audit?action={action}&datacenterId={dc}"));
        return doc.RootElement.GetProperty("data").GetProperty("items").GetArrayLength();
    }
}
