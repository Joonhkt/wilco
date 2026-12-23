using System.Net;
using System.Net.Sockets;
using System.Text;
using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Data;
using Wilco.Api.Integrations;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Texts written by the server: read in English, no French fragment in the sentence.</summary>
public sealed partial class EnglishCoverageTests
{
    private static readonly string[] _FrenchFragments = ["l'expéditeur", "le destinataire", "la connexion", "le message", "la conversation", "données inattendues"];

    /// <summary>Minimal SMTP server: greeting, EHLO, MAIL accepted, RCPT refused (550); <paramref name="greeting" /> replaces the greeting.</summary>
    private static async Task<string> SmtpFailureInEnglishAsync(string greeting, string rcptReply)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            async Task Say(string line) => await stream.WriteAsync(Encoding.ASCII.GetBytes(line + "\r\n"));
            await Say(greeting);
            using var reader = new StreamReader(stream, Encoding.ASCII);
            while (await reader.ReadLineAsync() is { } command)
            {
                if (command.StartsWith("RCPT", StringComparison.Ordinal))
                    await Say(rcptReply);
                else if (command.StartsWith("QUIT", StringComparison.Ordinal))
                    await Say("221 bye");
                else
                    await Say("250 ok");
            }
        });
        var smtp = new IntegrationSettings
        {
            Type = IntegrationType.Smtp, Enabled = true, Url = "127.0.0.1", Port = port,
            Options = new IntegrationOptions { FromAddress = "wilco@example.com", FromName = "wilco", Security = SmtpSecurity.None }
        };
        var mail = new OutgoingMail { To = ["julie@example.com"], Subject = "Subject", Text = "Body", Html = "<p>Body</p>" };
        using var english = new CultureScope("en-GB");
        var failure = await Assert.ThrowsAsync<IntegrationException>(() => new SmtpMailSender(TimeProvider.System, NullLogger<SmtpMailSender>.Instance).SendAsync(smtp, mail, CancellationToken.None));
        listener.Stop();
        await Task.WhenAny(server, Task.Delay(1000));
        return failure!.Message;
    }

    [Test]
    public async Task ServerMessages_ShouldBeEnglishInEnglish_SmtpRecipientAndConnection()
    {
        var recipient = await SmtpFailureInEnglishAsync("220 ready", "550 no such user");
        var greeting = await SmtpFailureInEnglishAsync("554 no service", "250 ok");

        Assert.Multiple(() =>
        {
            Assert.That(recipient, Does.Contain("julie@example.com").And.Contain("550"));
            Assert.That(_FrenchFragments.Where(f => recipient.Contains(f, StringComparison.OrdinalIgnoreCase)), Is.Empty, recipient);
            Assert.That(_FrenchFragments.Where(f => greeting.Contains(f, StringComparison.OrdinalIgnoreCase)), Is.Empty, greeting);
        });
    }

    [Test]
    public void ServerMessages_ShouldBeEnglishInEnglish_RightsConfirmationMail()
    {
        var row = new AdminRevocationRow
        {
            Id = "r1", Gesture = AdminGesture.RoleGrant, PrincipalType = PrincipalType.User, PrincipalId = "u1", PrincipalName = "Alex", Profile = "AdminInfra",
            RequestedById = "u2", RequestedByName = "Sam", GainerNames = "Alex", ExpiresAt = new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero), FromBreakGlass = true
        };
        // The summary of the action built by the person asking, in French; the email is read in each recipient's language.
        var dto = new AdminRevocationDto { Gesture = row.Gesture, Summary = "Donner Admin infra à Alex", GainerNames = "Alex", RoleName = "Admin infra", PrincipalName = "Alex" };

        NotificationText text;
        using (new CultureScope("en-GB"))
            text = RightsService.ConfirmationMail(row, dto, "sam@example.org");

        Assert.Multiple(() =>
        {
            Assert.That(text.Body, Does.Contain("give Admin infra to Alex"), "résumé du geste dans la langue du destinataire");
            Assert.That(text.Body, Does.Not.Contain("Donner").And.Not.Contain("depuis une session de secours"));
            Assert.That(text.Body, Does.Contain("emergency session"));
        });
    }

    [Test]
    public void ServerMessages_ShouldBeEnglishInEnglish_DomainControllerSquare()
    {
        GuestServiceDto[] services = [.. new[] { 88, 389, 3268, 9389 }.Select(p => new GuestServiceDto { Port = p })];

        using var english = new CultureScope("en-GB");
        var summary = ServiceCategories.Summary(ServiceCategory.DomainController, services);

        Assert.That(summary, Does.Contain("global catalog").And.Contain("AD web services").And.Not.Contain("catalogue").And.Not.Contain("services web"));
    }

    [Test]
    public void ServerMessages_ShouldBeEnglishInEnglish_TrashRestoredNames()
    {
        using var english = new CultureScope("en-GB");

        Assert.Multiple(() =>
        {
            Assert.That(TrashRules.RestoredLabel("Blue night", ["Blue night"], 64), Is.EqualTo("Blue night (restored)"));
            Assert.That(TrashRules.RestoredLabel("Blue night", ["Blue night", "Blue night (restored)"], 64), Is.EqualTo("Blue night (restored 2)"));
            Assert.That(TrashRules.RestoredSlug("noc", ["noc"], 40), Is.EqualTo("noc-restored"));
        });
    }
}
