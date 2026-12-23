using System.Text.Json;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Common JSON reader: missing, null or badly typed fields and elements that are not objects never throw.</summary>
[TestFixture]
public sealed class JsonReadTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [Test]
    public void Str_WhenString_ShouldReturnIt() => Assert.That(JsonRead.Str(Json("""{"a":"x"}"""), "a"), Is.EqualTo("x"));

    [TestCase("""{"a":5}""")]
    [TestCase("""{"a":true}""")]
    [TestCase("""{"a":null}""")]
    [TestCase("""{"a":["x"]}""")]
    [TestCase("""{"b":"x"}""")]
    [TestCase("""[1,2]""")]
    [TestCase(""" "texte" """)]
    [TestCase("null")]
    public void Str_WhenNotAStringOrMissingOrNotAnObject_ShouldReturnNull(string json) => Assert.That(JsonRead.Str(Json(json), "a"), Is.Null);

    [Test]
    public void Str_WhenDefaultElement_ShouldReturnNull() => Assert.That(JsonRead.Str(default, "a"), Is.Null);

    [Test]
    public void StrOrNum_WhenStringOrNumber_ShouldReturnText()
    {
        Assert.That(JsonRead.StrOrNum(Json("""{"a":"x"}"""), "a"), Is.EqualTo("x"));
        Assert.That(JsonRead.StrOrNum(Json("""{"a":12}"""), "a"), Is.EqualTo("12"));
        Assert.That(JsonRead.StrOrNum(Json("""{"a":1.50}"""), "a"), Is.EqualTo("1.50"));
    }

    [TestCase("""{"a":true}""")]
    [TestCase("""{"a":null}""")]
    [TestCase("""{"a":{}}""")]
    [TestCase("""{}""")]
    [TestCase("""[]""")]
    public void StrOrNum_WhenOtherTypeOrMissingOrNotAnObject_ShouldReturnNull(string json) => Assert.That(JsonRead.StrOrNum(Json(json), "a"), Is.Null);

    [Test]
    public void IntByName_WhenNumber_ShouldReturnIt() => Assert.That(JsonRead.Int(Json("""{"a":7}"""), "a"), Is.EqualTo(7));

    [TestCase("""{"a":"7"}""")]
    [TestCase("""{"a":7.5}""")]
    [TestCase("""{"a":3000000000}""")]
    [TestCase("""{"a":null}""")]
    [TestCase("""{}""")]
    [TestCase("""[7]""")]
    public void IntByName_WhenNotAnInt32OrMissing_ShouldReturnNull(string json) => Assert.That(JsonRead.Int(Json(json), "a"), Is.Null);

    [Test]
    public void LongByName_WhenInt64Number_ShouldReturnIt() => Assert.That(JsonRead.Long(Json("""{"a":3000000000}"""), "a"), Is.EqualTo(3000000000L));

    [TestCase("""{"a":"7"}""")]
    [TestCase("""{"a":7.5}""")]
    [TestCase("""{}""")]
    [TestCase("""[7]""")]
    public void LongByName_WhenNotAnInt64OrMissing_ShouldReturnNull(string json) => Assert.That(JsonRead.Long(Json(json), "a"), Is.Null);

    [Test]
    public void IsTrue_WhenOnlyBooleanTrue_ShouldBeTrue()
    {
        Assert.That(JsonRead.IsTrue(Json("""{"a":true}"""), "a"), Is.True);
        Assert.That(JsonRead.IsTrue(Json("""{"a":false}"""), "a"), Is.False);
        Assert.That(JsonRead.IsTrue(Json("""{"a":1}"""), "a"), Is.False);
        Assert.That(JsonRead.IsTrue(Json("""{"a":"true"}"""), "a"), Is.False);
        Assert.That(JsonRead.IsTrue(Json("""{}"""), "a"), Is.False);
        Assert.That(JsonRead.IsTrue(Json("""[true]"""), "a"), Is.False);
    }

    [Test]
    public void Prop_WhenNullMissingOrNotAnObject_ShouldReturnNull()
    {
        Assert.That(JsonRead.Prop(Json("""{"a":null}"""), "a"), Is.Null);
        Assert.That(JsonRead.Prop(Json("""{"b":1}"""), "a"), Is.Null);
        Assert.That(JsonRead.Prop(Json("""[1]"""), "a"), Is.Null);
        Assert.That(JsonRead.Prop(null, "a"), Is.Null);
        Assert.That(JsonRead.Prop(Json("""{"a":0}"""), "a")?.GetInt32(), Is.EqualTo(0));
    }

    [Test]
    public void Path_WhenAllLinksPresent_ShouldDescend_ElseNull()
    {
        var root = Json("""{"a":{"b":{"c":"x"}}}""");
        Assert.That(JsonRead.Text(JsonRead.Path(root, "a", "b", "c")), Is.EqualTo("x"));
        Assert.That(JsonRead.Path(root, "a", "z", "c"), Is.Null);
    }

    [Test]
    public void Text_WhenAnyScalar_ShouldReturnRawText_ElseNull()
    {
        Assert.That(JsonRead.Text(Json(""" "x" """)), Is.EqualTo("x"));
        Assert.That(JsonRead.Text(Json("12")), Is.EqualTo("12"));
        Assert.That(JsonRead.Text(Json("true")), Is.EqualTo("true"));
        Assert.That(JsonRead.Text(Json("false")), Is.EqualTo("false"));
        Assert.That(JsonRead.Text(Json("null")), Is.Null);
        Assert.That(JsonRead.Text(Json("{}")), Is.Null);
        Assert.That(JsonRead.Text(Json("[]")), Is.Null);
        Assert.That(JsonRead.Text((JsonElement?)null), Is.Null);
    }

    [Test]
    public void Long_WhenNumberDecimalOrNumericString_ShouldConvert()
    {
        Assert.That(JsonRead.Long((JsonElement?)Json("5")), Is.EqualTo(5));
        Assert.That(JsonRead.Long((JsonElement?)Json("5.9")), Is.EqualTo(5));
        Assert.That(JsonRead.Long((JsonElement?)Json(""" "42" """)), Is.EqualTo(42));
        Assert.That(JsonRead.Long((JsonElement?)Json(""" "abc" """)), Is.Null);
        Assert.That(JsonRead.Long((JsonElement?)Json("true")), Is.Null);
        Assert.That(JsonRead.Long((JsonElement?)null), Is.Null);
    }

    [Test]
    public void Int_WhenOutOfRange_ShouldReturnNull()
    {
        Assert.That(JsonRead.Int((JsonElement?)Json("5")), Is.EqualTo(5));
        Assert.That(JsonRead.Int((JsonElement?)Json("3000000000")), Is.Null);
        Assert.That(JsonRead.Int((JsonElement?)Json(""" "7" """)), Is.EqualTo(7));
    }

    [Test]
    public void Double_WhenNumberOrNumericString_ShouldConvertInvariant()
    {
        Assert.That(JsonRead.Double(Json("1.5")), Is.EqualTo(1.5));
        Assert.That(JsonRead.Double(Json(""" "2.25" """)), Is.EqualTo(2.25));
        Assert.That(JsonRead.Double(Json(""" "2,25" """)), Is.Null);
        Assert.That(JsonRead.Double(Json("true")), Is.Null);
        Assert.That(JsonRead.Double(null), Is.Null);
    }

    [Test]
    public void Bool_WhenVariousForms_ShouldInterpret()
    {
        Assert.That(JsonRead.Bool(Json("true")), Is.True);
        Assert.That(JsonRead.Bool(Json("false")), Is.False);
        Assert.That(JsonRead.Bool(Json("1")), Is.True);
        Assert.That(JsonRead.Bool(Json("0")), Is.False);
        Assert.That(JsonRead.Bool(Json(""" "yes" """)), Is.True);
        Assert.That(JsonRead.Bool(Json(""" "no" """)), Is.False);
        Assert.That(JsonRead.Bool(null), Is.False);
        Assert.That(JsonRead.Bool(null, true), Is.True);
        Assert.That(JsonRead.Bool(Json("{}"), true), Is.True);
    }

    [Test]
    public void Array_WhenNotAnArrayOrMissing_ShouldBeEmpty()
    {
        Assert.That(JsonRead.Array(Json("[1,2]")).Count(), Is.EqualTo(2));
        Assert.That(JsonRead.Array(Json("{}")), Is.Empty);
        Assert.That(JsonRead.Array(null), Is.Empty);
    }
}
