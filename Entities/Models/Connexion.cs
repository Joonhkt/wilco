using Entities.Services;

namespace Entities.Models;

/// <summary>OpenID Connect provider offered by the wizard.</summary>
public enum SignInProviderKind
{
    /// <summary>Microsoft Entra ID, guided step by step (tenant, application, secret, Graph permission).</summary>
    Entra,
    Google,
    Keycloak,
    Authentik,

    /// <summary>Any other OpenID Connect provider (issuer address).</summary>
    Other
}

/// <summary>What to type in "Username" for a directory account.</summary>
public enum DirectoryLoginField
{
    /// <summary>User name, without the domain (sAMAccountName, or uid outside Active Directory).</summary>
    Username,

    /// <summary>Adresse mail.</summary>
    Mail
}

/// <summary>Where a person known to wilco without a local account comes from.</summary>
public enum ExternalSourceKind
{
    /// <summary>Fournisseur OpenID Connect (Entra ID compris).</summary>
    OpenId,

    /// <summary>Annuaire Active Directory (LDAP).</summary>
    Directory
}

/// <summary>OpenID Connect provider configured in Settings › Security; the secret never leaves the API.</summary>
public sealed record SignInProviderDto
{
    public required string Id { get; init; }
    public SignInProviderKind Kind { get; init; }

    /// <summary>Name on the button of the sign-in page ("Sign in with Microsoft").</summary>
    public string ButtonName { get; init; } = "";

    /// <summary>Entra ID tenant (domain or identifier); empty for another provider.</summary>
    public string? Tenant { get; init; }

    /// <summary>Issuer address (Keycloak, Authentik, other); derived for Entra ID and Google.</summary>
    public string? Issuer { get; init; }

    public string ClientId { get; init; } = "";
    public bool HasSecret { get; init; }

    /// <summary>Entra ID: expiry date of the secret, entered by hand (Graph is not called); null: unknown.</summary>
    public DateOnly? SecretExpiresOn { get; init; }

    /// <summary>Secret with regard to its date (warning period: setting <c>securite.connexion.secret-avertissement</c>).</summary>
    public SecretExpiryState SecretExpiry { get; init; }

    /// <summary>Days before expiry (negative: expired for that long); null without a date.</summary>
    public int? SecretDaysLeft { get; init; }

    public string Scopes { get; init; } = "";

    /// <summary>Name of the groups claim in the token ("groups").</summary>
    public string GroupsClaim { get; init; } = "";

    public bool Enabled { get; init; } = true;

    /// <summary>Result of the last test (null: never tested).</summary>
    public bool? LastTestOk { get; init; }

    public DateTimeOffset? LastTestAt { get; init; }

    /// <summary>Entra ID: Graph permission granted at the last test ("Test an account", groups searched by name).</summary>
    public bool GraphGranted { get; init; }

    /// <summary>Setting read from the server configuration (AzureAd section), as a fallback as long as Settings has no provider.</summary>
    public bool FromConfiguration { get; init; }

    /// <summary>People who came through this provider.</summary>
    public int PeopleCount { get; init; }

    /// <summary>Return path registered with this provider: the English one, or the old one (provider registered before the English path) until the switch.</summary>
    public string ReturnPath { get; init; } = SignInRules.ReturnPath;
}

/// <summary>Addition or change of a provider: an empty <see cref="Secret" /> keeps the saved secret.</summary>
public sealed record SignInProviderRequest
{
    public SignInProviderKind Kind { get; init; }
    public string ButtonName { get; init; } = "";
    public string? Tenant { get; init; }
    public string? Issuer { get; init; }
    public string ClientId { get; init; } = "";
    public string? Secret { get; init; }

    /// <summary>Entra ID: expiry date of the secret (the one in the Azure portal); null: unknown. Always replaces the saved date.</summary>
    public DateOnly? SecretExpiresOn { get; init; }

    public string Scopes { get; init; } = "";
    public string GroupsClaim { get; init; } = "";
    public bool Enabled { get; init; } = true;

    /// <summary>
    ///     Return address: true, the English one (<see cref="SignInRules.ReturnPath" />); false, the old one; null: the saved one (the English
    ///     one for a new provider).
    /// </summary>
    public bool? EnglishReturnPath { get; init; }

    /// <summary>Never a secret in a log.</summary>
    public override string ToString() => $"{nameof(SignInProviderRequest)} {{ Kind = {Kind}, ClientId = {ClientId} }}";
}

/// <summary>Test of a provider before saving it: what is in the wizard, and the provider being changed (secret kept).</summary>
public sealed record SignInProviderTestRequest
{
    public string? ProviderId { get; init; }
    public SignInProviderRequest Provider { get; init; } = new();
}

/// <summary>One line of the test: what was checked, and what was read from it.</summary>
public sealed record SignInCheckDto(string Label, bool Ok, string Detail, bool Warning = false);

public sealed record SignInTestResultDto
{
    public bool Ok { get; init; }

    /// <summary>Headline sentence: success, or probable cause of the failure.</summary>
    public string Summary { get; init; } = "";

    public IReadOnlyList<SignInCheckDto> Checks { get; init; } = [];

    /// <summary>Nothing at the issuer address (or Entra tenant not found): that is what must be fixed, not the secret.</summary>
    public bool AddressMissing { get; init; }

    public bool GraphGranted { get; init; }

    /// <summary>Address where the Graph permission can be granted (Entra ID), if it is missing.</summary>
    public string? GraphConsentUrl { get; init; }
}

/// <summary>Active Directory (LDAP) directory: only one, configured in Settings › Security; the password never leaves the API.</summary>
public sealed record DirectorySettingsDto
{
    public bool Configured { get; init; }
    public bool Enabled { get; init; }
    public string Server { get; init; } = "";
    public string? BackupServer { get; init; }
    public string BindUser { get; init; } = "";
    public bool HasPassword { get; init; }
    public string BaseDn { get; init; } = "";
    public DirectoryLoginField LoginWith { get; init; }

    /// <summary>LDAP filter added to the search for people (optional).</summary>
    public string? UserFilter { get; init; }

    /// <summary>Trusted authorities added by "Trust" (subject, end of validity).</summary>
    public IReadOnlyList<CaCertificateInfo> TrustedAuthorities { get; init; } = [];

    /// <summary>Domain name ("example.local"), taken from the search base, for the sign-in page.</summary>
    public string DomainLabel { get; init; } = "";

    public bool? LastTestOk { get; init; }
    public DateTimeOffset? LastTestAt { get; init; }
    public int? PeopleCount { get; init; }
    public int? GroupCount { get; init; }
}

public sealed record DirectorySettingsRequest
{
    public bool Enabled { get; init; } = true;
    public string Server { get; init; } = "";
    public string? BackupServer { get; init; }
    public string BindUser { get; init; } = "";

    /// <summary>Empty: keeps the saved password.</summary>
    public string? Password { get; init; }

    public string BaseDn { get; init; } = "";
    public DirectoryLoginField LoginWith { get; init; }
    public string? UserFilter { get; init; }

    /// <summary>Authority to add to the trusted ones (PEM returned by a test refused because of the certificate).</summary>
    public string? TrustCertificatePem { get; init; }

    /// <summary>Never a password in a log.</summary>
    public override string ToString() => $"{nameof(DirectorySettingsRequest)} {{ Server = {Server}, BindUser = {BindUser} }}";
}

/// <summary>Result of the directory test.</summary>
public sealed record DirectoryTestResultDto
{
    public bool Ok { get; init; }
    public string Message { get; init; } = "";
    public int? PeopleCount { get; init; }
    public int? GroupCount { get; init; }

    /// <summary>Certificate refused: the authority that issued it, which can be trusted in one click.</summary>
    public string? UntrustedIssuer { get; init; }

    public DateTimeOffset? UntrustedNotAfter { get; init; }
    public string? UntrustedCertificatePem { get; init; }
}

/// <summary>Sign-in methods (Settings › Security): local accounts, OpenID providers, directory.</summary>
public sealed record SignInMethodsDto
{
    public int LocalAccountCount { get; init; }

    /// <summary>Emergency accounts (break-glass): at least one recommended, always usable even if OpenID or the directory is down.</summary>
    public IReadOnlyList<BreakGlassAccountDto> BreakGlassAccounts { get; init; } = [];

    public IReadOnlyList<SignInProviderDto> Providers { get; init; } = [];
    public DirectorySettingsDto Directory { get; init; } = new();

    /// <summary>Return address to give to the provider ("https://…/signin/callback"), if the public address is known.</summary>
    public string? RedirectUri { get; init; }
}

/// <summary>What the sign-in page shows: one button per provider, and the directory domain.</summary>
public sealed record SignInOptionsDto
{
    public IReadOnlyList<SignInButtonDto> Buttons { get; init; } = [];

    /// <summary>Directory domain ("example.local"), null without a directory.</summary>
    public string? DirectoryDomain { get; init; }
}

public sealed record SignInButtonDto(string ProviderId, SignInProviderKind Kind, string Name);

/// <summary>Start of an OpenID sign-in: the interface sends the browser to this address.</summary>
public sealed record SsoStartRequest
{
    public string ProviderId { get; init; } = "";
    public string RedirectUri { get; init; } = "";

    /// <summary>The browser has already been sent back to the public address: do not send it back again (never a loop).</summary>
    public bool Restarted { get; init; }
}

/// <summary>
///     Start of a sign-in: provider address, state, and return path sent (the one registered with this provider); RestartOn: public address
///     to send the browser back to first (request coming from another host), null to go to the provider.
/// </summary>
public sealed record SsoStartDto(string AuthorizationUrl, string State, string ReturnPath = SignInRules.ReturnPath, string? RestartOn = null);

/// <summary>Return from the provider: the code is exchanged by the API, the only one that knows the secret.</summary>
public sealed record SsoCompleteRequest
{
    public string State { get; init; } = "";
    public string Code { get; init; } = "";

    public override string ToString() => $"{nameof(SsoCompleteRequest)} {{ State = {State} }}";
}

/// <summary>Sign-in through the directory, verified by the API.</summary>
public sealed record DirectoryLoginRequest
{
    public string Login { get; init; } = "";
    public string Password { get; init; } = "";

    public override string ToString() => $"{nameof(DirectoryLoginRequest)} {{ Login = {Login} }}";
}

/// <summary>Person recognized by a provider or the directory: what the interface puts in the session.</summary>
/// <summary>
///     "Refresh" a linked group: its members read again in Entra ID. Names of the people who have already come and received it
///     (<see cref="Arrived" />) or lost it (<see cref="Left" />), of those held back because it would make them admin (<see cref="Held" />:
///     access request waiting for another admin, or refused), and of the members who never came to wilco (they will get it at their first
///     sign-in).
/// </summary>
public sealed record LinkedGroupRefreshDto
{
    public string GroupId { get; init; } = "";
    public string GroupName { get; init; } = "";
    public IReadOnlyList<string> Arrived { get; init; } = [];
    public IReadOnlyList<string> Left { get; init; } = [];
    public IReadOnlyList<string> Held { get; init; } = [];
    public IReadOnlyList<string> NeverSignedIn { get; init; } = [];
}

public sealed record ExternalSignInDto
{
    public required string PrincipalId { get; init; }
    public required string Login { get; init; }
    public required string DisplayName { get; init; }
    public string? Email { get; init; }

    /// <summary>Provider (identifier) or "ldap".</summary>
    public required string Source { get; init; }

    public string SourceLabel { get; init; } = "";
    public IReadOnlyList<string> GroupNames { get; init; } = [];

    /// <summary>First sign-in of this person.</summary>
    public bool FirstLogin { get; init; }
}

/// <summary>A group from a provider or the directory, as it arrives at sign-in.</summary>
public sealed record ExternalGroupDto
{
    /// <summary>Key of the group in wilco (Entra identifier, "ldap:dn", "oidc:provider:name").</summary>
    public required string Key { get; init; }

    public required string Name { get; init; }
    public string Source { get; init; } = "";
    public string SourceLabel { get; init; } = "";

    /// <summary>People of this group who have come to wilco; null if unknown.</summary>
    public int? PeopleCount { get; init; }

    /// <summary>wilco group that links it, if it is linked.</summary>
    public string? LinkedGroupId { get; init; }
}

/// <summary>Person who came through OpenID or the directory.</summary>
public sealed record ExternalPersonDto
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public string Login { get; init; } = "";
    public string? Email { get; init; }
    public string Source { get; init; } = "";
    public string SourceLabel { get; init; } = "";
    public ExternalSourceKind SourceKind { get; init; }
    public IReadOnlyList<ExternalGroupDto> Groups { get; init; } = [];
    public DateTimeOffset FirstLoginAt { get; init; }
    public DateTimeOffset LastLoginAt { get; init; }
}

/// <summary>Group from a provider or the directory linked to a role and a scope.</summary>
public sealed record LinkedGroupDto
{
    public required string GroupId { get; init; }
    public required string Name { get; init; }
    public required string Key { get; init; }
    public string Source { get; init; } = "";
    public string SourceLabel { get; init; } = "";
    public IReadOnlyList<AssignmentDto> Assignments { get; init; } = [];

    /// <summary>People who came through this group (OpenID or directory).</summary>
    public int PeopleCount { get; init; }

    /// <summary>Local accounts added to the group on the Rights page.</summary>
    public int MemberCount { get; init; }
}

/// <summary>Members of a linked group read from its directory (Entra ID through Microsoft Graph).</summary>
public enum DirectoryMembersState
{
    /// <summary>Lus.</summary>
    Read,

    /// <summary>Source without member reading (directory, Keycloak…): only the people who have already come are counted.</summary>
    NotReadable,

    /// <summary>Microsoft Graph refuses: GroupMember.Read.All (or Group.Read.All) permission not granted to the application.</summary>
    PermissionMissing,

    /// <summary>Microsoft Graph unreachable or group not found.</summary>
    Unavailable
}

/// <summary>"N members in Entra · M already came" of a linked group.</summary>
public sealed record LinkedGroupDirectoryCountDto
{
    public required string GroupId { get; init; }
    public DirectoryMembersState State { get; init; }

    /// <summary>Members in the directory, including nested groups; null except for <see cref="DirectoryMembersState.Read" />.</summary>
    public int? Count { get; init; }

    /// <summary>Link to the permissions page of the application in Entra ID, when a permission is missing.</summary>
    public string? ConsentUrl { get; init; }
}

/// <summary>A member of a linked group, as given by the directory, and what they get in wilco.</summary>
public sealed record LinkedGroupMemberDto
{
    public required string DisplayName { get; init; }
    public string Email { get; init; } = "";

    /// <summary>Has already come to wilco.</summary>
    public bool SignedIn { get; init; }

    /// <summary>Last sign-in, if they have already come.</summary>
    public DateTimeOffset? LastSignInAt { get; init; }

    /// <summary>Read from the directory (Entra ID); false: only seen at a sign-in with this group.</summary>
    public bool InDirectory { get; init; }

    /// <summary>Roles they get: this group, their other known linked groups, their direct rights.</summary>
    public IReadOnlyList<string> Roles { get; init; } = [];

    /// <summary>
    ///     Roles of this group held back for them (group that would make them admin): they wait for another admin to accept their access request,
    ///     at sign-in as well as when read again; missing from <see cref="Roles" />, as from their page.
    /// </summary>
    public IReadOnlyList<string> AwaitingRoles { get; init; } = [];

    public bool Blocked { get; init; }
}

/// <summary>
///     "View the members" of a linked group: all its people, those of the directory and those who already came with it, one line per person.
///     <see cref="State" /> says whether the directory was read; otherwise only the people who have already come are listed.
/// </summary>
public sealed record LinkedGroupMembersDto
{
    public required string GroupId { get; init; }
    public DirectoryMembersState State { get; init; }
    public IReadOnlyList<LinkedGroupMemberDto> Members { get; init; } = [];
    public string? ConsentUrl { get; init; }
}

/// <summary>
///     Place covered by rights ("What this changes" preview): a datacenter, the lab, or a narrower scope (client, pool, VM);
///     <see cref="DatacenterId" />: the datacenter that contains it.
/// </summary>
public sealed record AccessPlace(ScopeType ScopeType, string? ScopeId, string Label, string? DatacenterId = null);

/// <summary>What a changed role or scope does to a person.</summary>
public enum RightsChangeKind
{
    /// <summary>Nothing: another of their groups already gives the same.</summary>
    Same,
    Loses,

    /// <summary>Functions lost, without a whole role or place lost.</summary>
    LosesSome,
    Gains,
    GainsSome,
    Blocked,
    AlreadyBlocked,
    Unblocked
}

/// <summary>
///     An affected person: their roles lost or gained (identifiers), otherwise the places lost or gained; if blocked, the roles they lose.
///     <see cref="Local" />: local account that is a member of the group.
/// </summary>
public sealed record LinkedGroupChangePersonDto
{
    public required string PrincipalId { get; init; }
    public required string DisplayName { get; init; }
    public string? Login { get; init; }
    public string SourceLabel { get; init; } = "";
    public bool Local { get; init; }
    public RightsChangeKind Kind { get; init; }
    public IReadOnlyList<string> Roles { get; init; } = [];
    public IReadOnlyList<AccessPlace> Places { get; init; } = [];
}

/// <summary>"What it changes" preview of a linked group: the people who have already come, before → after.</summary>
public sealed record LinkedGroupChangeDto
{
    public IReadOnlyList<LinkedGroupChangePersonDto> People { get; init; } = [];
}

/// <summary>Link a group: its name, where it comes from, and the role given on a scope.</summary>
public sealed record LinkGroupRequest
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public string Source { get; init; } = "";
    public string Profile { get; init; } = "";
    public ScopeType ScopeType { get; init; } = ScopeType.All;
    public string? ScopeId { get; init; }
    public string? ScopeLabel { get; init; }

    /// <summary>Change of a linked group: its assignments as shown; one given since then is not removed unseen (409). Null: not checked.</summary>
    public IReadOnlyList<long>? SeenAssignmentIds { get; init; }
}

/// <summary>"Test an account": email address or AD user name.</summary>
public sealed record AccountPreviewRequest
{
    public string Login { get; init; } = "";
}

/// <summary>One line of "They would get": role, scope, group that gives it (empty: given to the person directly).</summary>
public sealed record AccountPreviewGrantDto(string Profile, string RoleName, ScopeType ScopeType, string? ScopeId, string? ScopeLabel, string ByGroup);

/// <summary>What an account would get at sign-in.</summary>
public sealed record AccountPreviewDto
{
    public bool Found { get; init; }

    /// <summary>Why the account could not be read (missing Graph permission, directory unreachable…).</summary>
    public string? Problem { get; init; }

    /// <summary>The problem comes from the Graph permission: the Entra ID wizard asks for it.</summary>
    public bool GraphMissing { get; init; }

    public string DisplayName { get; init; } = "";
    public string SourceLabel { get; init; } = "";

    /// <summary>Has already come to wilco (otherwise "has not come yet").</summary>
    public bool AlreadyCame { get; init; }

    public IReadOnlyList<string> Groups { get; init; } = [];
    public IReadOnlyList<AccountPreviewGrantDto> Grants { get; init; } = [];
    public IReadOnlyList<string> Spaces { get; init; } = [];

    /// <summary>Blocked (directly or through one of their groups): would get nothing, whatever their other roles.</summary>
    public bool Blocked { get; init; }
}

/// <summary>Emergency account (break-glass): local account, Infra admin on everything, never Blocked, configured in Settings › Security.</summary>
public sealed record BreakGlassAccountDto
{
    public required string Id { get; init; }
    public required string Login { get; init; }
    public required string DisplayName { get; init; }
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Last password generated (creation or renewal).</summary>
    public DateTimeOffset? PasswordChangedAt { get; init; }

    public DateTimeOffset? LastLoginAt { get; init; }
}

/// <summary>Creation of an emergency account: user name and name; the password is generated by the API.</summary>
public sealed record BreakGlassRequest
{
    public string Login { get; init; } = "";
    public string DisplayName { get; init; } = "";
}

/// <summary>Strong password of an emergency account, returned here only once (creation, renewal).</summary>
public sealed record BreakGlassPasswordDto
{
    public required BreakGlassAccountDto Account { get; init; }
    public required string Password { get; init; }

    /// <summary>Never a password in a log.</summary>
    public override string ToString() => $"{nameof(BreakGlassPasswordDto)} {{ Login = {Account.Login} }}";
}
