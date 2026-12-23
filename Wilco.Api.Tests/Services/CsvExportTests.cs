using System.Text;
using Entities.Localization;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class CsvExportTests
{
    private sealed record Row(string Name, double Ratio, bool Running, DateTimeOffset? At);

    private static readonly CsvColumn<Row>[] _Columns =
        [new("Nom", r => r.Name), new("Ratio", r => r.Ratio), new("En marche", r => r.Running), new("Date", r => r.At)];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Build_ShouldUseFrenchSeparatorsAndFormats", Build_ShouldUseFrenchSeparatorsAndFormats),
            ("Build_WhenEnglish_ShouldUseCommaAndPoint", Build_WhenEnglish_ShouldUseCommaAndPoint),
            ("ToBytes_ShouldStartWithUtf8Bom", ToBytes_ShouldStartWithUtf8Bom),
            ("""Build_WhenCellNeedsQuoting_ShouldQuoteAndEscape ("a;b", "\"a;b\"")""", () => Build_WhenCellNeedsQuoting_ShouldQuoteAndEscape("a;b", "\"a;b\"")),
            ("""Build_WhenCellNeedsQuoting_ShouldQuoteAndEscape ("dit \"bonjour\"", "\"dit \"\"bonjour\"\"\"")""", () => Build_WhenCellNeedsQuoting_ShouldQuoteAndEscape("dit \"bonjour\"", "\"dit \"\"bonjour\"\"\"")),
            ("""Build_WhenCellNeedsQuoting_ShouldQuoteAndEscape ("ligne1\nligne2", "\"ligne1\nligne2\"")""", () => Build_WhenCellNeedsQuoting_ShouldQuoteAndEscape("ligne1\nligne2", "\"ligne1\nligne2\"")),
            ("""Build_WhenCellLooksLikeFormula_ShouldNeutralizeIt ("=HYPERLINK(\"x\")")""", () => Build_WhenCellLooksLikeFormula_ShouldNeutralizeIt("=HYPERLINK(\"x\")")),
            ("""Build_WhenCellLooksLikeFormula_ShouldNeutralizeIt ("+1+1")""", () => Build_WhenCellLooksLikeFormula_ShouldNeutralizeIt("+1+1")),
            ("""Build_WhenCellLooksLikeFormula_ShouldNeutralizeIt ("@SUM(A1)")""", () => Build_WhenCellLooksLikeFormula_ShouldNeutralizeIt("@SUM(A1)")),
            ("""Build_WhenCellLooksLikeFormula_ShouldNeutralizeIt ("-cmd")""", () => Build_WhenCellLooksLikeFormula_ShouldNeutralizeIt("-cmd")),
            ("Build_WhenNegativeNumber_ShouldKeepItAsNumber", Build_WhenNegativeNumber_ShouldKeepItAsNumber));

        void Build_ShouldUseFrenchSeparatorsAndFormats()
        {
            var csv = CsvExport.Build([new Row("web-01", 0.5, true, null)], _Columns);

            Assert.That(csv, Is.EqualTo("Nom;Ratio;En marche;Date\r\nweb-01;0,5;oui;\r\n"));
        }

        void Build_WhenEnglish_ShouldUseCommaAndPoint()
        {
            var csv = LanguageScope.Render(Languages.English, () => CsvExport.Build([new Row("web-01", 0.5, true, null)], [_Columns[0], _Columns[1]]));

            Assert.That(csv, Is.EqualTo("Nom,Ratio\r\nweb-01,0.5\r\n"));
        }

        void ToBytes_ShouldStartWithUtf8Bom()
        {
            var bytes = CsvExport.ToBytes("é");
            Assert.That(bytes, Is.EqualTo(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("é")).ToArray()));
        }

        void Build_WhenCellNeedsQuoting_ShouldQuoteAndEscape(string name, string expected) =>
            Assert.That(CsvExport.Build([new Row(name, 0, false, null)], _Columns).Split("\r\n")[1], Does.StartWith(expected + ";"));

        void Build_WhenCellLooksLikeFormula_ShouldNeutralizeIt(string name) =>
            Assert.That(CsvExport.Build([new Row(name, 0, false, null)], _Columns).Split("\r\n")[1], Does.StartWith("'").Or.StartWith("\"'"));

        void Build_WhenNegativeNumber_ShouldKeepItAsNumber() =>
            Assert.That(CsvExport.Build([new Row("x", -1.5, false, null)], _Columns).Split("\r\n")[1], Is.EqualTo("x;-1,5;non;"));

    }

    private sealed class Raw(string text)
    {
        public override string ToString() => text;
    }

    [TestCase("\t=1+1")]
    [TestCase("\r=1+1")]
    [TestCase("\tabc")]
    public void Build_WhenCellStartsWithTabOrCarriageReturn_ShouldNeutralizeIt(string text)
    {
        var lines = CsvExport.Build([new Raw(text)], [new CsvColumn<Raw>(text, r => r)]).Split("\r\n");

        Assert.Multiple(() =>
        {
            Assert.That(lines[0], Does.StartWith("'").Or.StartWith("\"'"), "en-tête");
            Assert.That(lines[1], Does.StartWith("'").Or.StartWith("\"'"), "cellule");
        });
    }
}
