using AditiKraft.Krafter.Contracts.Common;
using AditiKraft.Krafter.Contracts.Common.Models;

namespace AditiKraft.Krafter.Backend.Features.Auth.Common;

internal static class PasskeyEndpoints
{
    public const string BrowserHeader = "X-Krafter-Passkey-Browser";

    public static RouteGroupBuilder MapPasskeyGroup(this IEndpointRouteBuilder endpoints, bool requireBrowserProof = false)
    {
        RouteGroupBuilder group = endpoints.MapProtectedAuthGroup(ApiRoutes.Passkeys);
        if (requireBrowserProof)
        {
            group.AddEndpointFilter(async (invocation, next) =>
            {
                string proof = invocation.HttpContext.Request.Headers[BrowserHeader].ToString();
                if (!AuthTransactionStore.IsSecret(proof))
                    return Results.Json(Response.BadRequest("The passkey request expired. Start again."), statusCode: 400);
                return await next(invocation);
            });
        }
        return group;
    }
}
