using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Outils;

/// <summary>
///     Tools › Move disks (ceph-vm to ceph-bulk, which only accepts VM disks): containers are listed as "cannot be
///     moved" (box greyed out, unchecked, reason stated) and do not count in the run. Read only: nothing is run.
/// </summary>
[TestFixture]
public sealed class DeplacerDisquesTests : Support.E2EPageTest
{
    [Test]
    public async Task Preview_WhenTheTargetRefusesContainers_ShouldListThemUntickedWithTheReason()
    {
        await GotoAsync($"/tools?dc={(await Support.StackApi.MainAsync()).Id}&tool=disk-move&choice=ceph-vm");
        var target = Page.GetByText("ceph-bulk", new() { Exact = true }).First;
        await Expect(target).ToBeVisibleAsync(new() { Timeout = 60000 });
        await target.ClickAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Voir l'aperçu" }).ClickAsync();

        var row = Page.GetByRole(AriaRole.Row).Filter(new() { HasText = "rootfs" }).Filter(new() { HasText = "CT" }).First;
        await Expect(row).ToBeVisibleAsync(new() { Timeout = 30000 });
        await Expect(row.GetByRole(AriaRole.Checkbox)).ToBeDisabledAsync();
        await Expect(row.GetByRole(AriaRole.Checkbox)).Not.ToBeCheckedAsync();
        await Expect(row).ToContainTextAsync("n'accepte pas les conteneurs");
        await Page.ScreenshotAsync(new() { Path = System.IO.Path.Combine(TestContext.CurrentContext.WorkDirectory, "disk-move-ct-refuses.png"), FullPage = true });
    }
}
