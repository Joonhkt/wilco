using Entities.Localization;
using System.ComponentModel.DataAnnotations;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Wilco.Api.Middleware;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class RapportsQualificationU06Tests
{
    [Test]
    public void Describe_WhenRangeIsBroken_ShouldSayItInFrench()
    {
        var state = new ModelStateDictionary();
        state.AddModelError("Cores", new System.ComponentModel.DataAnnotations.RangeAttribute(1, 2048).FormatErrorMessage("Cores"));

        // Without a known body type, the field name stays that of the property.
        Assert.That(BindingErrorTexts.Describe(state, null)["Cores"], Is.EqualTo(new[] { "Le champ « Cores » doit être compris entre 1 et 2048." }));
    }

    [Test]
    public void Describe_WhenBodyTypeLabelsItsFields_ShouldNameThemInFrenchEverywhere()
    {
        using var _ = new LanguageScope(Languages.French);
        var state = new ModelStateDictionary();
        state.AddModelError("Cores", new System.ComponentModel.DataAnnotations.RangeAttribute(1, 2048).FormatErrorMessage("Cores"));
        state.AddModelError("Threads", new System.ComponentModel.DataAnnotations.RangeAttribute(1, 4096).FormatErrorMessage("Threads"));
        state.AddModelError("Model", new MaxLengthAttribute(64).FormatErrorMessage("Model"));

        var errors = BindingErrorTexts.Describe(state, typeof(LoadCpuTargetRequest));

        Assert.That(errors["Cores"], Is.EqualTo(new[] { "Le champ « Cœurs » doit être compris entre 1 et 2048." }));
        Assert.That(errors["Threads"], Is.EqualTo(new[] { "Le champ « Threads » doit être compris entre 1 et 4096." }));
        Assert.That(errors["Model"], Is.EqualTo(new[] { "Le champ « Modèle » est trop long : 64 au plus." }));
    }

    [Test]
    public void Describe_WhenBodyTypeHasNoLabels_ShouldKeepThePropertyName()
    {
        var state = new ModelStateDictionary();
        state.AddModelError("Name", new RequiredAttribute().FormatErrorMessage("Name"));
        state.AddModelError("Limit", new System.ComponentModel.DataAnnotations.RangeAttribute(1, 5).FormatErrorMessage("Limit"));

        var errors = BindingErrorTexts.Describe(state, typeof(Unlabelled));

        Assert.That(errors["Name"], Is.EqualTo(new[] { "Le champ « Name » est obligatoire." }));
        Assert.That(errors["Limit"], Is.EqualTo(new[] { "Le champ « Limit » doit être compris entre 1 et 5." }));
    }

    private sealed record Unlabelled
    {
        public string Name { get; init; } = "";
        public int Limit { get; init; }
    }

    [Test]
    public void Check_WhenModelHasAHiddenCharacter_ShouldRefuseItLikeAnyHiddenText()
    {
        using var _ = new LanguageScope(Languages.French);
        Assert.That(LoadCpuTargetValidator.Check(new LoadCpuTargetRequest { Model = "EPYC\u202E", Cores = 8, Threads = 16 }), Is.EqualTo(Messages.Rapport_Refus_CaracteresCaches));
        Assert.That(LoadCpuTargetValidator.Check(new LoadCpuTargetRequest { Model = "EPYC 7543P", Cores = 8, Threads = 16 }), Is.Null);
        Assert.That(LoadCpuTargetValidator.Check(new LoadCpuTargetRequest { Model = "EPYC", Cores = 8, Threads = 4 }), Is.EqualTo(Messages.Load_CpuTarget_Invalid));
    }

    [Test]
    public void Describe_WhenLengthIsBroken_ShouldSayItInFrench()
    {
        var state = new ModelStateDictionary();
        state.AddModelError("Model", new MaxLengthAttribute(64).FormatErrorMessage("Model"));
        state.AddModelError("Name", new StringLengthAttribute(10).FormatErrorMessage("Name"));
        state.AddModelError("Tag", new MinLengthAttribute(3).FormatErrorMessage("Tag"));

        var errors = BindingErrorTexts.Describe(state, null);

        Assert.That(errors["Model"], Is.EqualTo(new[] { "Le champ « Model » est trop long : 64 au plus." }));
        Assert.That(errors["Name"], Is.EqualTo(new[] { "Le champ « Name » est trop long : 10 au plus." }));
        Assert.That(errors["Tag"], Is.EqualTo(new[] { "Le champ « Tag » est trop court : 3 au moins." }));
    }

    [Test]
    public void Describe_WhenValueIsNotAllowed_ShouldSayItInFrench()
    {
        var state = new ModelStateDictionary();
        state.AddModelError("timeframe", new AllowedValuesAttribute("day", "week").FormatErrorMessage("timeframe"));

        Assert.That(BindingErrorTexts.Describe(state, null)["timeframe"], Is.EqualTo(new[] { "Le champ « timeframe » a une valeur invalide." }));
    }

    [Test]
    public void Describe_WhenAnotherMessage_ShouldKeepItAsIs()
    {
        var state = new ModelStateDictionary();
        state.AddModelError("Name", "Texte déjà lisible.");

        Assert.That(BindingErrorTexts.Describe(state, null)["Name"], Is.EqualTo(new[] { "Texte déjà lisible." }));
    }

    [TestCase(130d, 40d, "Ajouter de la RAM")]
    [TestCase(40d, 108.1, "Ajouter des cœurs")]
    [TestCase(120d, 108.1, "Ajouter de la RAM et des cœurs")]
    public void Limits_WhenNodeLossDoesNotFit_ShouldAskForWhatIsMissing(double ram, double cpu, string expected)
    {
        using var _ = new LanguageScope(Languages.French);
        var n1 = new LoadN1Dto
        {
            Node = "a", Fits = false, RamPercent = ram, CpuPercent = cpu, RamMissing = ram > 100 ? 1 : null, CpuMissing = cpu > 100 ? 1 : null
        };

        var line = LoadLimitRules.Limits([], [], n1, new LoadCapacityThresholds(), new LoadTraceDto()).Single();

        Assert.That(line.Action, Is.EqualTo(expected));
    }
}
