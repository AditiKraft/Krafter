using System.Security.Claims;
using AditiKraft.Krafter.Backend.Features.Auth.Common;
using AditiKraft.Krafter.Backend.Infrastructure.Persistence;
using AditiKraft.Krafter.Backend.Web;
using AditiKraft.Krafter.Contracts.Common.Auth;
using AditiKraft.Krafter.Contracts.Common.Models;
using AditiKraft.Krafter.Contracts.Contracts.Auth;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AditiKraft.Krafter.Backend.Features.Auth;

public sealed class RegisterPasskey
{
    internal sealed class Handler(PasskeyAccounts accounts, PasskeyCeremonies ceremonies, TwoFactorService twoFactor,
        ApplicationDbContext db, TimeProvider clock) : IScopedHandler
    {
        public async Task<Response> RegisterAsync(ClaimsPrincipal principal, PasskeyRegistrationRequest request,
            string browserProof, CancellationToken cancellationToken)
        {
            string? session = principal.FindFirstValue(AppClaimTypes.SessionId);
            string? userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(session) || string.IsNullOrEmpty(userId))
                return Response.Unauthorized("Sign in again to add a passkey.");

            // Consume the ceremony independently so even a failed account write cannot replay it.
            var original = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == userId, cancellationToken);
            if (original is null) return Response.Unauthorized("Sign in again.");
            var registration = await ceremonies.FinishRegistrationAsync(original, session, browserProof, request.CeremonyId,
                request.CredentialJson, cancellationToken);
            if (registration is null) return Response.BadRequest("Passkey verification failed. Start again.");
            return await accounts.WithManagementAccountAsync(principal, Response.Unauthorized("Sign in again."), async user =>
            {
                if (registration.Value.ExpiresAt <= clock.GetUtcNow() || user.NormalizedEmail != original.NormalizedEmail ||
                    user.AuthenticationVersion != original.AuthenticationVersion)
                    return Response.BadRequest("Passkey verification expired. Start again.");
                // Another device can spend the last code while the registration prompt is open.
                if (registration.Value.UsedRecoveryCode &&
                    !await db.TwoFactorRecoveryCodes.AnyAsync(x => x.UserId == user.Id, cancellationToken))
                    return Response.Forbidden("No recovery codes remain. Use your authenticator or restore access before adding a passkey.");
                if (await db.UserPasskeys.CountAsync(x => x.UserId == user.Id, cancellationToken) >= PasskeyAccounts.MaximumCredentials)
                    return Response.BadRequest("Remove a passkey before adding another.");

                var passkey = registration.Value.Passkey;
                passkey.Name = request.Name.Trim();
                ceremonies.AddRegistration(user, passkey);
                try
                {
                    await db.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                    { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_AspNetUserPasskeys" })
                {
                    // EF rolled the failed INSERT back to its savepoint. Keep the challenge consumed.
                    db.ChangeTracker.Clear();
                    return Response.Conflict("This passkey is already registered.");
                }

                await twoFactor.RevokeSessionsAsync(user, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
                return Response.Success("Passkey added. Sign in again.");
            }, cancellationToken, Response.CustomError);
        }
    }

    public sealed class Route : IRouteRegistrar
    {
        public void MapRoute(IEndpointRouteBuilder endpoints)
        {
            endpoints.MapPasskeyGroup(requireBrowserProof: true).MapPost("/register", async (
                PasskeyRegistrationRequest request, HttpContext context, Handler handler, CancellationToken cancellationToken) =>
            {
                var result = await handler.RegisterAsync(context.User, request,
                    context.Request.Headers[PasskeyEndpoints.BrowserHeader].ToString(), cancellationToken);
                return Results.Json(result, statusCode: result.StatusCode);
            }).RequireAuthorization().Produces<Response>();
        }
    }
}
