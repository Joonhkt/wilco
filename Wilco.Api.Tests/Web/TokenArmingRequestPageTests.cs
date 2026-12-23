extern alias WilcoWeb;

using System.Reflection;
using Entities.Models;
using WilcoWeb::Wilco.Pages.Arming;

namespace Wilco.Api.Tests.Web;

/// <summary>Page of a key arming request: "this action only" in the singular for a single action, with or without a VM.</summary>
[TestFixture]
public sealed class TokenArmingRequestPageTests
{
    [TestCase(1, 0, "ce geste seulement")]
    [TestCase(1, 1, "ce geste seulement")]
    [TestCase(1, 2, "ces gestes seulement")]
    [TestCase(2, 0, "ces gestes seulement")]
    [TestCase(2, 1, "ces gestes seulement")]
    public void OneGestureNoVm_ShouldUseSingular(int gestures, int objects, string expected)
    {
        var request = new TokenArmingRequestDto
        {
            Gestures = [.. Enumerable.Range(0, gestures).Select(i => $"geste{i}")],
            Objects = [.. Enumerable.Range(0, objects).Select(i => new TokenArmingObjectDto(100 + i, $"vm{i}"))]
        };
        var scope = typeof(TokenArmingRequestPage).GetMethod("Scope", BindingFlags.NonPublic | BindingFlags.Static)!;

        Assert.That(scope.Invoke(null, [request]), Is.EqualTo(expected));
    }
}
