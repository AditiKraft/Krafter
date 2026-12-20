using System.Security.Claims;
using AditiKraft.Krafter.Backend.Features.Auth.Common;
using AditiKraft.Krafter.Backend.Infrastructure.Persistence;
using AditiKraft.Krafter.Backend.Web;
using AditiKraft.Krafter.Contracts.Common.Auth;
using AditiKraft.Krafter.Contracts.Common.Models;
using AditiKraft.Krafter.Contracts.Contracts.Auth;
using Microsoft.EntityFrameworkCore;

namespace AditiKraft.Krafter.Backend.Features.Auth;

public sealed class BeginPasskeyRegistration
{
    internal sealed class Handler(PasskeyAccounts accounts, PasskeyCeremonies ceremonies,
        ApplicationDbContext db) : IScopedHandler
    {
        public Task<Response<PasskeyOptionsResponse>> BeginAsync(ClaimsPrincipal principal, TwoFactorManagementRequest proof,
            string browserProof, CancellationToken cancellationToken) =>
            accounts.WithManagementAccountAsync(principal, Response<PasskeyOptionsResponse>.Unauthorized("Sign in again."), async user =>
            {
                string? session = principal.FindFirstValue(AppClaimTypes.SessionId);
                if (string.IsNullOrEmpty(session)) return Response<PasskeyOptionsResponse>.Unauthorized("Sign in again to add a passkey.");
                if (await db.UserPasskeys.CountAsync(x => x.UserId == user.Id, cancellationToken) >= PasskeyAccounts.MaximumCredentials)
                    return Response<PasskeyOptionsResponse>.BadRequest("Remove a passkey before adding another.");
                string? error = await accounts.VerifyChangeAsync(user, proof, principal, cancellationToken);
                if (error is not null) return Response<PasskeyOptionsResponse>.Forbidden(error);

                var options = await ceremonies.BeginRegistrationAsync(user, session, browserProof, cancellationToken,
                    usedRecoveryCode: user.TwoFactorEnabled && proof.UseRecoveryCode);
                return Response<PasskeyOptionsResponse>.Success(new(options.CeremonyId, options.OptionsJson));
            }, cancellationToken, Response<PasskeyOptionsResponse>.CustomError);
    }

    public sealed class Route : IRouteRegistrar
    {
        public void MapRoute(IEndpointRouteBuilder endpoints)
        {
            endpoints.MapPasskeyGroup(requireBrowserProof: true).MapPost("/registration-options", async (
                TwoFactorManagementRequest request, HttpContext context, Handler handler, CancellationToken cancellationToken) =>
            {
                var result = await handler.BeginAsync(context.User, request,
                    context.Request.Headers[PasskeyEndpoints.BrowserHeader].ToString(), cancellationToken);
                return Results.Json(result, statusCode: result.StatusCode);
            }).RequireAuthorization().Produces<Response<PasskeyOptionsResponse>>();
        }
    }
}
