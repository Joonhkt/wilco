using System.Security.Authentication;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Reason for a transport failure (shown in the connection badge): a short French sentence, never the raw text of the
/// exception.</summary>
[TestFixture]
public sealed class TransportFailureReasonTests
{
    private const string Raw = "An error occurred while sending the request.";

    private static IEnumerable<TestCaseData> Failures()
    {
        yield return new TestCaseData(new HttpRequestException(HttpRequestError.NameResolutionError, Raw), "nom introuvable (DNS)").SetName("Dns");
        yield return new TestCaseData(new HttpRequestException(HttpRequestError.ConnectionError, Raw), "connexion impossible").SetName("Connexion");
        yield return new TestCaseData(new HttpRequestException(HttpRequestError.ResponseEnded, Raw), "connexion interrompue").SetName("Interrompue");
        yield return new TestCaseData(new HttpRequestException(HttpRequestError.SecureConnectionError, Raw, new AuthenticationException(Raw)), "certificat TLS refusé").SetName("Tls");
        yield return new TestCaseData(new IOException(Raw), "connexion interrompue").SetName("Autre");
    }

    [TestCaseSource(nameof(Failures))]
    public void From_WhenTransportFails_ShouldGiveTheKindInFrenchWithoutTheRawExceptionText(Exception exception, string expected)
    {
        var failure = TransportFailure.From("https://pve1.example:8006", exception, deadlineExpired: false);

        Assert.Multiple(() =>
        {
            Assert.That(failure.Reason, Is.EqualTo(expected));
            Assert.That(failure.Exception, Is.SameAs(exception), "le texte brut reste disponible pour les journaux");
        });
    }
}
