namespace Wilco.Api.Services;

/// <summary>Demo "with sign-in page" (Wilco:DemoSignIn section): fake OpenID provider and fake directory to set up.</summary>
public sealed class SignInDemoOptions
{
    public const string SectionName = "Wilco:DemoSignIn";

    /// <summary>Issuer of the fake OpenID provider ("https://sso.example.com:8443/oidc"); empty: no provider.</summary>
    public string OpenIdIssuer { get; set; } = "";

    public string OpenIdButton { get; set; } = "SSO Example";
    public string OpenIdClientId { get; set; } = Entities.Constants.Product.Id;
    public string OpenIdSecret { get; set; } = "";

    /// <summary>Fake directory ("ldaps://ldap.example.com"); empty: no directory.</summary>
    public string DirectoryServer { get; set; } = "";

    public string DirectoryBindUser { get; set; } = "";
    public string DirectoryPassword { get; set; } = "";
    public string DirectoryBaseDn { get; set; } = "";
}
