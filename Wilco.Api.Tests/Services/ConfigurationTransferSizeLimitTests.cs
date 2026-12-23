using Entities.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Controllers;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Configuration import: body size aligned with the "import-max" setting, not with Kestrel's 30 MB.</summary>
[TestFixture]
public sealed class ConfigurationTransferSizeLimitTests
{
    private sealed class BodySize : IHttpMaxRequestBodySizeFeature
    {
        public bool IsReadOnly { get; init; }
        public long? MaxRequestBodySize { get; set; } = 30_000_000;
    }

    private static (ResourceExecutingContext Context, BodySize Feature) Context(int megabytes, bool readOnly = false)
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(ConfigurationTransferSettings.ImportMaxMegabytes).Returns(megabytes);
        var http = new DefaultHttpContext { RequestServices = new ServiceCollection().AddSingleton(settings).BuildServiceProvider() };
        var feature = new BodySize { IsReadOnly = readOnly };
        http.Features.Set<IHttpMaxRequestBodySizeFeature>(feature);
        return (new ResourceExecutingContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), [], []), feature);
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("OnResourceExecuting_WhenImportMaxIs50Megabytes_ShouldAllowTheBase64BodyOfA50MegabyteFile", OnResourceExecuting_WhenImportMaxIs50Megabytes_ShouldAllowTheBase64BodyOfA50MegabyteFile),
            ("OnResourceExecuting_WhenTheBodyIsAlreadyBeingRead_ShouldLeaveTheLimit", OnResourceExecuting_WhenTheBodyIsAlreadyBeingRead_ShouldLeaveTheLimit));

        void OnResourceExecuting_WhenImportMaxIs50Megabytes_ShouldAllowTheBase64BodyOfA50MegabyteFile()
        {
            var (context, feature) = Context(50);

            new ImportSizeLimitAttribute().OnResourceExecuting(context);

            Assert.That(feature.MaxRequestBodySize, Is.GreaterThanOrEqualTo(50L * 1024 * 1024 * 4 / 3).And.GreaterThan(30_000_000));
        }

        void OnResourceExecuting_WhenTheBodyIsAlreadyBeingRead_ShouldLeaveTheLimit()
        {
            var (context, feature) = Context(50, readOnly: true);

            new ImportSizeLimitAttribute().OnResourceExecuting(context);

            Assert.That(feature.MaxRequestBodySize, Is.EqualTo(30_000_000));
        }
    }
}
