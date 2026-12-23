using System.Net;
using System.Net.Http.Json;
using System.Text;
using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Wilco.Api.Tests.Integration;

/// <summary>Readable refusal messages: scope label too long, unreadable JSON body (never the raw framework text).</summary>
[TestFixture]
public sealed class RightsApiMessagesIntegrationTests
{
    private ApiFactory _Factory = null!;
    private WebApplicationFactory<Program> _Api = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        _Api = _Factory.WithWebHostBuilder(_ => { });
        _Client = _Api.CreateClient();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Api.DisposeAsync();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Assignment_WhenTheScopeLabelIsTooLong_ShouldSayTheLabelIsTooLongWithTheMaximum()
    {
        var response = await _Client.PostAsJsonAsync("/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = "someone", Profile = Profiles.LectureInfra, ScopeType = ScopeType.All, ScopeLabel = new string('x', 3000)
        });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<object>>();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body!.Error!.Message, Does.Contain("libellé").And.Contain("200"));
            Assert.That(body.Error.Message, Does.Not.Contain("Choisissez"));
        });
    }

    [Test]
    public async Task Post_WhenTheJsonBodyIsInvalid_ShouldAnswerAShortFrenchMessageWithoutParserDetails()
    {
        var response = await _Client.PostAsync("/api/rights/assignments", new StringContent("not json", Encoding.UTF8, "application/json"));
        var raw = await response.Content.ReadAsStringAsync();
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<object>>();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body!.Success, Is.False);
            Assert.That(body.Error!.Code, Is.EqualTo(ApiErrorCodes.ValidationError));
            Assert.That(body.Error.ValidationErrors!.Values.SelectMany(v => v), Is.Not.Empty.And.All.Contain("JSON"));
            Assert.That(raw, Does.Not.Contain("invalid JSON literal").And.Not.Contain("LineNumber").And.Not.Contain("is required"));
        });
    }
}
