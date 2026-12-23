using System.Net;
using System.Net.Sockets;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Data;
using Wilco.Api.Integrations;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integrations;

/// <summary>SMTP client against the mailbox of the fake services, started on a free loopback port.</summary>
[TestFixture]
public sealed class SmtpMailSenderTests
{
    private readonly SmtpMailSender _Sender = new(TimeProvider.System, NullLogger<SmtpMailSender>.Instance);

    private static OutgoingMail Mail(string subject = "Rappel : expiration de « vm-build »") => new()
    {
        To = ["julie@example.com"], Subject = subject, Text = "Votre environnement expire dans 3 jours.", Html = "<p>Votre environnement expire dans 3 jours.</p>"
    };

    private static IntegrationSettings Smtp(int port, string user = "", string? password = null, SmtpSecurity security = SmtpSecurity.None) => new()
    {
        Type = IntegrationType.Smtp,
        Enabled = true,
        Url = "127.0.0.1",
        Port = port,
        Username = user,
        Secret = password,
        Options = new IntegrationOptions { FromAddress = "wilco@example.com", FromName = "wilco", Security = security }
    };

    private static async Task<(FakeSmtpServer Server, FakeServicesState State)> StartAsync(string? user = null, string? password = null)
    {
        var state = new FakeServicesState();
        var server = new FakeSmtpServer(new FakeServicesOptions { SmtpPort = 0, SmtpBindAddress = "127.0.0.1", SmtpUser = user, SmtpPassword = password }, state,
            NullLogger<FakeSmtpServer>.Instance);
        await server.StartAsync(CancellationToken.None);
        return (server, state);
    }

    private static async Task StopAsync(FakeSmtpServer server)
    {
        await server.StopAsync(CancellationToken.None);
        server.Dispose();
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("SendAsync_WhenRelayWithoutAuthentication_ShouldDeliverTheDecodedMessage", SendAsync_WhenRelayWithoutAuthentication_ShouldDeliverTheDecodedMessage),
            ("SendAsync_WhenPasswordRefused_ShouldThrowAReadableErrorWithoutTheSecret", SendAsync_WhenPasswordRefused_ShouldThrowAReadableErrorWithoutTheSecret),
            ("SendAsync_WhenStartTlsAskedButNotOffered_ShouldRefuseToSendInClear", SendAsync_WhenStartTlsAskedButNotOffered_ShouldRefuseToSendInClear),
            ("SendAsync_WhenServerRequiresAccount_ShouldAuthenticate", SendAsync_WhenServerRequiresAccount_ShouldAuthenticate),
            ("SendAsync_WhenNothingListens_ShouldThrowUnreachable", SendAsync_WhenNothingListens_ShouldThrowUnreachable),
            ("SendAsync_WhenARecipientCarriesALineBreak_ShouldRefuseBeforeConnecting", SendAsync_WhenARecipientCarriesALineBreak_ShouldRefuseBeforeConnecting),
            ("""SenderName_WhenAppRenamed_ShouldFollowItUnlessSet (null, "wilco")""", () => { SenderName_WhenAppRenamed_ShouldFollowItUnlessSet(null, "wilco"); return Task.CompletedTask; }),
            ("""SenderName_WhenAppRenamed_ShouldFollowItUnlessSet ("", "wilco")""", () => { SenderName_WhenAppRenamed_ShouldFollowItUnlessSet("", "wilco"); return Task.CompletedTask; }),
            ("""SenderName_WhenAppRenamed_ShouldFollowItUnlessSet ("wilco", "wilco")""", () => { SenderName_WhenAppRenamed_ShouldFollowItUnlessSet("wilco", "wilco"); return Task.CompletedTask; }),
            ("""SenderName_WhenAppRenamed_ShouldFollowItUnlessSet ("Service IT", "Service IT")""", () => { SenderName_WhenAppRenamed_ShouldFollowItUnlessSet("Service IT", "Service IT"); return Task.CompletedTask; }));

        async Task SendAsync_WhenRelayWithoutAuthentication_ShouldDeliverTheDecodedMessage()
        {
            var (server, state) = await StartAsync();
            try
            {
                await _Sender.SendAsync(Smtp(server.Port), Mail(), CancellationToken.None);

                var mail = state.Mails.Single();
                Assert.Multiple(() =>
                {
                    Assert.That(mail.From, Is.EqualTo("wilco@example.com"));
                    Assert.That(mail.To, Is.EqualTo(new[] { "julie@example.com" }));
                    Assert.That(mail.Subject, Is.EqualTo("Rappel : expiration de « vm-build »"));
                    Assert.That(mail.Text, Is.EqualTo("Votre environnement expire dans 3 jours."));
                });
            }
            finally
            {
                await StopAsync(server);
            }
        }

        async Task SendAsync_WhenPasswordRefused_ShouldThrowAReadableErrorWithoutTheSecret()
        {
            var (server, state) = await StartAsync("wilco", "bon-mot-de-passe");
            try
            {
                var error = await Assert.ThrowsAsync<IntegrationException>(() => _Sender.SendAsync(Smtp(server.Port, "wilco", "mauvais-secret"), Mail(), CancellationToken.None));

                Assert.Multiple(() =>
                {
                    Assert.That(error!.Message, Does.Contain("refusé l'identifiant"));
                    Assert.That(error.Message + error.TechnicalDetails, Does.Not.Contain("mauvais-secret"));
                    Assert.That(state.Mails, Is.Empty);
                });
            }
            finally
            {
                await StopAsync(server);
            }
        }

        async Task SendAsync_WhenStartTlsAskedButNotOffered_ShouldRefuseToSendInClear()
        {
            var (server, state) = await StartAsync();
            try
            {
                var error = await Assert.ThrowsAsync<IntegrationException>(() =>
                    _Sender.SendAsync(Smtp(server.Port, security: SmtpSecurity.StartTls), Mail(), CancellationToken.None));

                Assert.Multiple(() =>
                {
                    Assert.That(error!.Message, Does.Contain("STARTTLS"));
                    Assert.That(state.Mails, Is.Empty);
                });
            }
            finally
            {
                await StopAsync(server);
            }
        }

        async Task SendAsync_WhenServerRequiresAccount_ShouldAuthenticate()
        {
            var (server, state) = await StartAsync("wilco", "mot de passe à espaces");
            try
            {
                await _Sender.SendAsync(Smtp(server.Port, "wilco", "mot de passe à espaces"), Mail(), CancellationToken.None);

                Assert.That(state.Mails, Has.Count.EqualTo(1));
            }
            finally
            {
                await StopAsync(server);
            }
        }

        async Task SendAsync_WhenARecipientCarriesALineBreak_ShouldRefuseBeforeConnecting()
        {
            var (server, state) = await StartAsync();
            try
            {
                var mail = Mail() with { To = ["julie@example.com\r\nRCPT TO:<autre@example.com>"] };

                var error = await Assert.ThrowsAsync<IntegrationException>(() => _Sender.SendAsync(Smtp(server.Port), mail, CancellationToken.None));

                Assert.Multiple(() =>
                {
                    Assert.That(error!.Message, Is.EqualTo(Messages.Validation_Integration_Email));
                    Assert.That(state.Mails, Is.Empty, "aucune commande envoyée");
                    Assert.That(SmtpProtocol.IsSafeAddress("julie@example.com"), Is.True);
                    Assert.That(SmtpProtocol.IsSafeAddress("julie@example.com\n"), Is.False);
                    Assert.That(SmtpProtocol.IsSafeAddress("a@b.example> SIZE=1"), Is.False);
                });
            }
            finally
            {
                await StopAsync(server);
            }
        }

        async Task SendAsync_WhenNothingListens_ShouldThrowUnreachable()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();

            var error = await Assert.ThrowsAsync<IntegrationException>(() => _Sender.SendAsync(Smtp(port), Mail(), CancellationToken.None));

            Assert.That(error!.Message, Does.Contain("injoignable"));
        }

        void SenderName_WhenAppRenamed_ShouldFollowItUnlessSet(string? configured, string expected)
        {
            // Renamed "wilco", the application still wrote From: "wilco".
            using var _ = AppIdentity.Use("wilco");
            Assert.That(SmtpMailSender.SenderName(configured), Is.EqualTo(expected));
        }
    }
}
