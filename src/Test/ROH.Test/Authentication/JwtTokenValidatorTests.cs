using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;

using Microsoft.IdentityModel.Tokens;

using ROH.Service.Authentication;
using ROH.StandardModels.Account;

namespace ROH.Test.Authentication;

public sealed class JwtTokenValidatorTests
{
    private const string Key = "thisisaverysecurekeywith32charslong!";
    private const string OtherKey = "anotherverysecurekeywith32charslong!";

    private static string CreateToken(
        Guid accountId,
        string userName = "admin",
        string key = Key,
        string issuer = JwtTokenValidator.Issuer,
        string audience = JwtTokenValidator.Audience,
        DateTime? expiresUtc = null)
    {
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.ASCII.GetBytes(key)), SecurityAlgorithms.HmacSha256);
        DateTime expires = expiresUtc ?? DateTime.UtcNow.AddMinutes(5);
        DateTime notBefore = expiresUtc.HasValue ? expires.AddMinutes(-5) : DateTime.UtcNow.AddMinutes(-1);
        var token = new JwtSecurityToken(
            issuer,
            audience,
            [new Claim(JwtRegisteredClaimNames.Sub, userName), new Claim(JwtRegisteredClaimNames.Jti, accountId.ToString())],
            notBefore: notBefore,
            expires: expires,
            signingCredentials: credentials);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    [Fact]
    public void ValidTokenReturnsAccountAndUserName()
    {
        Guid accountId = Guid.NewGuid();
        string token = CreateToken(accountId, "rodrigo");

        Assert.True(JwtTokenValidator.TryValidate(token, Key, out ValidatedJwtIdentity? identity));
        Assert.NotNull(identity);
        Assert.Equal(accountId, identity!.AccountId);
        Assert.Equal("rodrigo", identity.UserName);
    }

    [Fact]
    public void AuthServiceTokenRoundTripsThroughValidator()
    {
        string key = Environment.GetEnvironmentVariable("ROH_KEY_TOKEN") ?? Key;
        UserModel user = new() { UserName = "TestUser", Guid = Guid.NewGuid() };
        string token = new AuthService().GenerateJwtToken(user);

        Assert.True(JwtTokenValidator.TryValidate(token, key, out ValidatedJwtIdentity? identity));
        Assert.Equal(user.Guid, identity!.AccountId);
        Assert.Equal(user.UserName, identity.UserName);
    }

    [Fact]
    public void RejectsMissingWrongKeyWrongIssuerWrongAudienceAndExpiredTokens()
    {
        Guid accountId = Guid.NewGuid();
        string valid = CreateToken(accountId);

        Assert.False(JwtTokenValidator.TryValidate(null, Key, out _));
        Assert.False(JwtTokenValidator.TryValidate("not-a-jwt", Key, out _));
        Assert.False(JwtTokenValidator.TryValidate(valid, null, out _));
        Assert.False(JwtTokenValidator.TryValidate(valid, OtherKey, out _));
        Assert.False(JwtTokenValidator.TryValidate(CreateToken(accountId, key: Key, issuer: "other-issuer"), Key, out _));
        Assert.False(JwtTokenValidator.TryValidate(CreateToken(accountId, key: Key, audience: "other-audience"), Key, out _));
        Assert.False(JwtTokenValidator.TryValidate(
            CreateToken(accountId, expiresUtc: DateTime.UtcNow.AddMinutes(-2)), Key, out _));
        Assert.False(JwtTokenValidator.TryValidate(valid[..^2] + "xx", Key, out _));
    }

    [Fact]
    public void RejectsTokenWithoutValidAccountGuid()
    {
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.ASCII.GetBytes(Key)), SecurityAlgorithms.HmacSha256);
        var missingJti = new JwtSecurityToken(
            JwtTokenValidator.Issuer,
            JwtTokenValidator.Audience,
            [new Claim(JwtRegisteredClaimNames.Sub, "admin")],
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: credentials);
        string missingToken = new JwtSecurityTokenHandler().WriteToken(missingJti);

        Assert.False(JwtTokenValidator.TryValidate(missingToken, Key, out _));
        Assert.False(JwtTokenValidator.TryValidate(CreateToken(Guid.Empty), Key, out _));
    }

    [Fact]
    public void RejectsUnsupportedAlgorithmAndMissingExpiration()
    {
        Guid accountId = Guid.NewGuid();
        string longerKey = "0123456789abcdef0123456789abcdef0123456789abcdef";
        var hs384 = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.ASCII.GetBytes(longerKey)), SecurityAlgorithms.HmacSha384);
        var unsupported = new JwtSecurityToken(
            JwtTokenValidator.Issuer,
            JwtTokenValidator.Audience,
            [new Claim(JwtRegisteredClaimNames.Sub, "admin"), new Claim(JwtRegisteredClaimNames.Jti, accountId.ToString())],
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: hs384);
        string unsupportedToken = new JwtSecurityTokenHandler().WriteToken(unsupported);

        var hs256 = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.ASCII.GetBytes(Key)), SecurityAlgorithms.HmacSha256);
        var noExpiration = new JwtSecurityToken(
            JwtTokenValidator.Issuer,
            JwtTokenValidator.Audience,
            [new Claim(JwtRegisteredClaimNames.Sub, "admin"), new Claim(JwtRegisteredClaimNames.Jti, accountId.ToString())],
            signingCredentials: hs256);
        string noExpirationToken = new JwtSecurityTokenHandler().WriteToken(noExpiration);

        Assert.False(JwtTokenValidator.TryValidate(unsupportedToken, longerKey, out _));
        Assert.False(JwtTokenValidator.TryValidate(noExpirationToken, Key, out _));
    }
}
