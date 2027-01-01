using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.LinkedModules;
using Wilco.Api.Services;
using Wilco.Api.Tests.LinkedModules;
using Wilco.Contrats.Modules;

namespace Wilco.Api.Tests.Integration;

/// <summary>A change of a page made by a module: shown and signed when it has to be, then sent once.</summary>
public sealed partial class LinkedModulesIntegrationTests
{
    private ModuleOrders Orders => _Api.Services.GetRequiredService<ModuleOrders>();

    [Test]
    public async Task Send_WhenAPasskeyIsAsked_ShouldGiveItsStepsThenLeaveOnceWithTheProofOfThePage()
    {
        var (_, far, session) = await LinkedAsync(Protection.Production, ProofBy.Passkey);

        var toSign = await ToSignAsync(far, session, Request("record.delete", "www"), 1);
        Assert.That(toSign.Steps, Is.EqualTo(new[] { "one step", "another" }));

        Proven(toSign);
        var sent = Orders.SendAsync(_Person, Request("record.delete", "www"), CancellationToken.None);
        var order = await far.OrderAsync(2);
        Answer(session, order);
        Assert.That(await sent, Is.TypeOf<Answer.Done>());
        Assert.That((order.DryRun, order.Proof is Proof.Signed), Is.EqualTo((false, true)));

        // The same request a second time: a signature serves once.
        Assert.That(await CodeOfAsync(Orders.SendAsync(_Person, Request("record.delete", "www"), CancellationToken.None)), Is.EqualTo(ApiErrorCodes.Forbidden));
        Assert.That(far.Received, Is.EqualTo(2));
    }

    [Test]
    public async Task Send_WhenTheProofIsForAnotherOrder_ShouldSendNothing()
    {
        var (_, far, session) = await LinkedAsync(Protection.Production, ProofBy.Passkey);
        Proven(await ToSignAsync(far, session, Request("record.delete", "www"), 1));

        var refused = await Assert.ThrowsAsync<ApiException>(() => Orders.SendAsync(_Person, Request("record.delete", "ftp"), CancellationToken.None));

        Assert.That((refused!.StatusCode, refused.Message, far.Received), Is.EqualTo((403, Messages.Error_Module_Signature, 1)));
    }

    // What a key or a schedule brings along is not looked at, and nobody is there to sign: no steps, no challenge.
    [Test]
    public async Task Send_WhenNobodyIsAtTheScreen_ShouldIgnoreTheProofAndAskNothing()
    {
        var (_, far, session) = await LinkedAsync(Protection.Production, ProofBy.Passkey);
        Proven(await ToSignAsync(far, session, Request("record.delete", "www"), 1));

        foreach (var nobody in new[] { _Key, _Scheduled, AppUser.System })
        {
            var refused = await Assert.ThrowsAsync<ApiException>(() => Orders.SendAsync(nobody, Request("record.delete", "www"), CancellationToken.None));
            Assert.That((refused!.Code, refused.Context, ModuleOrders.IsToSign(refused)), Is.EqualTo((ApiErrorCodes.PasskeySignatureRequired, (string?)null, false)));
        }

        Assert.That(far.Received, Is.EqualTo(1));
    }

    [TestCase("not json")]
    [TestCase("null")]
    [TestCase("[]")]
    public async Task Send_WhenTheProofCannotBeRead_ShouldAskForItAgain(string header)
    {
        var (_, far, session) = await LinkedAsync(Protection.Production, ProofBy.Passkey);
        Proven(header);

        await ToSignAsync(far, session, Request("record.delete", "www"), 1);
    }

    [Test]
    public async Task Send_WhenItIsRefusedForAnythingElse_ShouldNotAskForASignature()
    {
        var (_, far, _) = await LinkedAsync(Protection.Production, product: "pbs");
        await ServersAsync("backup-production");

        var refused = await Assert.ThrowsAsync<ApiException>(() => Orders.SendAsync(_Person, Request("record.add", "www"), CancellationToken.None));

        Assert.That((refused!.Code, ModuleOrders.IsToSign(refused), far.Received), Is.EqualTo((ApiErrorCodes.DatacenterLocked, false, 0)));
    }

    // The module compares them with its own when it deletes: changed since the preview, it refuses.
    [Test]
    public async Task Send_WhenTheFunctionDeletesByRules_ShouldRepeatTheRulesOfItsPreviewInTheOrder()
    {
        var (_, far, session) = await PruningAsync(ProofBy.Core, Protection.Test);
        var sent = Orders.SendAsync(_Person, ModuleOrders.Of("dns-1", "group.prune", new { record = "vm/101", rules = (string?)null }), CancellationToken.None);

        var preview = await far.OrderAsync();
        Assert.That((preview.DryRun, preview.Arguments.Keys), Is.EqualTo((true, new[] { "record" })));
        Answer(session, preview, """["rules: keep-last=3","remove one snapshot"]""");
        var order = await far.OrderAsync(2);
        Answer(session, order);

        Assert.That(await sent, Is.TypeOf<Answer.Done>());
        Assert.That((order.DryRun, order.Arguments["record"].GetString(), order.Arguments["rules"].GetString()), Is.EqualTo((false, "vm/101", "keep-last=3")));
    }

    [Test]
    public async Task Send_WhenWhatDeletesByRulesIsSigned_ShouldSignTheseRulesAndRefuseOthers()
    {
        var (_, far, session) = await PruningAsync(ProofBy.Passkey, Protection.Production);
        var request = ModuleOrders.Of("dns-1", "group.prune", new { record = "vm/101" });

        async Task<Task<Answer>> SentAsync(int count, string rules)
        {
            var sent = Orders.SendAsync(_Person, request, CancellationToken.None);
            Answer(session, await far.OrderAsync(count), JsonSerializer.Serialize(new[] { "rules: " + rules }));
            return sent;
        }

        var refused = await Assert.ThrowsAsync<ApiException>(async () => await await SentAsync(1, "keep-last=3"));
        Proven(JsonSerializer.Deserialize<ModuleToSignDto>(refused!.Context!)!);
        Assert.That(await CodeOfAsync(await SentAsync(2, "keep-last=1")), Is.EqualTo(ApiErrorCodes.Forbidden), "changed since they were signed");
        Assert.That(far.Received, Is.EqualTo(2), "one preview each time");

        refused = await Assert.ThrowsAsync<ApiException>(async () =>
        {
            Proven("");
            await await SentAsync(3, "keep-last=1");
        });
        Proven(JsonSerializer.Deserialize<ModuleToSignDto>(refused!.Context!)!);
        var signed = await SentAsync(4, "keep-last=1");
        var order = await far.OrderAsync(5);
        Answer(session, order);
        Assert.That(await signed, Is.TypeOf<Answer.Done>());
        Assert.That((order.Proof is Proof.Signed, order.Arguments["rules"].GetString()), Is.EqualTo((true, "keep-last=1")));
    }

    // A long job of this key stops at its next order, but what it has to close or give back still leaves.
    [Test]
    public async Task Order_WhenItsKeyIsRevoked_ShouldNotLeaveUnlessItClosesTheJob()
    {
        var (_, far, session) = await LinkedAsync(Protection.Test);
        async Task SentAsync(int count)
        {
            var sent = Modules.CallAsync(_Key, Request("record.add", "www"), CancellationToken.None);
            Answer(session, await far.OrderAsync(count));
            await sent;
        }

        await SentAsync(1);
        await SaveKeyAsync(DateTimeOffset.UtcNow);

        var refused = await Assert.ThrowsAsync<ApiException>(() => Modules.CallAsync(_Key, Request("record.add", "www"), CancellationToken.None));
        Assert.That((refused!.Code, refused.Message), Is.EqualTo((ApiErrorCodes.Forbidden, Messages.Error_ApiToken_Revoked)));
        Assert.That(far.Received, Is.EqualTo(1));

        OperationScope.Closing = true;
        await SentAsync(2);
    }

    [Test]
    public async Task Order_WhenTheAuditCannotBeWritten_ShouldNotLeave()
    {
        var (_, far, session) = await LinkedAsync(Protection.Test);
        // As the owner of the base: wilco itself may not touch this table.
        async Task RenameAsync(string from, string to)
        {
            await using var connection = new NpgsqlConnection(_Api.ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"ALTER TABLE {from} RENAME TO {to}", connection);
            await command.ExecuteNonQueryAsync();
        }

        await RenameAsync("audit_log", "audit_log_away");
        try
        {
            Assert.That(await CodeOfAsync(Modules.CallAsync(_Person, Request("record.add", "www"), CancellationToken.None)), Is.EqualTo(ApiErrorCodes.AuditUnavailable));
            Assert.That(far.Received, Is.Zero);
        }
        finally
        {
            await RenameAsync("audit_log_away", "audit_log");
        }

        var sent = Modules.CallAsync(_Person, Request("record.add", "www"), CancellationToken.None);
        Answer(session, await far.OrderAsync(1));
        Assert.That(await sent, Is.TypeOf<Answer.Done>());
    }

    // --- Steps ---

    /// <summary>The key of <see cref="_Key" />, live or revoked.</summary>
    private async Task SaveKeyAsync(DateTimeOffset? revokedAt)
    {
        await using var db = await _Api.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        await db.ApiTokens.Where(t => t.Id == _Key.TokenId).ExecuteDeleteAsync();
        db.ApiTokens.Add(new ApiTokenRow
        {
            Id = _Key.TokenId!.Value, OwnerId = _Tester, OwnerLogin = _Tester, Name = "key", Hash = Guid.NewGuid().ToString("N"), Hint = "key",
            CreatedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddDays(1), RevokedAt = revokedAt
        });
        await db.SaveChangesAsync();
    }

    /// <summary>What is given to the page after this request, that the module only rehearsed.</summary>
    private async Task<ModuleToSignDto> ToSignAsync(ModuleHouse.Far far, ModuleSession session, ModuleCallRequest request, int count)
    {
        var sent = Orders.SendAsync(_Person, request, CancellationToken.None);
        var rehearsal = await far.OrderAsync(count);
        Assert.That((rehearsal.DryRun, rehearsal.Proof), Is.EqualTo((true, (Proof?)null)));
        Answer(session, rehearsal, """["one step","another"]""");
        var refused = await Assert.ThrowsAsync<ApiException>(() => sent);
        Assert.That((refused!.StatusCode, refused.Code, ModuleOrders.IsToSign(refused)), Is.EqualTo((403, ApiErrorCodes.PasskeySignatureRequired, true)));
        return JsonSerializer.Deserialize<ModuleToSignDto>(refused.Context!)!;
    }

    /// <summary>The page sends its request again, signed.</summary>
    private void Proven(ModuleToSignDto toSign) =>
        Proven(JsonSerializer.Serialize(new ModuleProofDto { ChallengeId = toSign.Challenge.ChallengeId, Response = Simulated(toSign.Challenge.Options) }));

    private void Proven(string header)
    {
        var request = new DefaultHttpContext();
        request.Request.Headers[ApiHeaders.ModuleProof] = header;
        _Api.Services.GetRequiredService<IHttpContextAccessor>().HttpContext = request;
    }

    private async Task<(string Id, ModuleHouse.Far Far, ModuleSession Session)> PruningAsync(ProofBy proof, Protection protection)
    {
        var (id, _, _) = await LinkedAsync(protection, proof);
        var declared = DeclarationOf(protection, false, "dns-example");
        declared = declared with
        {
            Functions = [.. declared.Functions, ModuleHouse.Function("group.prune", Kind.Danger) with { Parameters = [new Parameter("record", new Accepts.Text(20)), new Parameter("rules", new Accepts.Text(200), Optional: true)] }]
        };
        var far = new ModuleHouse.Far();
        var session = await Links.Hub.OpenedAsync(id, declared, far, CancellationToken.None);
        Links.Hub.ToldHealth(session, new AllHealth(new Dictionary<string, Health>(), proof));
        await Links.Hub.ChangeAsync(registry => registry.Accept(id, ModuleHouse.AllOf(declared)), CancellationToken.None);
        return (id, far, session);
    }
}
