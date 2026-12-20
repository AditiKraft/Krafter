using System.Security.Cryptography;
using AditiKraft.Krafter.Contracts.Common;

namespace AditiKraft.Krafter.UI.Web.Infrastructure.Auth;

public sealed class PasskeyBrowserMiddleware(RequestDelegate next)
{
    internal const string BrowserHeader = "X-Krafter-Passkey-Browser";
    private const string CookieName = "__Host-Krafter.Passkey";
    private const string Prefix = "/" + ApiRoutes.ApiPrefix + "/" + ApiRoutes.Passkeys;

    public async Task InvokeAsync(HttpContext context)
    {
        HttpRequest request = context.Request;
        if (!request.Path.StartsWithSegments(Prefix, out PathString operation))
        {
            await next(context);
            return;
        }

        context.Response.Headers.CacheControl = "no-store";
        if (HttpMethods.IsPost(request.Method))
        {
            string origin = request.Headers.Origin.ToString();
            if (request.Headers["X-Krafter-Mfa"] != "1" ||
                (origin.Length > 0 && !string.Equals(origin, $"{request.Scheme}://{request.Host}", StringComparison.OrdinalIgnoreCase)))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(Response.Forbidden("Invalid request origin."));
                return;
            }

            // Both UI hosts derive the backend header from the same host-only browser cookie.
            // Always replace any value supplied by the caller before forwarding the request.
            request.Headers.Remove(BrowserHeader);
            // The tab ID only selects a cookie. The proof always comes from the server.
            string cookieName = Guid.TryParseExact(request.Headers["X-Krafter-Passkey-Tab"].ToString(), "N", out Guid tab)
                ? $"{CookieName}.{tab:N}" : CookieName;
            string? proof = request.Cookies[cookieName];
            if (proof is not { Length: 64 } || !proof.All(char.IsAsciiHexDigit))
            {
                proof = null;
            }
            var path = new PathString(operation.Value?.TrimEnd('/'));
            bool starting = path == "/login-options" || path == "/registration-options";
            if (starting)
            {
                proof ??= Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                context.Response.Cookies.Append(cookieName, proof, new CookieOptions
                {
                    HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/", IsEssential = true,
                    MaxAge = TimeSpan.FromMinutes(6)
                });
            }
            if (proof is not null && (starting || path == "/login" || path == "/register"))
            {
                request.Headers[BrowserHeader] = proof;
            }
        }

        await next(context);
    }
}
