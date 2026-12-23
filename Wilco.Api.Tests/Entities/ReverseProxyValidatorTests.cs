using Entities.Models;
using Entities.Resources;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>Proxy of the Reverse proxy page: input, and password that never goes to another address or another account.</summary>
[TestFixture]
public sealed class ReverseProxyValidatorTests
{
    private static readonly ReverseProxyRequest _Traefik = new() { Name = "Traefik", Kind = ReverseProxyKind.Traefik, Address = "http://192.0.2.10:8080" };

    private static readonly ReverseProxyRequest _HaProxy = new()
    {
        Name = "HAProxy", Kind = ReverseProxyKind.HaProxy, Address = "172.21.0.201", Username = "wilco-ro", ConfigPath = "/etc/haproxy/haproxy.cfg"
    };

    private static readonly ReverseProxyDto _Saved = new()
    {
        Id = "p1", Name = "Traefik", Kind = ReverseProxyKind.Traefik, Address = "http://192.0.2.10:8080", Username = "admin", HasSecret = true
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Validate_WhenSomethingIsMissingOrWrong_ShouldSayWhat", Validate_WhenSomethingIsMissingOrWrong_ShouldSayWhat),
            ("Validate_WhenTheAddressIsLoopbackOrMetadata_ShouldRefuse", Validate_WhenTheAddressIsLoopbackOrMetadata_ShouldRefuse),
            ("Validate_WhenTheTraefikAddressCarriesAQueryOrAPassword_ShouldRefuse", Validate_WhenTheTraefikAddressCarriesAQueryOrAPassword_ShouldRefuse),
            ("Validate_WhenThePasswordIsKept_ShouldOnlyAllowTheSameAddressAndAccount", Validate_WhenThePasswordIsKept_ShouldOnlyAllowTheSameAddressAndAccount),
            ("Validate_WhenTheRequestIsComplete_ShouldAccept", Validate_WhenTheRequestIsComplete_ShouldAccept));

        void Validate_WhenSomethingIsMissingOrWrong_ShouldSayWhat()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ReverseProxyValidator.Validate(_Traefik with { Name = " " }, null), Is.EqualTo(Messages.Validation_Proxy_Name));
                Assert.That(ReverseProxyValidator.Validate(_Traefik with { Address = "" }, null), Is.EqualTo(Messages.Validation_Proxy_Address));
                Assert.That(ReverseProxyValidator.Validate(_Traefik with { Address = "192.0.2.10:8080" }, null), Is.EqualTo(Messages.Validation_Proxy_Url));
                Assert.That(ReverseProxyValidator.Validate(_Traefik with { Username = "admin" }, null), Is.EqualTo(Messages.Validation_Proxy_Password));
                Assert.That(ReverseProxyValidator.Validate(_Traefik with { Kind = (ReverseProxyKind)9 }, null), Is.EqualTo(Messages.Validation_Proxy_Kind));
                Assert.That(ReverseProxyValidator.Validate(_HaProxy with { Address = "ssh://172.21.0.201" }, null), Is.EqualTo(Messages.Validation_Proxy_Host));
                Assert.That(ReverseProxyValidator.Validate(_HaProxy with { Username = null }, null), Is.EqualTo(Messages.Validation_Proxy_SshUser));
                Assert.That(ReverseProxyValidator.Validate(_HaProxy with { Username = "root;id" }, null), Is.EqualTo(Messages.Validation_Proxy_SshUser));
                Assert.That(ReverseProxyValidator.Validate(_HaProxy with { Port = 70000 }, null), Is.EqualTo(Messages.Validation_Proxy_Port));
                Assert.That(ReverseProxyValidator.Validate(_HaProxy with { ConfigPath = "haproxy.cfg" }, null), Is.EqualTo(Messages.Validation_Proxy_ConfigPath));
                Assert.That(ReverseProxyValidator.Validate(_HaProxy with { ConfigPath = "/etc/haproxy/x.cfg; rm -rf /" }, null), Is.EqualTo(Messages.Validation_Proxy_ConfigPath),
                    "le chemin finit dans la commande cat : rien d'autre qu'un chemin");
                Assert.That(ReverseProxyValidator.Validate(_HaProxy with { ConfigPath = "/etc/../etc/shadow" }, null), Is.EqualTo(Messages.Validation_Proxy_ConfigPath));
                // RPCA P1 break: a system file outside /etc/haproxy/ (root would grant the account the read right on it).
                foreach (var secret in new[] { "/etc/shadow", "/root/.ssh/id_ed25519", "/etc/sudoers", "/etc/haproxy/haproxy.conf", "/etc/haproxy//x.cfg" })
                    Assert.That(ReverseProxyValidator.Validate(_HaProxy with { ConfigPath = secret }, null), Is.EqualTo(Messages.Validation_Proxy_ConfigPath), secret);
                Assert.That(ReverseProxyValidator.Validate(_HaProxy with { ConfigPath = "/etc/haproxy/conf.d/site.cfg" }, null), Is.Null, "sous-dossier de /etc/haproxy/");
            });
        }

        void Validate_WhenTheAddressIsLoopbackOrMetadata_ShouldRefuse()
        {
            // The API reads the saved address: neither its own loopback, nor link-local, nor a metadata service (like a webhook).
            string[] traefik = ["http://localhost:8080", "http://127.0.0.1:8080", "http://[::1]:8080", "http://169.254.169.254", "http://metadata.google.internal", "http://LOCALHOST.:8080"];
            string[] haProxy = ["localhost", "127.0.0.1", "::1", "169.254.169.254", "0.0.0.0"];
            Assert.Multiple(() =>
            {
                foreach (var address in traefik)
                    Assert.That(ReverseProxyValidator.Validate(_Traefik with { Address = address }, null), Is.EqualTo(Messages.Validation_Webhook_Forbidden), address);
                foreach (var address in haProxy)
                    Assert.That(ReverseProxyValidator.Validate(_HaProxy with { Address = address }, null), Is.EqualTo(Messages.Validation_Webhook_Forbidden), address);
                Assert.That(ReverseProxyValidator.Validate(_Traefik with { Address = "http://192.168.1.10:8080" }, null), Is.Null, "une adresse privée reste permise");
            });
        }

        void Validate_WhenTheTraefikAddressCarriesAQueryOrAPassword_ShouldRefuse()
        {
            // The reading appends "/api/http/routers" to the address; the password has its own field, encrypted.
            string[] refused = ["http://192.0.2.10:8080/a?b=c", "http://192.0.2.10:8080/#x", "http://admin:secret@192.0.2.10:8080"];
            Assert.Multiple(() =>
            {
                foreach (var address in refused)
                    Assert.That(ReverseProxyValidator.Validate(_Traefik with { Address = address }, null), Is.EqualTo(Messages.Validation_Proxy_Url), address);
                Assert.That(ReverseProxyValidator.Validate(_Traefik with { Address = "http://192.0.2.10:8080/traefik/" }, null), Is.Null, "un chemin reste permis");
            });
        }

        void Validate_WhenThePasswordIsKept_ShouldOnlyAllowTheSameAddressAndAccount()
        {
            var same = _Traefik with { Username = "admin", Secret = null };
            Assert.Multiple(() =>
            {
                Assert.That(ReverseProxyValidator.Validate(same with { Name = "Traefik public" }, _Saved), Is.Null);
                Assert.That(ReverseProxyValidator.Validate(same with { Address = "http://ailleurs.example:8080" }, _Saved),
                    Is.EqualTo(Messages.Validation_Network_SecretNewDestination));
                Assert.That(ReverseProxyValidator.Validate(same with { Username = "autre" }, _Saved), Is.EqualTo(Messages.Validation_Network_SecretNewDestination));
            });
        }

        void Validate_WhenTheRequestIsComplete_ShouldAccept()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ReverseProxyValidator.Validate(_Traefik, null), Is.Null, "Traefik sans compte");
                Assert.That(ReverseProxyValidator.Validate(_Traefik with { Username = "admin", Secret = "x" }, null), Is.Null);
                Assert.That(ReverseProxyValidator.Validate(_HaProxy, null), Is.Null);
                Assert.That(ReverseProxyValidator.Validate(_HaProxy with { Port = 2222 }, null), Is.Null);
            });
        }
    }
}
