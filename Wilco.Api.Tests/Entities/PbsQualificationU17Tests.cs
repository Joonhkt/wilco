using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Wilco.Api.Middleware;

namespace Wilco.Api.Tests.Entities;

/// <summary>PBS and backups: duplicate of a task (race), length of the file search, allowed values of a mistyped enumeration.</summary>
[TestFixture]
public sealed class PbsQualificationU17Tests
{
    private sealed record Body(PrincipalType PrincipalType, BackupMode Mode);

    [Test]
    public void IsJobIdTaken_WhenProxmoxSaysTheJobAlreadyExists_ShouldBeTrue()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PbsConfigRules.IsJobIdTaken("Proxmox « qpbs1 » a répondu : job 'qp2' already exists."), Is.True);
            Assert.That(PbsConfigRules.IsJobIdTaken("Job 'qp2' ALREADY EXISTS"), Is.True);
            Assert.That(PbsConfigRules.IsJobIdTaken("permission check failed"), Is.False);
            Assert.That(PbsConfigRules.IsJobIdTaken(null), Is.False);
        });
    }

    [Test]
    public void BackupFileLimits_WhenTheMessageIsRead_ShouldGiveTheLimitInFrench()
    {
        Assert.That(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.BackupFiles_QueryTooLong, BackupFileLimits.MaxQueryLength),
            Is.EqualTo("Recherche : 200 caractères au plus."));
    }

    [Test]
    public void Describe_WhenAnEnumWithoutStringConverterIsUnknown_ShouldListTheNumbersTheApiAccepts()
    {
        var state = new ModelStateDictionary();
        state.AddModelError("$.principalType", "x");
        state.AddModelError("$.mode", "x");

        var errors = BindingErrorTexts.Describe(state, typeof(Body));

        Assert.Multiple(() =>
        {
            Assert.That(errors["principalType"][0], Does.Contain("0 (User)"), "énumération en nombre seulement : les noms seuls seraient refusés");
            Assert.That(errors["principalType"][0], Does.Not.Contain("permises : User"));
            Assert.That(errors["mode"][0], Does.Contain("Snapshot").And.Not.Contain("0 (Snapshot)"), "énumération à convertisseur texte : les noms");
        });
    }
}
