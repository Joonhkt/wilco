namespace Entities.Validation;

/// <summary>
///     Common maximum lengths of the connection fields (address, account, secret, name), reused by each validator shared by
///     the UI and the API. A validator with its own limits (secret of a webhook, password of a card) keeps them.
/// </summary>
public static class FieldLimits
{
    public const int AddressMax = 200;
    public const int UsernameMax = 64;
    public const int SecretMax = 1000;
    public const int NameMax = 64;
}
