using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using AditiKraft.Krafter.Contracts.Common.Auth;
using AditiKraft.Krafter.Contracts.Contracts.Auth;

namespace AditiKraft.Krafter.Tests.Auth;

internal static class TokenTestData
{
    public static TokenResponse Create(string userId = "alice", bool expired = false, Guid? sessionId = null)
    {
        DateTime expiry = DateTime.UtcNow.AddMinutes(expired ? -5 : 30);
        var claims = new List<Claim> { new("sub", userId) };
        if (sessionId.HasValue) claims.Add(new Claim(AppClaimTypes.SessionId, sessionId.Value.ToString("N")));
        var token = new JwtSecurityToken(
            claims: claims,
            expires: expiry);
        return new TokenResponse(
            new JwtSecurityTokenHandler().WriteToken(token),
            $"refresh-{userId}-{Guid.NewGuid()}",
            DateTime.UtcNow.AddDays(1),
            expiry,
            []);
    }
}
