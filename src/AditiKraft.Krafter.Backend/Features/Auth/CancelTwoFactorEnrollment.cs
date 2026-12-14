using System.Security.Claims;
using AditiKraft.Krafter.Backend.Features.Auth.Common;
using AditiKraft.Krafter.Backend.Web;
using AditiKraft.Krafter.Contracts.Common.Models;
using AditiKraft.Krafter.Contracts.Contracts.Auth;

namespace AditiKraft.Krafter.Backend.Features.Auth;

public sealed class CancelTwoFactorEnrollment
{
    internal sealed class Handler(TwoFactorService twoFactor) : IScopedHandler
    {
        public Task<Response> CancelAsync(
            string userId, CancelTwoFactorEnrollmentRequest request, ClaimsPrincipal principal, CancellationToken cancellationToken) =>
            twoFactor.CancelEnrollmentAsync(userId, request, principal, cancellationToken);
    }

    public sealed class Route : IRouteRegistrar
    {
        public void MapRoute(IEndpointRouteBuilder endpoints)
        {
            endpoints.MapTwoFactorGroup().MapPost("/cancel", async (
                CancelTwoFactorEnrollmentRequest request, HttpContext context, Handler handler, CancellationToken cancellationToken) =>
            {
                Response result = await handler.CancelAsync(TwoFactorEndpoints.UserId(context), request, context.User, cancellationToken);
                return Results.Json(result, statusCode: result.StatusCode);
            })
                .RequireAuthorization()
                .Produces<Response>();
        }
    }
}
