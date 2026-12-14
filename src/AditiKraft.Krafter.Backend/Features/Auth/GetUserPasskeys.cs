using System.Security.Claims;
using AditiKraft.Krafter.Backend.Features.Auth.Common;
using AditiKraft.Krafter.Backend.Infrastructure.Persistence;
using AditiKraft.Krafter.Backend.Web;
using AditiKraft.Krafter.Contracts.Common.Models;
using AditiKraft.Krafter.Contracts.Contracts.Auth;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace AditiKraft.Krafter.Backend.Features.Auth;

public sealed class GetUserPasskeys
{
    internal sealed class Handler(PasskeyAccounts accounts, ApplicationDbContext db) : IScopedHandler
    {
        public Task<Response<List<UserPasskeyDto>>> GetAsync(ClaimsPrincipal principal, CancellationToken cancellationToken) =>
            accounts.WithManagementAccountAsync(principal, Response<List<UserPasskeyDto>>.Unauthorized("Sign in again."), async user =>
            {
                var rows = await db.UserPasskeys.AsNoTracking().Where(x => x.UserId == user.Id)
                    .OrderBy(x => x.Data.CreatedAt)
                    .Select(x => new { x.CredentialId, x.Data.Name, x.Data.CreatedAt })
                    .ToListAsync(cancellationToken);
                return Response<List<UserPasskeyDto>>.Success(rows.Select(x => new UserPasskeyDto(
                    WebEncoders.Base64UrlEncode(x.CredentialId), x.Name ?? "Passkey", x.CreatedAt)).ToList());
            }, cancellationToken);
    }

    public sealed class Route : IRouteRegistrar
    {
        public void MapRoute(IEndpointRouteBuilder endpoints)
        {
            endpoints.MapPasskeyGroup().MapGet("/", async (
                HttpContext context, Handler handler, CancellationToken cancellationToken) =>
            {
                var result = await handler.GetAsync(context.User, cancellationToken);
                return Results.Json(result, statusCode: result.StatusCode);
            }).RequireAuthorization().Produces<Response<List<UserPasskeyDto>>>();
        }
    }
}
