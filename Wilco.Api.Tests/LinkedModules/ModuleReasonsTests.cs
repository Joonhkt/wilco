using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Exceptions;
using Wilco.Api.LinkedModules;
using Wilco.Contrats.Modules;

namespace Wilco.Api.Tests.LinkedModules;

/// <summary>What a person reads for the code with which a module refuses or fails.</summary>
[TestFixture]
public sealed class ModuleReasonsTests
{
    private const string Busy = "Une autre action est déjà en cours à cet endroit : attendez sa fin, puis recommencez.";

    [Test]
    public void Refusal_WhenTheCodeIsKnown_ShouldSayItsSentenceThenTheWordsOfTheModule() =>
        Assert.Multiple(() =>
        {
            Assert.That(ModuleRules.Refusal(new ModuleAnswerDto.Refused("busy", "one at a time")), Is.EqualTo(Busy + " « one at a time »"));
            Assert.That(ModuleRules.Refusal(new ModuleAnswerDto.Failed("timeout", "30 s")), Is.EqualTo("Le service n'a pas répondu à temps. « 30 s »"));
            Assert.That(ModuleRules.Refusal(new ModuleAnswerDto.Failed("too-slow", "30 s")), Is.EqualTo("Le service n'a pas répondu à temps. « 30 s »"));
        });

    [Test]
    public void Done_WhenAModuleRefusesOrFails_ShouldGiveTheSentenceOfItsCodeAndItsWords()
    {
        var refused = Assert.Throws<ApiException>(() => ModuleService.Done<string>(new Answer.Refused(Refusal.Busy, "one at a time")));
        var failed = Assert.Throws<ApiException>(() => ModuleService.Done<string>(new Answer.Failed("no-docker", "docker: not found")));
        var other = Assert.Throws<ApiException>(() => ModuleService.Done<string>(new Answer.Failed("io", "disk full")));

        Assert.Multiple(() =>
        {
            Assert.That((refused!.Message, refused.Context), Is.EqualTo((Busy, "one at a time")));
            Assert.That((failed!.Message, failed.Context), Is.EqualTo(("La commande docker est absente de cet hôte.", "docker: not found")));
            Assert.That((other!.Message, other.Context), Is.EqualTo((Messages.Error_Module_Failed, "disk full")), "a code that says too little");
            Assert.That((refused.ModuleCode, failed.ModuleCode, other.ModuleCode), Is.EqualTo(("busy", "no-docker", "io")));
        });
    }
}
