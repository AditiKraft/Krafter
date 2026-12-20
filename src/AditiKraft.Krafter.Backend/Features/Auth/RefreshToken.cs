using System.Security.Claims;
using AditiKraft.Krafter.Backend.Common.Tenants;
using AditiKraft.Krafter.Backend.Features.Auth.Common;
using AditiKraft.Krafter.Backend.Infrastructure.Persistence;
using AditiKraft.Krafter.Backend.Web;
using AditiKraft.Krafter.Contracts.Common.Auth;
using AditiKraft.Krafter.Contracts.Common.Models;
using AditiKraft.Krafter.Contracts.Common;
using AditiKraft.Krafter.Contracts.Contracts.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AditiKraft.Krafter.Backend.Features.Auth;

public sealed class RefreshToken
{
    internal sealed class Handler(
        ApplicationDbContext applicationDbContext,
        ITokenService tokenService,
        IOptions<JwtSettings> jwtSettings,
        SessionValidator sessions,
        ITenantGetterService tenant
    ) : IScopedHandler
    {
        private readonly JwtSettings _jwtSettings = jwtSettings.Value;

        public async Task<Response<TokenResponse>> RefreshTokenAsync(
            RefreshTokenRequest request,
            string ipAddress,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string refreshProof = request.RefreshToken;
            ClaimsPrincipal? principal = SessionTokenReader.Read(request.Token, _jwtSettings);
            string? userId = principal?.FindFirstValue(ClaimTypes.NameIdentifier);
            string? tenantId = tenant.Tenant.Id;
            if (principal is null || string.IsNullOrEmpty(refreshProof) || string.IsNullOrEmpty(userId) ||
                string.IsNullOrEmpty(tenantId) || principal.FindFirstValue(AppClaimTypes.TenantId) != tenantId)
            {
                return Response<TokenResponse>.Unauthorized("Invalid token.");
            }

            return await AccountAuthenticationTransaction.RunAsync(applicationDbContext, tenantId, userId, async () =>
            {
                // The signed claims are fixed. Account state and the stored credential can change while we wait.
                if (await sessions.FindValidSessionAsync(principal, cancellationToken) is not { } session)
                {
                    return Response<TokenResponse>.Unauthorized("Invalid token.");
                }

                UserRefreshToken? refreshToken = await applicationDbContext.UserRefreshTokens
                    .FirstOrDefaultAsync(x => x.UserId == userId, cancellationToken);

                string? sessionId = principal.FindFirstValue(AppClaimTypes.SessionId);
                if (refreshToken is null || !refreshToken.BelongsToSession(sessionId) ||
                    refreshToken.RefreshToken != refreshProof ||
                    refreshToken.RefreshTokenExpiryTime <= DateTime.UtcNow)
                {
                    return Response<TokenResponse>.Unauthorized("Invalid or expired refresh token.");
                }

                var authentication = new TokenAuthentication(session.AuthenticatedAt,
                    principal.FindFirstValue(AppClaimTypes.AuthenticationMethod) ?? "pwd")
                {
                    MfaVerified = principal.FindFirstValue(AppClaimTypes.Mfa) == "true",
                    GoogleVerifiedEmail = principal.FindFirstValue(AppClaimTypes.GoogleVerifiedEmail),
                    SessionId = sessionId
                };
                TokenResponse tokens = await tokenService.IssueAsync(session.User, ipAddress, authentication,
                    cancellationToken);
                return Response<TokenResponse>.Success(tokens);
            }, cancellationToken);
        }
    }

    public sealed class Route : IRouteRegistrar
    {
        public void MapRoute(IEndpointRouteBuilder endpointRouteBuilder)
        {
            RouteGroupBuilder tokenGroup = endpointRouteBuilder
                .MapGroup(ApiRoutes.Tokens)
                .AddFluentValidationFilter();

            tokenGroup.MapPost($"/{RouteSegment.Refresh}", async (
                    [FromBody] RefreshTokenRequest request,
                    HttpContext context,
                    [FromServices] Handler handler,
                    CancellationToken cancellationToken) =>
                {
                    context.Response.Headers.CacheControl = "no-store";
                    string? ipAddress = GetIpAddress(context);
                    Response<TokenResponse> res =
                        await handler.RefreshTokenAsync(request, ipAddress!, cancellationToken);
                    return Results.Json(res, statusCode: res.StatusCode);
                })
                .Produces<Response<TokenResponse>>()
                .AllowAnonymous();
        }

        private static string? GetIpAddress(HttpContext httpContext)
        {
            return httpContext.Connection.RemoteIpAddress?.ToString() ?? "N/A";
        }
    }
}



