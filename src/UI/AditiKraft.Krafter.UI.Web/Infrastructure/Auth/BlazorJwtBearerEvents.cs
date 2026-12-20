using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using AditiKraft.Krafter.Contracts.Common.Auth;
using AditiKraft.Krafter.Contracts.Common.Models;
using AditiKraft.Krafter.Contracts.Common;
using AditiKraft.Krafter.UI.Web.Client.Common.Constants;
using AditiKraft.Krafter.UI.Web.Client.Features.Auth;
using AditiKraft.Krafter.UI.Web.Client.Infrastructure.Auth;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.JsonWebTokens;

namespace AditiKraft.Krafter.UI.Web.Infrastructure.Auth;

/// <summary>
/// Determines how the Blazor host is deployed, affecting JWT challenge/forbidden behavior.
/// </summary>
public enum BlazorHostingMode
{
    /// <summary>
    /// UI runs as a separate process. API challenges return JSON; page challenges redirect to login.
    /// </summary>
    SplitHost,

    /// <summary>
    /// UI and backend API share a process. OnChallenge returns 401 JSON for /api/* requests,
    /// redirects to login for browser requests.
    /// </summary>
    SingleHost
}

/// <summary>
/// Unified JWT bearer events for Blazor server-side rendering.
/// Handles cookie-based token reading, proactive token refresh, permission claim enrichment,
/// and hosting-mode-aware challenge/forbidden responses.
/// </summary>
public class BlazorJwtBearerEvents(BlazorHostingMode hostingMode,
    Func<TokenValidatedContext, Task<bool>>? validateLocalSession = null) : JwtBearerEvents
{
    private static readonly object SessionValidationUnavailable = new();
    private static readonly string[] AuthEndpointSegments =
    [
        $"/{ApiRoutes.ApiPrefix}/{ApiRoutes.TwoFactor}",
        $"/{ApiRoutes.ApiPrefix}/{ApiRoutes.Passkeys}",
        $"/{ApiRoutes.ApiPrefix}/{ApiRoutes.Tokens}/{RouteSegment.Refresh}",
        $"/{ApiRoutes.ApiPrefix}/{ApiRoutes.Tokens}",
        $"/{ApiRoutes.ApiPrefix}/{ApiRoutes.ExternalAuth}/{RouteSegment.Google}",
        $"/{ApiRoutes.ApiPrefix}/{ApiRoutes.Tokens}/{RouteSegment.Current}",
        $"/{ApiRoutes.ApiPrefix}/{ApiRoutes.Tokens}/{RouteSegment.Logout}"
    ];

    /// <summary>
    /// Reads JWT from cookies (for SSR), handles SignalR query string tokens,
    /// and proactively refreshes expired tokens before validation.
    /// </summary>
    public override async Task MessageReceived(MessageReceivedContext context)
    {
        // SignalR query string token (needed for single-host; harmless for split-host)
        string? accessToken = context.Request.Query["access_token"];
        if (!string.IsNullOrEmpty(accessToken) &&
            context.HttpContext.Request.Path.StartsWithSegments($"/{ApiRoutes.ApiPrefix}/RealtimeHub"))
        {
            context.Token = accessToken;
            return;
        }

        string? cookieToken = AuthSessionCookies.Read(context.Request, StorageConstants.Local.AuthToken);

        // Skip refresh logic for auth endpoints — just pass the cookie token through
        if (IsAuthEndpoint(context.Request.Path))
        {
            context.Token = cookieToken;
            return;
        }

        // Proactive token refresh for expired tokens during SSR/prerendering
        string? refreshToken = AuthSessionCookies.Read(context.Request, StorageConstants.Local.RefreshToken);
        if (!string.IsNullOrEmpty(cookieToken) && AuthTokenService.NeedsRefresh(cookieToken) &&
            !string.IsNullOrWhiteSpace(refreshToken))
        {
            ILogger<BlazorJwtBearerEvents> logger =
                context.HttpContext.RequestServices.GetRequiredService<ILogger<BlazorJwtBearerEvents>>();
            AuthTokenService tokenService =
                context.HttpContext.RequestServices.GetRequiredService<AuthTokenService>();

            logger.LogInformation("Token expired in OnMessageReceived, attempting refresh...");

            try
            {
                if (await tokenService.RefreshAsync(context.HttpContext.RequestAborted))
                {
                    IAuthStorageService storage = context.HttpContext.RequestServices
                        .GetRequiredService<IAuthStorageService>();
                    cookieToken = await storage.GetCachedAuthTokenAsync();
                    logger.LogInformation("Token refreshed successfully in OnMessageReceived");
                }
                else
                {
                    logger.LogWarning("Token refresh failed or returned no data");
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error during proactive token refresh in OnMessageReceived");
            }
        }

        context.Token = cookieToken;
    }

    /// <summary>
    /// Enriches the validated identity with permission claims from the refresh response
    /// or from the server-side permission cache.
    /// </summary>
    public override async Task TokenValidated(TokenValidatedContext context)
    {
        if (context.Principal?.Identity is not ClaimsIdentity claimsIdentity)
        {
            return;
        }

        string? verifiedToken = context.SecurityToken switch
        {
            JsonWebToken jwt => jwt.EncodedToken,
            JwtSecurityToken jwt => jwt.RawData,
            _ => null
        };

        if (hostingMode == BlazorHostingMode.SingleHost)
        {
            // Use the backend's already resolved tenant and principal, including internal API requests.
            if (validateLocalSession is null || !await validateLocalSession(context))
            { context.Fail("Session revoked."); return; }
        }
        else
        {
            // Validate the exact token that passed JWT verification, regardless of cookie/header/query transport.
            if (string.IsNullOrEmpty(verifiedToken)) { context.Fail("Session validation failed."); return; }
            try
            {
                IAuthApi api = context.HttpContext.RequestServices.GetRequiredService<IAuthApi>();
                Response<bool> result = await ServerAuthApiErrors.CallAsync(() =>
                    api.ValidateSessionAsync($"Bearer {verifiedToken}", context.HttpContext.RequestAborted), context.HttpContext.RequestAborted);
                if (result.IsError && result.StatusCode != StatusCodes.Status401Unauthorized)
                {
                    context.HttpContext.Items[SessionValidationUnavailable] = true;
                    context.Fail("Session validation is unavailable.");
                    return;
                }
                if (result.IsError || !result.Data) { context.Fail("Session revoked."); return; }
            }
            catch (Exception ex) when (ex is Refit.ApiException or HttpRequestException)
            {
                context.HttpContext.Items[SessionValidationUnavailable] = true;
                context.Fail("Session validation is unavailable.");
                return;
            }
        }

        // Cookie/cache permission state must belong to the exact token that was verified above.
        // Header/query clients otherwise use backend authorization's database lookup for this principal.
        IAuthStorageService localStorage = context.HttpContext.RequestServices.GetRequiredService<IAuthStorageService>();
        string? storageToken = await localStorage.GetCachedAuthTokenAsync();
        if (string.IsNullOrEmpty(verifiedToken) || !string.Equals(storageToken, verifiedToken, StringComparison.Ordinal))
            return;

        // Fresh permissions from a just-completed token refresh (stored in HttpContext.Items)
        if (context.HttpContext.Items.TryGetValue(StorageConstants.Local.Permissions,
                out object? freshPermissions) &&
            freshPermissions is List<string> permissionsFromRefresh)
        {
            AddPermissionClaims(claimsIdentity, permissionsFromRefresh);
            return;
        }

        // Fall back to cached permissions
        ICollection<string>? cachedPermissions = await localStorage.GetCachedPermissionsAsync();
        if (cachedPermissions is { Count: > 0 })
        {
            AddPermissionClaims(claimsIdentity, cachedPermissions);
        }
    }

    /// <summary>
    /// Both modes return JSON for API requests and redirect browser page requests to login.
    /// SingleHost: returns 401 JSON for API requests, redirects for browser requests.
    /// </summary>
    public override Task Challenge(JwtBearerChallengeContext context)
    {
        context.HandleResponse();
        if (context.Response.HasStarted)
        {
            return Task.CompletedTask;
        }

        if (IsApiRequest(context.Request))
        {
            PreventCurrentTokenCaching(context.HttpContext);
            if (context.HttpContext.Items.ContainsKey(SessionValidationUnavailable))
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                return context.Response.WriteAsJsonAsync(new { message = ServerAuthApiErrors.UnavailableMessage });
            }
            context.Response.StatusCode = 401;
            context.Response.ContentType = "application/json";
            return context.Response.WriteAsJsonAsync(new { message = "Authentication Failed." });
        }

        context.Response.Redirect("/login?ReturnUrl=" +
                                  Uri.EscapeDataString(context.Request.Path + context.Request.QueryString));
        return Task.CompletedTask;
    }

    /// <summary>
    /// Both modes return JSON 403 for API requests.
    /// SingleHost: returns 403 JSON for API requests, default behavior for browser requests.
    /// </summary>
    public override Task Forbidden(ForbiddenContext context)
    {
        if (context.Response.HasStarted)
        {
            return Task.CompletedTask;
        }

        if (IsApiRequest(context.Request))
        {
            PreventCurrentTokenCaching(context.HttpContext);
            context.Response.StatusCode = 403;
            context.Response.ContentType = "application/json";
            return context.Response.WriteAsJsonAsync(
                new { message = "You are not authorized to access this resource." });
        }

        return Task.CompletedTask;
    }

    private static bool IsAuthEndpoint(PathString path) =>
        AuthEndpointSegments.Any(segment => path.StartsWithSegments(segment));

    private static void PreventCurrentTokenCaching(HttpContext context)
    {
        if (string.Equals(context.Request.Path.Value?.TrimEnd('/'),
            $"/{ApiRoutes.ApiPrefix}/{ApiRoutes.Tokens}/{RouteSegment.Current}", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.Headers.CacheControl = "no-store";
        }
    }

    private static bool IsApiRequest(HttpRequest request) =>
        request.Path.StartsWithSegments($"/{ApiRoutes.ApiPrefix}") ||
        request.Headers.Accept.Any(a => a != null && a.Contains("application/json"));

    private static void AddPermissionClaims(ClaimsIdentity identity, IEnumerable<string> permissions)
    {
        foreach (string permission in permissions)
        {
            if (!string.IsNullOrWhiteSpace(permission) &&
                !identity.HasClaim(AppClaimTypes.Permission, permission))
            {
                identity.AddClaim(new Claim(AppClaimTypes.Permission, permission));
            }
        }
    }
}
