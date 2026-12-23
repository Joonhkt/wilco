using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Probe form: what is read back from the conditions and what stays in "other conditions".</summary>
[TestFixture]
public sealed class ProbeFormRulesTests
{
    [Test]
    public void Edit_WhenConditionIsStatusLessThan400_ShouldNotAddStatusEquals200()
    {
        var form = ProbeFormRules.Split(ProbeType.Http, ["[STATUS] < 400"]);

        Assert.Multiple(() =>
        {
            Assert.That(form.StatusCode, Is.Null, "champ « Code de réponse attendu » vide : rien n'est ajouté à l'enregistrement");
            Assert.That(form.More, Is.EqualTo(new[] { "[STATUS] < 400" }));
        });
    }

    [Test]
    public void Split_WhenStatusEqualsAndResponseTime_ShouldReadBothAndKeepTheRest()
    {
        var form = ProbeFormRules.Split(ProbeType.Http, ["[STATUS] == 301", "[RESPONSE_TIME] < 500", "[BODY] == ok"]);

        Assert.That((form.StatusCode, form.MaxMs, form.More), Is.EqualTo(((int?)301, (int?)500, (IReadOnlyList<string>)["[BODY] == ok"])));
    }

    [TestCase(ProbeType.Http, 200)]
    [TestCase(ProbeType.WebSocket, 200)]
    [TestCase(ProbeType.Dns, null)]
    public void Split_WhenNoConditionYet_ShouldProposeStatus200ForWebTypesOnly(ProbeType type, int? expected) =>
        Assert.That(ProbeFormRules.Split(type, []).StatusCode, Is.EqualTo(expected));
}
