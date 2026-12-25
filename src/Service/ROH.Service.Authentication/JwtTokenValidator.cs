using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace ROH.Service.Authentication;

public sealed record ValidatedJwtIdentity(Guid AccountId, string UserName);

/// <summary>
/// Server-side validation of ROH access tokens issued by <see cref="AuthService"/>.
/// The signing key, issuer, audience, lifetime and HMAC algorithm are always
/// verified; tokens without a valid account GUID in <c>jti</c> are rejected.
/// </summary>
public static class JwtTokenValidator
{
    public const string Issuer = "ROH.Services.Authentication.AuthService";
    public const string Audience = "ROH.Gateway";

    public static bool TryValidate(string? token, string? signingKey, out ValidatedJwtIdentity? identity)
    {
        identity = null;
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(signingKey))
            return false;

        try
        {
            var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
            ClaimsPrincipal principal = handler.ValidateToken(token, new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                RequireSignedTokens = true,
                ValidIssuer = Issuer,
                ValidAudience = Audience,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.ASCII.GetBytes(signingKey)),
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                ClockSkew = TimeSpan.Zero
            }, out _);

            string? accountIdClaim = principal.FindFirst(JwtRegisteredClaimNames.Jti)?.Value;
            if (!Guid.TryParse(accountIdClaim, out Guid accountId) || accountId == Guid.Empty)
                return false;

            string userName = principal.FindFirst(JwtRegisteredClaimNames.Sub)?.Value ?? string.Empty;
            identity = new ValidatedJwtIdentity(accountId, userName);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
