using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Creation forms: + / − arrows, what greys out the button, last choices retained from
///     "New VM".
/// </summary>
[TestFixture]
public sealed class NewVmFormRulesTests
{
    private static readonly NewVmFormFacts _Ready = new()
    {
        Name = "eval-test-1", HasVnet = true, IpChecked = true, HasNode = true, HasStorage = true
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("SourceRefusal_WhenIsoOrTemplateIsMissingOrRefused_ShouldSaySo", SourceRefusal_WhenIsoOrTemplateIsMissingOrRefused_ShouldSaySo),
            ("Blocker_WhenSeveralFieldsAreWrong_ShouldNameTheFirstInFormOrder", Blocker_WhenSeveralFieldsAreWrong_ShouldNameTheFirstInFormOrder),
            ("Choices_WhenWrittenThenRead_ShouldComeBackAndIgnoreJunk", Choices_WhenWrittenThenRead_ShouldComeBackAndIgnoreJunk),
            ("DiskRefusal_WhenSizeIsOutOfBounds_ShouldSayTheMinimumOrMaximum", DiskRefusal_WhenSizeIsOutOfBounds_ShouldSayTheMinimumOrMaximum),
            ("CloneBlocker_WhenAFieldIsMissing_ShouldNameIt", CloneBlocker_WhenAFieldIsMissing_ShouldNameIt),
            ("UpAndDown_WhenStepIsOne_ShouldMoveByOne", UpAndDown_WhenStepIsOne_ShouldMoveByOne),
            ("Up_WhenStepIsFive_ShouldGoToTheNextMultipleWithinBounds (8, 10)", () => Up_WhenStepIsFive_ShouldGoToTheNextMultipleWithinBounds(8, 10)),
            ("Up_WhenStepIsFive_ShouldGoToTheNextMultipleWithinBounds (10, 15)", () => Up_WhenStepIsFive_ShouldGoToTheNextMultipleWithinBounds(10, 15)),
            ("Up_WhenStepIsFive_ShouldGoToTheNextMultipleWithinBounds (4094, 4095)", () => Up_WhenStepIsFive_ShouldGoToTheNextMultipleWithinBounds(4094, 4095)),
            ("Up_WhenStepIsFive_ShouldGoToTheNextMultipleWithinBounds (4095, 4096)", () => Up_WhenStepIsFive_ShouldGoToTheNextMultipleWithinBounds(4095, 4096)),
            ("Up_WhenStepIsFive_ShouldGoToTheNextMultipleWithinBounds (null, 8)", () => Up_WhenStepIsFive_ShouldGoToTheNextMultipleWithinBounds(null, 8)),
            ("Down_WhenStepIsFive_ShouldGoToThePreviousMultipleWithinBounds (12, 10)", () => Down_WhenStepIsFive_ShouldGoToThePreviousMultipleWithinBounds(12, 10)),
            ("Down_WhenStepIsFive_ShouldGoToThePreviousMultipleWithinBounds (10, 8)", () => Down_WhenStepIsFive_ShouldGoToThePreviousMultipleWithinBounds(10, 8)),
            ("Down_WhenStepIsFive_ShouldGoToThePreviousMultipleWithinBounds (8, 8)", () => Down_WhenStepIsFive_ShouldGoToThePreviousMultipleWithinBounds(8, 8)),
            ("Down_WhenStepIsFive_ShouldGoToThePreviousMultipleWithinBounds (5000, 4096)", () => Down_WhenStepIsFive_ShouldGoToThePreviousMultipleWithinBounds(5000, 4096)),
            ("""Scope_WhenPartsAreMissing_ShouldNeverShowEmptyParentheses ("eval-x", 140002, "pve2", "eval-x (140002) sur pve2")""", () => Scope_WhenPartsAreMissing_ShouldNeverShowEmptyParentheses("eval-x", 140002, "pve2", "eval-x (140002) sur pve2")),
            ("""Scope_WhenPartsAreMissing_ShouldNeverShowEmptyParentheses ("", 140002, "pve2", "VM 140002 sur pve2")""", () => Scope_WhenPartsAreMissing_ShouldNeverShowEmptyParentheses("", 140002, "pve2", "VM 140002 sur pve2")),
            ("""Scope_WhenPartsAreMissing_ShouldNeverShowEmptyParentheses ("eval-x", null, "pve2", "eval-x sur pve2")""", () => Scope_WhenPartsAreMissing_ShouldNeverShowEmptyParentheses("eval-x", null, "pve2", "eval-x sur pve2")),
            ("""Scope_WhenPartsAreMissing_ShouldNeverShowEmptyParentheses ("  ", null, "pve2", "sur pve2")""", () => Scope_WhenPartsAreMissing_ShouldNeverShowEmptyParentheses("  ", null, "pve2", "sur pve2")),
            ("""Scope_WhenPartsAreMissing_ShouldNeverShowEmptyParentheses ("eval-x", null, null, "eval-x")""", () => Scope_WhenPartsAreMissing_ShouldNeverShowEmptyParentheses("eval-x", null, null, "eval-x")),
            ("Scope_WhenAContainerHasNoName_ShouldNameItsKind", Scope_WhenAContainerHasNoName_ShouldNameItsKind));

        void SourceRefusal_WhenIsoOrTemplateIsMissingOrRefused_ShouldSaySo()
        {
            var ready = new CloudTemplateDto { Name = "tpl", Node = "n1", Shared = true, CloudInitDrive = true, Agent = true, SerialConsole = true };

            Assert.Multiple(() =>
            {
                Assert.That(NewVmFormRules.SourceRefusal(NewVmSystem.Iso, false, null, "n1", null), Is.EqualTo("ISO à choisir"));
                Assert.That(NewVmFormRules.SourceRefusal(NewVmSystem.Iso, true, null, "n1", null), Is.Null);
                Assert.That(NewVmFormRules.SourceRefusal(NewVmSystem.Image, false, null, "n1", null), Is.EqualTo("Image à choisir"));
                Assert.That(NewVmFormRules.SourceRefusal(NewVmSystem.Image, false, ready, "n1", null), Is.Null);
                Assert.That(NewVmFormRules.SourceRefusal(NewVmSystem.Template, false, null, "n1", null), Is.EqualTo("Modèle à choisir"));
                Assert.That(NewVmFormRules.SourceRefusal(NewVmSystem.Template, false, ready with { Shared = false }, "n2", null),
                    Does.Contain("disque local à n1"));
                Assert.That(NewVmFormRules.SourceRefusal(NewVmSystem.Template, false, ready, "n2", "Utilisateur obligatoire."),
                    Does.Contain("utilisateur"));
                Assert.That(NewVmFormRules.SourceRefusal(NewVmSystem.Template, false, ready, "n2", null), Is.Null);
            });
        }

        void Blocker_WhenSeveralFieldsAreWrong_ShouldNameTheFirstInFormOrder()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NewVmFormRules.Blocker(_Ready), Is.Null);
                Assert.That(NewVmFormRules.Blocker(_Ready with { Name = " ", DiskRefusal = "8 Go au minimum" }), Is.EqualTo("Nom à saisir"));
                Assert.That(NewVmFormRules.Blocker(_Ready with { DiskRefusal = "8 Go au minimum", CoresRefusal = "vCPU : de 1 à 64" }),
                    Does.Contain("8 Go au minimum"));
                Assert.That(NewVmFormRules.Blocker(_Ready with { IpRefusal = "Plage DHCP" }), Is.EqualTo("IP : plage DHCP"));
                Assert.That(NewVmFormRules.Blocker(_Ready with { IpRefusal = "IP déjà prise" }), Is.EqualTo("IP : IP déjà prise"), "sigle gardé");
                Assert.That(NewVmFormRules.Blocker(_Ready with { IpChecked = false }), Is.EqualTo("IP en cours de vérification"));
                Assert.That(NewVmFormRules.Blocker(_Ready with { NodeRefusal = "En maintenance" }), Is.EqualTo("Nœud : en maintenance"));
                Assert.That(NewVmFormRules.Blocker(_Ready with { StorageRefusal = "Place insuffisante" }), Is.EqualTo("Stockage : place insuffisante"));
                Assert.That(NewVmFormRules.Blocker(_Ready with { MemoryRefusal = "RAM : de 1 à 512 Go" }), Is.EqualTo("RAM : de 1 à 512 Go"));
            });
        }

        void Choices_WhenWrittenThenRead_ShouldComeBackAndIgnoreJunk()
        {
            var choices = new NewVmChoices
            {
                Vnet = "vnet20", Node = "pve2", Storage = "ceph-vm", DiskGb = 30, Cores = 2, MemoryGb = 8,
                DockerReady = true
            };

            Assert.Multiple(() =>
            {
                Assert.That(NewVmFormRules.ReadChoices(NewVmFormRules.WriteChoices(choices)), Is.EqualTo(choices));
                Assert.That(NewVmFormRules.ReadChoices("{pas du json"), Is.Null);
                Assert.That(NewVmFormRules.ReadChoices(null), Is.Null);
                Assert.That(NewVmFormRules.ChoicesKey("paris"), Is.EqualTo("nouvelle-vm.paris"));
                Assert.That(NewVmFormRules.StorageKey("paris"), Is.EqualTo("nouvelle-vm.stockage.paris"), "stockage choisi à la main, par datacenter");
            });
        }

        void DiskRefusal_WhenSizeIsOutOfBounds_ShouldSayTheMinimumOrMaximum()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NewVmFormRules.DiskRefusal(50, 8, 4096, null), Is.Null);
                Assert.That(NewVmFormRules.DiskRefusal(5, 8, 4096, null), Is.EqualTo("8 Go au minimum"));
                Assert.That(NewVmFormRules.DiskRefusal(5, 10, 4096, "tpl-alma9"), Does.Contain("10 Go").And.Contain("tpl-alma9"));
                Assert.That(NewVmFormRules.DiskRefusal(5000, 8, 4096, null), Is.EqualTo("4096 Go au maximum"));
                Assert.That(NewVmFormRules.DiskRefusal(null, 8, 4096, null), Is.EqualTo("Taille à saisir"));
                Assert.That(NewVmFormRules.RangeRefusal(0, 1, 512, Messages.NewVm_Refusal_Memory), Is.EqualTo("RAM : de 1 à 512 Go"));
                Assert.That(NewVmFormRules.RangeRefusal(4, 1, 512, Messages.NewVm_Refusal_Memory), Is.Null);
            });
        }

        void CloneBlocker_WhenAFieldIsMissing_ShouldNameIt()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CloneFormRules.Blocker("compta2-clone", null, 118, true), Is.Null);
                Assert.That(CloneFormRules.Blocker("", null, 118, true), Is.EqualTo("Nom à saisir"));
                Assert.That(CloneFormRules.Blocker("compta2-clone", null, 99, true), Is.EqualTo("N° : de 100 à 999999999"));
                // A number that is too big also states the bounds, no more "100 minimum".
                Assert.That(CloneFormRules.Blocker("compta2-clone", null, int.MaxValue, true), Is.EqualTo("N° : de 100 à 999999999"));
                Assert.That(CloneFormRules.Blocker("compta2-clone", null, null, true), Is.EqualTo("N° à saisir"));
                Assert.That(CloneFormRules.Blocker("compta2-clone", null, 118, true, [104, 118]), Does.Contain("118"));
                Assert.That(CloneFormRules.Blocker("compta 2", "Nom : lettres, chiffres et tirets (63 au plus).", 118, true), Does.StartWith("Nom :"), "la vraie raison");
                Assert.That(CloneFormRules.Blocker("compta2-clone", null, 118, false), Is.EqualTo("Nœud à choisir"));
            });
        }

        void UpAndDown_WhenStepIsOne_ShouldMoveByOne()
        {
            Assert.Multiple(() =>
            {
                Assert.That(StepperRules.Up(4, 1, 1, 512), Is.EqualTo(5));
                Assert.That(StepperRules.Down(4, 1, 1, 512), Is.EqualTo(3));
                Assert.That(StepperRules.Down(1, 1, 1, 512), Is.EqualTo(1));
                Assert.That(StepperRules.Up(3, 0, 1, 512), Is.EqualTo(4), "pas nul : 1");
            });
        }

        void Up_WhenStepIsFive_ShouldGoToTheNextMultipleWithinBounds(int? value, int expected) =>
            Assert.That(StepperRules.Up(value, 5, 8, 4096), Is.EqualTo(expected));

        void Down_WhenStepIsFive_ShouldGoToThePreviousMultipleWithinBounds(int? value, int expected) =>
            Assert.That(StepperRules.Down(value, 5, 8, 4096), Is.EqualTo(expected));

        void Scope_WhenPartsAreMissing_ShouldNeverShowEmptyParentheses(string name, int? vmId, string? node, string expected) =>
            Assert.That(NewVmFormRules.Scope(name, vmId, node), Is.EqualTo(expected));

        void Scope_WhenAContainerHasNoName_ShouldNameItsKind() =>
            Assert.That(NewVmFormRules.Scope(" ", 140003, "pve2", "LXC"), Does.Contain("LXC").And.Contain("140003"));
    }
}
