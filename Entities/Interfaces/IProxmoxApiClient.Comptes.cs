using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Accounts: creation and reset with a temporary password (Rights page), "My account" ---

    /// <summary>Creates a local account; its temporary password is returned only here, only once.</summary>
    Task<ApiResponse<TemporaryPasswordDto>> CreateUserAsync(UserUpsertRequest request, CancellationToken ct = default);

    /// <summary>New temporary password (returned only once); the person will have to change it.</summary>
    Task<ApiResponse<TemporaryPasswordDto>> ResetPasswordAsync(string id, CancellationToken ct = default);

    Task<ApiResponse<MyAccountDto>> GetMyAccountAsync(CancellationToken ct = default);
    Task<ApiResponse<MyAccountDto>> UpdateMyAccountAsync(MyAccountUpdateRequest request, CancellationToken ct = default);
    Task<ApiResponse<bool>> ChangeMyPasswordAsync(PasswordChangeRequest request, CancellationToken ct = default);

    /// <summary>Sends a code to the address to verify (My account); the code is never returned.</summary>
    Task<ApiResponse<EmailCodeSentDto>> SendEmailCodeAsync(EmailCodeRequest request, CancellationToken ct = default);

    /// <summary>Verifies the received code: the address becomes the account's address, verified.</summary>
    Task<ApiResponse<MyAccountDto>> VerifyEmailAsync(EmailVerifyRequest request, CancellationToken ct = default);

    /// <summary>Theme, language and display size of the signed-in person in one read (shell).</summary>
    Task<ApiResponse<MyPreferencesDto>> GetMyPreferencesAsync(CancellationToken ct = default);

    /// <summary>Language of the signed-in person: their choice, the default language and the one in effect.</summary>
    Task<ApiResponse<MyLanguageDto>> GetMyLanguageAsync(CancellationToken ct = default);

    /// <summary>Chooses one's language (fr, en); null: the default language from the Settings.</summary>
    Task<ApiResponse<MyLanguageDto>> SetMyLanguageAsync(string? language, CancellationToken ct = default);

    /// <summary>Position of the signed-in person's bulk actions bar: their choice, the one from the Settings and the one in effect.</summary>
    Task<ApiResponse<MyBulkBarDto>> GetMyBulkBarAsync(CancellationToken ct = default);

    /// <summary>Chooses the position of one's bulk actions bar (bottom, top); null: the one from the Settings.</summary>
    Task<ApiResponse<MyBulkBarDto>> SetMyBulkBarAsync(string? position, CancellationToken ct = default);

    /// <summary>Display size of the signed-in person: their choice, the default one and the one in effect.</summary>
    Task<ApiResponse<MyDisplayScaleDto>> GetMyDisplayScaleAsync(CancellationToken ct = default);

    /// <summary>Chooses one's display size (small, medium, large, xlarge); null: medium.</summary>
    Task<ApiResponse<MyDisplayScaleDto>> SetMyDisplayScaleAsync(string? scale, CancellationToken ct = default);

    /// <summary>Kinds of operations and operations hidden from the person's "running" lists.</summary>
    Task<ApiResponse<MyHiddenOperationsDto>> GetMyHiddenOperationsAsync(CancellationToken ct = default);

    /// <summary>Hides (or shows again) a kind of operation or an operation; one of the two.</summary>
    Task<ApiResponse<MyHiddenOperationsDto>> SetMyHiddenOperationAsync(string? kind, string? operation, bool hidden, CancellationToken ct = default);

    /// <summary>Style of the CPU and RAM tiles of the person's VM page.</summary>
    Task<ApiResponse<MyTileStyleDto>> GetMyTileStyleAsync(CancellationToken ct = default);

    /// <summary>Chooses the tile style (1 to 4) and/or the details below the circle; null: unchanged.</summary>
    Task<ApiResponse<MyTileStyleDto>> SetMyTileStyleAsync(int? style, bool? showDetails, CancellationToken ct = default);

    /// <summary>The person's "Snapshot before a package update" choice.</summary>
    Task<ApiResponse<MySnapshotBeforeUpdateDto>> GetMySnapshotBeforeUpdateAsync(CancellationToken ct = default);

    /// <summary>Remembers Yes or No for the "Snapshot before the update" checkbox.</summary>
    Task<ApiResponse<MySnapshotBeforeUpdateDto>> SetMySnapshotBeforeUpdateAsync(bool enabled, CancellationToken ct = default);
}
