using ROH.Service.Authentication;
using ROH.Service.World.AssetArchitect;

namespace ROH.Site.Api;

/// <summary>
/// Authenticates Asset Architect administrators on the server. The JWT is
/// validated with the same key/issuer/audience as the Gateway, then the account
/// id (<c>jti</c>) must match the configured admin allowlist. Missing or invalid
/// configuration fails closed.
/// </summary>
public sealed class AssetArchitectAdminAccess
{
    internal const string DevelopmentTokenKey = "thisisaverysecurekeywith32charslong!";
    private readonly AssetArchitectAdminPolicy _policy;
    private readonly string _tokenKey;

    public AssetArchitectAdminAccess()
        : this(
            AssetArchitectAdminPolicy.FromConfiguration(
                Environment.GetEnvironmentVariable("ROH_ASSET_ARCHITECT_ADMIN_IDS")),
            Environment.GetEnvironmentVariable("ROH_KEY_TOKEN") ?? DevelopmentTokenKey)
    {
    }

    public AssetArchitectAdminAccess(AssetArchitectAdminPolicy policy, string tokenKey)
    {
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
        if (string.IsNullOrWhiteSpace(tokenKey))
            throw new ArgumentException("A token signing key is required.", nameof(tokenKey));
        _tokenKey = tokenKey;
    }

    public bool HasConfiguredAdmins => _policy.AdminCount > 0;

    public bool TryAuthenticate(string? jwt, out Guid accountId)
    {
        accountId = Guid.Empty;
        if (!JwtTokenValidator.TryValidate(jwt, _tokenKey, out ValidatedJwtIdentity? identity) || identity is null)
            return false;
        if (!_policy.IsAdmin(identity.AccountId))
            return false;
        accountId = identity.AccountId;
        return true;
    }
}
