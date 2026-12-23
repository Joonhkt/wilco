using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>An SSH key is read like ssh-keygen does (type, blob, sizes); "AAAAIExemple" is not one.</summary>
[TestFixture]
public sealed class SshKeyParsingTests
{
    private const string Ed25519 = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIDl4195+Th6JfJb3l1FcgSJzwmZ7uqhifY5pIPb3wgjG moi@poste";
    private const string Rsa2048 = "ssh-rsa AAAAB3NzaC1yc2EAAAADAQABAAABAQCXtJUy+xx0D9vwi37uklIbLxHvReugEcsXTkzgwOV5NjNOo0HzNXEvHVa0oEGJhtfIkBbr1NGWJFLjcsgeUP3YkIypgGZaj1FtKN+tb4NUf9XsOE+iTXvJ2cnd5GIWevtLoZpteiR9grIOhh3vwgOu3Taf181uuuGFQne3KDLndLrXTMZbMFuOzfz7h1Hx1kExiLnAiYb9Lovdkb2sr9bQ58tt17uPapVTjGzdtypvxtCWnkU7b0Ql/Gsr63dTlnGS/74oaokTAGen0oS1GSb/adVUw6CYWrfuSJ0O++JkNjqNQEZH2XRxikCFZB5dj5zq+nETRYLgVAaen+WwXNp5 moi@poste";
    private const string Ecdsa256 = "ecdsa-sha2-nistp256 AAAAE2VjZHNhLXNoYTItbmlzdHAyNTYAAAAIbmlzdHAyNTYAAABBBF2oVyR4YsvD8Fs0daf17vdgEFrgksunQ0Av1Cqmtz5oUewv+97pBoFmJ/ds8FWeND6BLsOEIPbkFo9wabUN1+k=";
    private const string Ecdsa384 = "ecdsa-sha2-nistp384 AAAAE2VjZHNhLXNoYTItbmlzdHAzODQAAAAIbmlzdHAzODQAAABhBLAHdo3Eh+RNT5xe/0rYBkjOVJXw0PSw5SFZ67Chv8itWXpyNIQlU1nKAiu3Ir/s5aw5SgQDdEt76IXXVX/rCNveyYUMpF9phXdLoTOMUvWyeYIg5kuLudkrvl0l1Y2Bsw==";
    private const string Ecdsa521 = "ecdsa-sha2-nistp521 AAAAE2VjZHNhLXNoYTItbmlzdHA1MjEAAAAIbmlzdHA1MjEAAACFBAHbwZJa+iIyu87WdvHUMyyVMikEymxiTLbh1DPJWgcwqg8Xv6+q6E2qY2ykIyQkiNiHtJ2Io4AFAPcdBYxcNS73AQBLXABfrPJ4vCzG8AFECCIpr6oUcQjgtdRu6Vd1XsWgcHxt3dp6pMJI6gm48E/QMX+Ipi8wkrVaya3UpBXpZ8xQdw==";

    [Test]
    public void ParseKey_WhenRealKeysOfEachType_ShouldReadThem()
    {
        Assert.Multiple(() =>
        {
            foreach (var line in new[] { Ed25519, Rsa2048, Ecdsa256, Ecdsa384, Ecdsa521 })
                Assert.That(CloudInitRules.ParseKey(line), Is.Not.Null, line[..20]);
            Assert.That(CloudInitRules.ParseKey(Ed25519)!.Name, Is.EqualTo("moi@poste"));
            Assert.That(CloudInitRules.PersonalKeyRefusal(Rsa2048), Is.Null);
        });
    }

    [Test]
    public void ParseKey_WhenBase64IsValidButNotAKey_ShouldRefuseIt()
    {
        string[] refused =
        [
            "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIExemple moi@poste", "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIExample me@laptop",
            "ssh-rsa AAAA", "ssh-rsa AAAAB3NzaC1yc2EAAAADAQABAAABAQDother", "n importe quoi", "ssh-rsa AAAAC3NzaC1lZDI1NTE5AAAAIDl4195+Th6JfJb3l1FcgSJzwmZ7uqhifY5pIPb3wgjG", "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIDl4195+Th6JfJb3l1FcgSJzwmZ7uqhifY5pIPb3wgjGAA==",
            "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIDl4195+Th6JfJb3l1FcgSJzwmZ7uqhifY5pIPb3wgg=", "ecdsa-sha2-nistp384 AAAAE2VjZHNhLXNoYTItbmlzdHAyNTYAAAAIbmlzdHAyNTYAAABBBF2oVyR4YsvD8Fs0daf17vdgEFrgksunQ0Av1Cqmtz5oUewv+97pBoFmJ/ds8FWeND6BLsOEIPbkFo9wabUN1+k="
        ];
        Assert.Multiple(() =>
        {
            foreach (var line in refused)
                Assert.That(CloudInitRules.ParseKey(line), Is.Null, line);
        });
    }
}
