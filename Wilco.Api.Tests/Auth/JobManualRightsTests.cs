using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;

namespace Wilco.Api.Tests.Auth;

[TestFixture]
public sealed class JobManualRightsTests
{
    [Test]
    public void ResolveManual_WhenCompared_ShouldFollowTheSameRightsAsPass()
    {
        var manual = typeof(JobActionsController).GetMethod(nameof(JobActionsController.ResolveManualAsync))!;
        var pass = typeof(JobActionsController).GetMethod(nameof(JobActionsController.PassStepAsync))!;

        Assert.Multiple(() =>
        {
            Assert.That(manual.GetCustomAttribute<AuthorizeAttribute>()!.Roles, Is.EqualTo(pass.GetCustomAttribute<AuthorizeAttribute>()!.Roles));
            Assert.That(manual.GetCustomAttribute<FunctionAttribute>()!.Or, Is.EqualTo(pass.GetCustomAttribute<FunctionAttribute>()!.Or));
            Assert.That(manual.GetCustomAttribute<FunctionAttribute>()!.Function, Is.EqualTo(pass.GetCustomAttribute<FunctionAttribute>()!.Function));
        });
    }
}
