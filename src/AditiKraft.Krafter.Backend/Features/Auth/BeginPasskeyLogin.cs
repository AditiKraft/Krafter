using AditiKraft.Krafter.Backend.Features.Auth.Common;
using AditiKraft.Krafter.Backend.Web;
using AditiKraft.Krafter.Contracts.Common.Models;
using AditiKraft.Krafter.Contracts.Contracts.Auth;

namespace AditiKraft.Krafter.Backend.Features.Auth;

public sealed class BeginPasskeyLogin
{
    internal sealed class Handler(PasskeyCeremonies ceremonies) : IScopedHandler
    {
        public async Task<Response<PasskeyOptionsResponse>> BeginAsync(string browserProof, CancellationToken cancellationToken)
        {
            var options = await ceremonies.BeginLoginAsync(browserProof, cancellationToken);
            return Response<PasskeyOptionsResponse>.Success(new(options.CeremonyId, options.OptionsJson));
        }
    }

    public sealed class Route : IRouteRegistrar
    {
        public void MapRoute(IEndpointRouteBuilder endpoints)
        {
            endpoints.MapPasskeyGroup(requireBrowserProof: true).MapPost("/login-options", async (
                HttpContext context, Handler handler, CancellationToken cancellationToken) =>
            {
                var result = await handler.BeginAsync(context.Request.Headers[PasskeyEndpoints.BrowserHeader].ToString(), cancellationToken);
                return Results.Json(result, statusCode: result.StatusCode);
            }).AllowAnonymous().Produces<Response<PasskeyOptionsResponse>>();
        }
    }
}
