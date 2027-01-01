using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class DirectNumbersTests
{
    private static readonly OperationCode _Start = new(11, 11);
    private DirectNumbers _Numbers = null!;
    private int _Reserved;

    [SetUp]
    public void SetUp() => (_Numbers, _Reserved) = (new DirectNumbers(), 0);

    private Task<string?> GetAsync(params string[] codes) => _Numbers.GetAsync(1, codes, code => Task.FromResult<string?>($"{code}-{++_Reserved}"));

    [Test]
    public async Task TakeAsync_WhenTheEntryIsWritten_ShouldNeverGiveTheNumberAgain()
    {
        var writes = (await GetAsync("1111"), await GetAsync("1111"));
        var entry = await _Numbers.TakeAsync(1, _Start);
        var second = await _Numbers.TakeAsync(1, _Start);
        var next = await GetAsync("1111");
        await _Numbers.TakeAsync(1, _Start);

        Assert.Multiple(() =>
        {
            Assert.That(writes, Is.EqualTo(("1111-1", "1111-1")), "les écritures d'une action partagent son numéro");
            Assert.That(entry, Is.EqualTo("1111-1"));
            Assert.That(second, Is.Null, "une seule ligne de journal le porte");
            Assert.That(next, Is.EqualTo("1111-2"), "l'action suivante a le sien");
        });
    }

    [Test]
    public async Task GetAsync_WhenAnotherActionWasRefused_ShouldNotTakeItsNumber()
    {
        await GetAsync("1111");
        var other = await GetAsync("1155");
        await _Numbers.TakeAsync(1, _Start);

        Assert.That(other, Is.EqualTo("1155-2"));
    }

    [Test]
    public async Task GetAsync_WhenAnOrderWasRefusedWithoutAnEntry_ShouldNeverGiveItsNumberAgain()
    {
        var refused = await GetAsync("1111");
        _Numbers.Close(refused!);
        var next = await GetAsync("1111");

        Assert.That((refused, next, await _Numbers.TakeAsync(1, _Start), await _Numbers.TakeAsync(1, _Start)), Is.EqualTo(("1111-1", "1111-2", "1111-2", (string?)null)));
    }

    [Test]
    public async Task TakeAsync_WhenTheOrderWasRefused_ShouldGiveItsNumberToTheEntryOfTheRefusal()
    {
        _Numbers.Close((await GetAsync("1111"))!);

        Assert.That((await _Numbers.TakeAsync(1, _Start), await _Numbers.TakeAsync(1, _Start)), Is.EqualTo(("1111-1", (string?)null)));
    }

    [Test]
    public async Task GetAsync_WhenAnotherDatacenter_ShouldGiveAnotherNumber()
    {
        await GetAsync("1111");
        var elsewhere = await _Numbers.GetAsync(2, ["1111"], _ => Task.FromResult<string?>("1111-ailleurs"));

        Assert.That((elsewhere, await _Numbers.TakeAsync(1, _Start)), Is.EqualTo(("1111-ailleurs", "1111-1")));
    }
}
