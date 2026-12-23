using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Proxmox;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Defects from the profiles round (pass 2).</summary>
[TestFixture]
public sealed class QualificationPf2Tests
{
    private const string AllPrivileges = """{"Sys.Audit":true,"Sys.Modify":true,"Datastore.Audit":true,"Datastore.Modify":true,"Datastore.Verify":true,"Remote.Audit":true}""";

    [Test]
    public async Task PbsAccessRead_WhenPermissionsSayGrantedButTheCertificateReadIsRefused_ShouldNotClaimCompleteRights()
    {
        var client = Client(new PbsHandler(certificate: HttpStatusCode.Forbidden));

        var access = await PbsAccessReader.ReadAsync(client, "wilco@pbs!app", ["backups"], 5, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(access.Checks.Single(c => c.Path == PbsPrivileges.CertificatesPath).Granted, Is.False, "refus réel du certificat");
            Assert.That(PbsSummary.MissingOptional(access), Is.EqualTo(new[] { PbsPrivileges.SysAudit }));
            Assert.That(access.Checks.Single(c => c is { Path: PbsPrivileges.StatusPath, Privilege: PbsPrivileges.SysAudit }).Granted, Is.True);
        });
    }

    [Test]
    public async Task PbsAccessRead_WhenTheRealReadsSucceed_ShouldKeepCompleteRights()
    {
        var access = await PbsAccessReader.ReadAsync(Client(new PbsHandler(certificate: HttpStatusCode.OK)), "wilco@pbs!app", ["backups"], 5, CancellationToken.None);

        Assert.That(PbsSummary.MissingOptional(access), Is.Empty);
    }

    [Test]
    public void InViewerLanguage_WhenTextWasStoredInFrench_ShouldRenderInEnglish()
    {
        static string[] Produced() =>
        [
            Messages.Sante_Fix_Backup_Gesture,
            string.Format(CultureInfo.CurrentCulture, Messages.ClientDeploy_Error_Denied, "lab"),
            string.Format(CultureInfo.CurrentCulture, Messages.Proxy_AccessDenied.Replace("{app}", "wilco", StringComparison.Ordinal), "HAProxy test", "wilco-ro"),
            string.Format(CultureInfo.CurrentCulture, Messages.Error_Connector_Timeout, "Guacamole", 10)
        ];
        var stored = LanguageScope.Render(Languages.French, Produced);
        var english = LanguageScope.Render(Languages.English, Produced);

        var shown = LanguageScope.Render(Languages.English, () => stored.Select(ResourceTexts.InViewerLanguage).ToArray());

        Assert.That(shown, Is.EqualTo(english));
    }

    [Test]
    public void TokenRights_WhenTheTokenLacksMappingModify_ShouldNotSayWilcoCanDoEverything()
    {
        var all = PveTokenRights.RolePrivileges.Where(p => p != NodeDeviceRules.ModifyPrivilege).ToHashSet(StringComparer.Ordinal);
        var rights = PveTokenRights.Evaluate(new PveTokenRights.Input("wilco@pve!app",
            new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal) { ["/"] = all }, null, null, ["pve1"], ["local"]), DateTimeOffset.UnixEpoch);

        Assert.Multiple(() =>
        {
            Assert.That(rights.Percent, Is.LessThan(100));
            Assert.That(rights.Functions.Single(f => f.Function == TokenFunction.Mappings).State, Is.EqualTo(TokenRightState.Missing));
        });
    }

    /// <summary>Privileges quoted in the code that are not those of the application's token (PBS, per-person identities, PVE 8).</summary>
    private static readonly string[] _NotTheAppToken =
    [
        TokenCommands.Pve8GuestAgentPrivilege, "VM.GuestAgent.Unrestricted", "Datastore.Read", PbsPrivileges.DatastoreModify, PbsPrivileges.DatastoreVerify
    ];

    [Test]
    public void TokenRightsCatalogue_ShouldCoverEveryProxmoxPrivilegeTheCodeUses()
    {
        var root = RepositoryFiles.RepositoryRoot();
        var used = new[] { "Wilco.Api", "Entities" }
            .SelectMany(d => Directory.EnumerateFiles(Path.Combine(root, d), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), "\"((?:VM|Sys|SDN|Mapping|Datastore|Pool)\\.[A-Za-z.]+)\"").Select(m => m.Groups[1].Value))
            .ToHashSet(StringComparer.Ordinal);
        var catalogue = PveTokenRights.Catalog.SelectMany(f => f.Needs).Select(n => n.Privilege).ToHashSet(StringComparer.Ordinal);

        Assert.Multiple(() =>
        {
            Assert.That(used, Does.Contain(NodeDeviceRules.ModifyPrivilege), "lecture du code");
            Assert.That(used.Except(_NotTheAppToken).Where(p => !PveTokenRights.RolePrivileges.Contains(p)).Order(), Is.Empty,
                "« Vérifier les droits » (tous les droits du rôle) ne contrôle pas ces privilèges");
            Assert.That(catalogue, Does.Contain(NodeDeviceRules.ModifyPrivilege).And.Contain(RelocationRules.IncomingPrivilege), "une fonction les demande");
            Assert.That(catalogue, Is.SubsetOf(PveTokenRights.RolePrivileges), "chaque privilège contrôlé est dans le rôle");
        });
    }

    private static ProxmoxClient Client(HttpMessageHandler handler) =>
        DirectProxmox.Client(new ProxmoxConnection
            {
                DatacenterId = "pbs", DatacenterName = "pbs-test", ApiUrl = "http://pbs.test:8007", TokenId = "wilco@pbs!app", TokenSecret = "secret-jeton", VerifyTls = true
            }, new HttpClient(handler) { BaseAddress = new Uri("http://pbs.test:8007/api2/json/"), Timeout = Timeout.InfiniteTimeSpan },
            new EntryFailover(["http://pbs.test:8007"], TimeProvider.System), (_, _) => Task.CompletedTask, NullLogger.Instance, TimeSpan.FromSeconds(5));

    /// <summary>PBS: /access/permissions announces everything; reading the certificate answers the chosen status (403 = "Permission check failed").</summary>
    private sealed class PbsHandler(HttpStatusCode certificate) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("access/permissions", StringComparison.Ordinal))
            {
                var path = Uri.UnescapeDataString(uri.Query.Split("path=")[1].Split('&')[0]);
                return Ok("{\"data\":{\"" + path + "\":" + AllPrivileges + "}}");
            }

            if (uri.AbsolutePath.EndsWith("certificates/info", StringComparison.Ordinal) && certificate != HttpStatusCode.OK)
                return Task.FromResult(new HttpResponseMessage(certificate) { ReasonPhrase = "Permission check failed (/system/certificates, Sys.Audit)" });
            return Ok("""{"data":{}}""");
        }

        private static Task<HttpResponseMessage> Ok(string body) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
    }
}
