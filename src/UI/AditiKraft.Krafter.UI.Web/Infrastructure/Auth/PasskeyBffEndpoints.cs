using AditiKraft.Krafter.Contracts.Common;
using AditiKraft.Krafter.UI.Web.Client.Features.Auth;

namespace AditiKraft.Krafter.UI.Web.Infrastructure.Auth;

public static class PasskeyBffEndpoints
{
    public static void MapPasskeyBffEndpoints(this WebApplication app)
    {
        RouteGroupBuilder group = app.MapGroup($"/{ApiRoutes.ApiPrefix}/{ApiRoutes.Passkeys}");
        group.MapPost("/login-options", (HttpContext context, IPasskeyLoginApi api, CancellationToken ct) =>
            ForwardAsync(() => api.LoginOptionsAsync(BrowserProof(context), ct), ct)).AllowAnonymous();
        group.MapPost("/login", (PasskeyLoginRequest request, HttpContext context, IPasskeyLoginApi api, CancellationToken ct) =>
            ForwardAsync(() => api.LoginAsync(request, BrowserProof(context), ct), ct)).AllowAnonymous();

        RouteGroupBuilder account = group.MapGroup("").RequireAuthorization();
        account.MapGet("/", (IPasskeyApi api, CancellationToken ct) => ForwardAsync(() => api.ListAsync(ct), ct));
        account.MapPost("/registration-options", (TwoFactorManagementRequest request, HttpContext context, IPasskeyApi api, CancellationToken ct) =>
            ForwardAsync(() => api.RegistrationOptionsAsync(request, BrowserProof(context), ct), ct));
        account.MapPost("/register", (PasskeyRegistrationRequest request, HttpContext context, IPasskeyApi api, CancellationToken ct) =>
            ForwardAsync(() => api.RegisterAsync(request, BrowserProof(context), ct), ct));
        account.MapPost("/rename", (RenamePasskeyRequest request, IPasskeyApi api, CancellationToken ct) =>
            ForwardAsync(() => api.RenameAsync(request, ct), ct));
        account.MapPost("/delete", (DeletePasskeyRequest request, IPasskeyApi api, CancellationToken ct) =>
            ForwardAsync(() => api.DeleteAsync(request, ct), ct));
    }

    private static string? BrowserProof(HttpContext context) =>
        context.Request.Headers[PasskeyBrowserMiddleware.BrowserHeader].FirstOrDefault();

    private static async Task<IResult> ForwardAsync<T>(Func<Task<Response<T>>> call, CancellationToken ct)
    {
        Response<T> result = await ServerAuthApiErrors.CallAsync(call, ct);
        return Results.Json(result, statusCode: result.StatusCode);
    }

    private static async Task<IResult> ForwardAsync(Func<Task<Response>> call, CancellationToken ct)
    {
        Response result = await ServerAuthApiErrors.CallAsync(call, ct);
        return Results.Json(result, statusCode: result.StatusCode);
    }
}
