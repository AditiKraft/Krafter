using System.Security.Claims;
using AditiKraft.Krafter.Backend.Common.Tenants;
using AditiKraft.Krafter.Backend.Features.Auth.Common;
using AditiKraft.Krafter.Backend.Infrastructure.Persistence;
using AditiKraft.Krafter.Backend.Web;
using AditiKraft.Krafter.Contracts.Common;
using AditiKraft.Krafter.Contracts.Common.Auth;
using AditiKraft.Krafter.Contracts.Contracts.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AditiKraft.Krafter.Backend.Features.Auth;

public sealed class RevokeSession
{
    internal sealed class Handler(ApplicationDbContext db, ITenantGetterService tenant,
        IOptions<JwtSettings> settings, TimeProvider clock) : IScopedHandler
    {
        public async Task RevokeAsync(string token, CancellationToken cancellationToken)
        {
            ClaimsPrincipal? principal = SessionTokenReader.Read(token, settings.Value);
            string? sessionId = principal?.FindFirstValue(AppClaimTypes.SessionId);
            string? userId = principal?.FindFirstValue(ClaimTypes.NameIdentifier);
            string? tenantId = tenant.Tenant.Id;
            if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(sessionId) ||
                string.IsNullOrEmpty(tenantId) || principal!.FindFirstValue(AppClaimTypes.TenantId) != tenantId)
                return;

            // Revoke even if the secret just rotated, but leave a later sign-in alone.
            await AccountAuthenticationTransaction.RunAsync(db, tenantId, userId, async () =>
            {
                var current = await db.UserRefreshTokens.SingleOrDefaultAsync(x => x.UserId == userId, cancellationToken);
                if (current is null || !current.BelongsToSession(sessionId)) return false;
                current.Revoke(clock.GetUtcNow().UtcDateTime);
                await db.SaveChangesAsync(cancellationToken);
                return true;
            }, cancellationToken);
        }
    }

    public sealed class Route : IRouteRegistrar
    {
        public void MapRoute(IEndpointRouteBuilder endpoints)
        {
            endpoints.MapPost($"{ApiRoutes.Tokens}/{RouteSegment.Revoke}", async (
                RevokeSessionRequest request, Handler handler, CancellationToken cancellationToken) =>
            {
                await handler.RevokeAsync(request.Token, cancellationToken);
                return Results.NoContent();
            }).AllowAnonymous().RequireRateLimiting("authentication");
        }
    }
}
