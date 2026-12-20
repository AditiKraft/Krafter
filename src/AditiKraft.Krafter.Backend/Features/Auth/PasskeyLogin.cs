using AditiKraft.Krafter.Backend.Common.Tenants;
using AditiKraft.Krafter.Backend.Features.Auth.Common;
using AditiKraft.Krafter.Backend.Features.Users.Common;
using AditiKraft.Krafter.Backend.Infrastructure.Persistence;
using AditiKraft.Krafter.Backend.Web;
using AditiKraft.Krafter.Contracts.Common.Models;
using AditiKraft.Krafter.Contracts.Contracts.Auth;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace AditiKraft.Krafter.Backend.Features.Auth;

public sealed class PasskeyLogin
{
    internal sealed class Handler(PasskeyCeremonies ceremonies, TwoFactorService twoFactor, ITenantGetterService tenant,
        ApplicationDbContext db, UserManager<ApplicationUser> users, TimeProvider clock) : IScopedHandler
    {
        public async Task<Response<LoginResponse>> LoginAsync(PasskeyLoginRequest request, string browserProof,
            string ip, CancellationToken cancellationToken)
        {
            var denied = Response<LoginResponse>.Unauthorized("Unable to sign in with this passkey.");
            string? id = await ceremonies.GetLoginUserIdAsync(request.CredentialJson, cancellationToken);
            if (id is null) return denied;
            // Spend the challenge before acquiring the account transaction. A rollback must not restore it.
            var state = await ceremonies.TakeLoginAsync(browserProof, request.CeremonyId, cancellationToken);
            if (state is null) return denied;
            return await AccountAuthenticationTransaction.RunAsync(db, tenant.Tenant.Id!, id, async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var user = await users.FindByIdAsync(id);
                cancellationToken.ThrowIfCancellationRequested();
                if (user is null || !await twoFactor.EligibleAsync(user, cancellationToken)) return denied;

                var verified = await ceremonies.FinishLoginAsync(user, state, request.CredentialJson, cancellationToken);
                if (verified is null) return denied;

                var credential = await db.UserPasskeys.SingleOrDefaultAsync(
                    x => x.UserId == id && x.CredentialId.SequenceEqual(verified.CredentialId), cancellationToken);
                if (credential is null) return denied;
                credential.Data.SignCount = verified.SignCount;
                credential.Data.IsUserVerified = verified.IsUserVerified;
                credential.Data.IsBackedUp = verified.IsBackedUp;

                // A passkey proves the primary sign-in. An enrolled account still completes its configured second factor.
                return await twoFactor.StartLoginAsync(user, ip, "passkey", clock.GetUtcNow(), cancellationToken);
            }, cancellationToken);
        }
    }

    public sealed class Route : IRouteRegistrar
    {
        public void MapRoute(IEndpointRouteBuilder endpoints)
        {
            endpoints.MapPasskeyGroup(requireBrowserProof: true).MapPost("/login", async (
                PasskeyLoginRequest request, HttpContext context, Handler handler, CancellationToken cancellationToken) =>
            {
                var result = await handler.LoginAsync(request, context.Request.Headers[PasskeyEndpoints.BrowserHeader].ToString(),
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown", cancellationToken);
                return Results.Json(result, statusCode: result.StatusCode);
            }).AllowAnonymous().Produces<Response<LoginResponse>>();
        }
    }
}
