namespace Entities.Models;

/// <summary>Origin of an account: only local accounts in the database are managed in "My account".</summary>
public enum AccountKind
{
    /// <summary>Local account created in the Rights page: the person chooses their password.</summary>
    Local,

    /// <summary>Account from the server configuration (emergency administrator, Authentication:LocalUsers).</summary>
    Configuration,

    /// <summary>Compte Microsoft Entra ID.</summary>
    Entra,

    /// <summary>Account from another OpenID Connect provider (Google, Keycloak, Authentik…), configured in Settings › Security.</summary>
    OpenId,

    /// <summary>Account from the Active Directory (LDAP) directory, configured in Settings › Security.</summary>
    Directory,

    /// <summary>Fixed user of the Dev mode (demo, development workstation).</summary>
    Development
}

/// <summary>"My account": identity, password and rights of the signed-in person (or of the person viewed, in "view as").</summary>
public sealed record MyAccountDto
{
    public AccountKind Kind { get; init; }
    public required string Login { get; init; }
    public required string DisplayName { get; init; }
    public string? Email { get; init; }

    /// <summary>Mail address verified with a code: null as long as it is not, or after a change of address.</summary>
    public DateTimeOffset? EmailVerifiedAt { get; init; }

    /// <summary>Emergency account (break-glass), configured in Settings › Security: neither Blocked nor invited to verify its address.</summary>
    public bool BreakGlass { get; init; }

    /// <summary>Temporary password (creation, reset) not replaced yet: no rights until then.</summary>
    public bool MustChangePassword { get; init; }

    /// <summary>Last change by the person themselves (null: never, the password comes from an administrator).</summary>
    public DateTimeOffset? PasswordChangedAt { get; init; }

    public DateTimeOffset? CreatedAt { get; init; }
    public DateTimeOffset? LastLoginAt { get; init; }
    public IReadOnlyList<string> Profiles { get; init; } = [];

    /// <summary>Displayed name of each of their roles (custom roles included).</summary>
    public IReadOnlyDictionary<string, string> RoleNames { get; init; } = new Dictionary<string, string>();

    public IReadOnlyList<string> Spaces { get; init; } = [];
    public IReadOnlyList<AccessGrant> Grants { get; init; } = [];

    /// <summary>Application groups the person is a member of (or that are linked to their Entra ID groups).</summary>
    public IReadOnlyList<string> Groups { get; init; } = [];

    /// <summary>Account displayed to an admin in "view as" (read-only).</summary>
    public bool ViewAs { get; init; }
}

/// <summary>What the person corrects themselves (the identifier remains up to an admin).</summary>
public sealed record MyAccountUpdateRequest
{
    public string DisplayName { get; init; } = "";

    /// <summary>New address (to be verified afterwards with a code); empty: the saved address stays, it is mandatory.</summary>
    public string? Email { get; init; }
}

/// <summary>The person's language (My account): their choice (null: none), the default language from the Settings, the one in effect.</summary>
public sealed record MyLanguageDto
{
    public string? Chosen { get; init; }
    public required string Default { get; init; }
    public required string Effective { get; init; }
}

/// <summary>The person's display preferences, read once by the shell: theme, language, display size.</summary>
public sealed record MyPreferencesDto
{
    public required MyThemeDto Theme { get; init; }
    public required MyLanguageDto Language { get; init; }
    public required MyDisplayScaleDto DisplayScale { get; init; }
}

/// <summary>The person's language choice: code (fr, en), null or empty to follow the default language.</summary>
public sealed record MyLanguageRequest
{
    public string? Language { get; init; }
}

/// <summary>
///     Position of the person's bulk actions bar (My account): their choice (null: none), the one from the Settings, the one
///     in effect ("bottom", "top").
/// </summary>
public sealed record MyBulkBarDto
{
    public string? Chosen { get; init; }
    public required string Default { get; init; }
    public required string Effective { get; init; }
}

/// <summary>Choice of the bar's position: "bottom" or "top", null or empty to follow the one from the Settings.</summary>
public sealed record MyBulkBarRequest
{
    public string? Position { get; init; }
}

/// <summary>
///     The person's display size (My account): their choice (null: none), the default one (medium) and the one in effect
///     ("small", "medium", "large", "xlarge").
/// </summary>
public sealed record MyDisplayScaleDto
{
    public string? Chosen { get; init; }
    public required string Default { get; init; }
    public required string Effective { get; init; }
}

/// <summary>Choice of the display size: one of the four codes, null or empty to go back to medium.</summary>
public sealed record MyDisplayScaleRequest
{
    public string? Scale { get; init; }
}

/// <summary>Style of the CPU and RAM tiles of the person's VM page: 1 to 4 (1 by default) and the details below the circle (off by default).</summary>
public sealed record MyTileStyleDto
{
    public int Style { get; init; }
    public bool ShowDetails { get; init; }
    public int Default { get; init; }
}

/// <summary>Choice of the tile style: a missing field (null) stays as is; a style outside 1 to 4 is refused.</summary>
public sealed record MyTileStyleRequest
{
    public int? Style { get; init; }
    public bool? ShowDetails { get; init; }
}

/// <summary>The person's "Snapshot before a package update": Yes by default, the choice remembered for the packages window.</summary>
public sealed record MySnapshotBeforeUpdateDto
{
    public bool Enabled { get; init; }
    public bool Default { get; init; }
}

/// <summary>Choice of the snapshot before an update: Yes or No.</summary>
public sealed record MySnapshotBeforeUpdateRequest
{
    public bool Enabled { get; init; }
}

/// <summary>Password change by the person: the current one (or the temporary one), then the new one.</summary>
public sealed record PasswordChangeRequest
{
    public string CurrentPassword { get; init; } = "";
    public string NewPassword { get; init; } = "";

    /// <summary>Never a password in a log.</summary>
    public override string ToString() => nameof(PasswordChangeRequest);
}

/// <summary>Creation or reset of an account: the temporary password is returned only here, only once.</summary>
public sealed record TemporaryPasswordDto
{
    public required UserDto User { get; init; }

    /// <summary>Empty when it was sent by mail (<see cref="SentByMail" />).</summary>
    public required string Password { get; init; }

    /// <summary>An admin's password: sent to their verified address, never displayed to whoever resets it.</summary>
    public bool SentByMail { get; init; }

    /// <summary>Never a password in a log.</summary>
    public override string ToString() => $"{nameof(TemporaryPasswordDto)} {{ User = {User.Login}, SentByMail = {SentByMail} }}";
}

/// <summary>Channel through which a verification code is sent: mail first, others (SMS, Teams) may be added.</summary>
public enum VerificationChannel
{
    Mail
}

/// <summary>"Send a code" (My account): the address to verify, and the channel for sending the code.</summary>
public sealed record EmailCodeRequest
{
    public string Email { get; init; } = "";
    public VerificationChannel Channel { get; init; } = VerificationChannel.Mail;
}

/// <summary>Code sent: where (masked address), until when, and how many attempts. Never the code itself.</summary>
public sealed record EmailCodeSentDto
{
    public required string SentTo { get; init; }
    public VerificationChannel Channel { get; init; }
    public DateTimeOffset ExpiresAt { get; init; }
    public int Attempts { get; init; }

    /// <summary>A code had only just been sent to this address (double click, slow mail): nothing was sent again, the one received is still the right one.</summary>
    public bool AlreadySent { get; init; }

    /// <summary>Seconds before a new code can be sent to this address (0: right away).</summary>
    public int RetryAfterSeconds { get; init; }
}

/// <summary>Code received, copied by the person.</summary>
public sealed record EmailVerifyRequest
{
    public string Code { get; init; } = "";

    /// <summary>Never the code in a log.</summary>
    public override string ToString() => nameof(EmailVerifyRequest);
}

/// <summary>
///     What the person has hidden from the "running" lists (My account): the hidden kinds (default ones included), those hidden by default, and
///     the operations hidden one by one.
/// </summary>
public sealed record MyHiddenOperationsDto
{
    public IReadOnlyList<string> Kinds { get; init; } = [];
    public IReadOnlyList<string> DefaultKinds { get; init; } = [];
    public IReadOnlyList<string> Operations { get; init; } = [];
}

/// <summary>Hide or show again a kind of operation ("Kind") or an operation ("Operation"): one of the two.</summary>
public sealed record MyHideOperationRequest
{
    public string? Kind { get; init; }
    public string? Operation { get; init; }
    public bool Hidden { get; init; }
}
