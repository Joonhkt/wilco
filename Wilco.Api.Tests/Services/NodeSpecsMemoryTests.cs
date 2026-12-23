using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Memory modules of a node: the management card first, dmidecode through the maintenance key only if the card gave nothing.</summary>
[TestFixture]
public sealed class NodeSpecsMemoryTests
{
    [Test]
    public async Task AllRules()
    {
        MemoryModuleReading[] card = [new("DDR5", 4800, 32768, "Enabled", "DIMM.A1")];
        IReadOnlyList<MemorySlot> dmi = [new("DIMM_A1", true, 32L << 30, "DDR4", 3200, 2933)];
        var calls = 0;
        Task<IReadOnlyList<MemorySlot>?> Read() => Task.FromResult<IReadOnlyList<MemorySlot>?>(++calls > 0 ? dmi : null);

        // Get_WhenRedfishGivesModules_ShouldNotOpenSsh
        var viaCard = await NodeSpecsService.MemoryAsync(card, true, Read);
        // Get_WhenNoCardAndTheKeyIsReady_ShouldFillSlotsFromDmidecode (also: card without a module or unreadable)
        var viaSsh = await NodeSpecsService.MemoryAsync(null, true, Read);
        var viaEmptyCard = await NodeSpecsService.MemoryAsync([], true, Read);
        var callsBeforeOffline = calls;
        // Get_WhenNoCardAndNoKey_ShouldReturnTodaySpecs (key absent: null read; silent node: not tried)
        var noKey = await NodeSpecsService.MemoryAsync(null, true, () => Task.FromResult<IReadOnlyList<MemorySlot>?>(null));
        var offline = await NodeSpecsService.MemoryAsync(null, false, Read);

        Assert.Multiple(() =>
        {
            Assert.That(viaCard, Is.EqualTo((card, "ipmi")));
            Assert.That(calls, Is.EqualTo(2), "une seule lecture SSH par carte sans barrette, aucune quand la carte répond");
            Assert.That(viaSsh.Source, Is.EqualTo("ssh"));
            Assert.That(viaSsh.Modules!.Single().Locator, Is.EqualTo("DIMM_A1"));
            Assert.That(viaEmptyCard.Source, Is.EqualTo("ssh"));
            Assert.That(noKey, Is.EqualTo(((IReadOnlyList<MemoryModuleReading>?)null, (string?)null)));
            Assert.That(offline.Source, Is.Null);
            Assert.That(calls, Is.EqualTo(callsBeforeOffline), "nœud muet : pas de SSH");
        });
    }
}
