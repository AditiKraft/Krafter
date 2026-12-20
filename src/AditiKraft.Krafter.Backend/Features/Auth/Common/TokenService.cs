using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using AditiKraft.Krafter.Backend.Common;
using AditiKraft.Krafter.Backend.Features.Users.Common;
using AditiKraft.Krafter.Backend.Infrastructure.Persistence;
using AditiKraft.Krafter.Contracts.Common.Auth;
using AditiKraft.Krafter.Contracts.Common.Models;
using AditiKraft.Krafter.Contracts.Contracts.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace AditiKraft.Krafter.Backend.Features.Auth.Common;

public class TokenService(
    ApplicationDbContext applicationDbContext,
    IUserService userService,
    IOptions<JwtSettings> jwtSettings)
    : ITokenService, IScopedService
{
    private readonly JwtSettings _jwtSettings = jwtSettings.Value;

    public async Task<TokenResponse> IssueAsync(ApplicationUser user, string ipAddress,
        TokenAuthentication authentication, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (user.TwoFactorEnabled && !authentication.MfaVerified)
        {
            throw new InvalidOperationException("MFA proof is required before token issuance.");
        }

        string sessionId = authentication.SessionId ?? Guid.NewGuid().ToString("N");
        string token = GenerateJwt(user, ipAddress, authentication, sessionId);
        UserRefreshToken? tokenResponse =
            await applicationDbContext.UserRefreshTokens.FirstOrDefaultAsync(x => x.UserId == user.Id, cancellationToken);
        if (tokenResponse is null)
        {
            tokenResponse = new UserRefreshToken { UserId = user.Id };
            applicationDbContext.UserRefreshTokens.Add(tokenResponse);
        }

        tokenResponse.RefreshToken = $"{sessionId}.{Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))}";
        tokenResponse.RefreshTokenExpiryTime =
            DateTime.UtcNow.AddDays(_jwtSettings.RefreshTokenExpirationInDays).AddMinutes(-1);
        tokenResponse.TokenExpiryTime =
            DateTime.UtcNow.AddMinutes(_jwtSettings.TokenExpirationInMinutes).AddMinutes(-1);

        Response<List<string>>? permissions = await userService.GetPermissionsAsync(user.Id, cancellationToken);
        await applicationDbContext.SaveChangesAsync(cancellationToken);
        return new TokenResponse(token, tokenResponse.RefreshToken, tokenResponse.RefreshTokenExpiryTime,
            tokenResponse.TokenExpiryTime, permissions?.Data ?? new List<string>());
    }

    private string GenerateJwt(ApplicationUser user, string ipAddress,
        TokenAuthentication authentication, string sessionId)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id),
            new(AppClaimTypes.TenantId, user.TenantId),
            new(AppClaimTypes.AuthenticationVersion, user.AuthenticationVersion.ToString(CultureInfo.InvariantCulture)),
            new(AppClaimTypes.AuthenticationTime, authentication.AuthenticatedAt.ToString(CultureInfo.InvariantCulture)),
            new(AppClaimTypes.AuthenticationMethod, authentication.Method),
            new(AppClaimTypes.SessionId, sessionId),
            new(AppClaimTypes.Mfa, authentication.MfaVerified ? "true" : "false"),
            new(ClaimTypes.Email, user.Email!),
            new(AppClaimTypes.Fullname, $"{user.FirstName} {user.LastName}"),
            new(ClaimTypes.Name, user.FirstName ?? string.Empty),
            new(ClaimTypes.Surname, user.LastName ?? string.Empty),
            new(AppClaimTypes.IpAddress, ipAddress),
            new(ClaimTypes.MobilePhone, user.PhoneNumber ?? string.Empty)
        };
        if (authentication.Method == "google" && !string.IsNullOrEmpty(authentication.GoogleVerifiedEmail))
        {
            claims.Add(new Claim(AppClaimTypes.GoogleVerifiedEmail, authentication.GoogleVerifiedEmail));
        }

        var token = new JwtSecurityToken(
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(_jwtSettings.TokenExpirationInMinutes),
            signingCredentials: GetSigningCredentials());
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private SigningCredentials GetSigningCredentials()
    {
        byte[] secret = Encoding.UTF8.GetBytes(_jwtSettings.Key);
        return new SigningCredentials(new SymmetricSecurityKey(secret), SecurityAlgorithms.HmacSha256);
    }
}
