using System.Security.Claims;
using AditiKraft.Krafter.Backend.Features.Auth.Common;
using AditiKraft.Krafter.Backend.Infrastructure.Persistence;
using AditiKraft.Krafter.Backend.Web;
using AditiKraft.Krafter.Contracts.Common.Models;
using AditiKraft.Krafter.Contracts.Contracts.Auth;

namespace AditiKraft.Krafter.Backend.Features.Auth;

public sealed class RenamePasskey
{
    internal sealed class Handler(PasskeyAccounts accounts, ApplicationDbContext db) : IScopedHandler
    {
        public Task<Response> RenameAsync(ClaimsPrincipal principal, RenamePasskeyRequest request, CancellationToken cancellationToken) =>
            accounts.WithManagementAccountAsync(principal, Response.Unauthorized("Sign in again."), async user =>
            {
                var credential = await accounts.FindCredentialAsync(user, request.CredentialId, cancellationToken);
                if (credential is null) return Response.NotFound("Passkey not found.");
                credential.Data.Name = request.Name.Trim();
                await db.SaveChangesAsync(cancellationToken);
                return Response.Success("Passkey renamed.");
            }, cancellationToken);
    }

    public sealed class Route : IRouteRegistrar
    {
        public void MapRoute(IEndpointRouteBuilder endpoints)
        {
            endpoints.MapPasskeyGroup().MapPost("/rename", async (
                RenamePasskeyRequest request, HttpContext context, Handler handler, CancellationToken cancellationToken) =>
            {
                var result = await handler.RenameAsync(context.User, request, cancellationToken);
                return Results.Json(result, statusCode: result.StatusCode);
            }).RequireAuthorization().Produces<Response>();
        }
    }
}
