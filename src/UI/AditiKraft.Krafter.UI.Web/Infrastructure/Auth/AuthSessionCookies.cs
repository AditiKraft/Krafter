namespace AditiKraft.Krafter.UI.Web.Infrastructure.Auth;

// Only a completed sign-in changes the active session. An SSR refresh can arrive after a
// logout or a different sign-in, so its Set-Cookie headers must address only its own session.
internal static class AuthSessionCookies
{
    private const string ActiveSession = "krafterSession";
    private static readonly string[] CredentialNames =
    [
        StorageConstants.Local.AuthToken, StorageConstants.Local.RefreshToken,
        StorageConstants.Local.AuthTokenExpiryDate, StorageConstants.Local.RefreshTokenExpiryDate
    ];

    private static Guid? SessionId(HttpRequest request) =>
        Guid.TryParseExact(request.Cookies[ActiveSession], "N", out Guid id) ? id : null;

    private static string Name(string key, Guid? id) => id is null ? key : $"{key}.{id:N}";

    public static string? Read(HttpRequest request, string key) =>
        request.Cookies[Name(key, SessionId(request))];

    public static void Write(HttpContext context, TokenResponse tokens)
    {
        Guid? id = AuthTokenService.GetSessionId(tokens.Token);
        if (AuthCookieMiddleware.IsSignIn(context.Request))
        {
            if (id.HasValue)
            {
                ClearCredentials(context);
                // The selector contains no proof and must outlive sliding refresh expiry.
                context.Response.Cookies.Append(ActiveSession, id.Value.ToString("N"), Options(DateTimeOffset.MaxValue));
            }
            else if (context.Request.Cookies.ContainsKey(ActiveSession))
            {
                Clear(context);
            }
        }
        else if (id != SessionId(context.Request))
        {
            // A caller presenting a different session's credentials cannot change the active cookie set.
            return;
        }

        CookieOptions credentials = Options(tokens.RefreshTokenExpiryTime);
        context.Response.Cookies.Append(Name(StorageConstants.Local.AuthToken, id), tokens.Token, credentials);
        context.Response.Cookies.Append(Name(StorageConstants.Local.RefreshToken, id), tokens.RefreshToken, credentials);
        context.Response.Cookies.Append(Name(StorageConstants.Local.AuthTokenExpiryDate, id),
            tokens.TokenExpiryTime.Ticks.ToString(), Options(null));
        context.Response.Cookies.Append(Name(StorageConstants.Local.RefreshTokenExpiryDate, id),
            tokens.RefreshTokenExpiryTime.Ticks.ToString(), Options(null));
    }

    public static void Clear(HttpContext context)
    {
        ClearCredentials(context);
        context.Response.Cookies.Delete(StorageConstants.Local.Permissions);
        if (context.Request.Cookies.ContainsKey(ActiveSession))
            context.Response.Cookies.Delete(ActiveSession);
    }

    private static void ClearCredentials(HttpContext context)
    {
        // Remove legacy cookies and any orphaned rotation received after an earlier logout.
        foreach (string key in CredentialNames)
        {
            context.Response.Cookies.Delete(key);
            foreach (string name in context.Request.Cookies.Keys)
            {
                if (name.StartsWith(key + ".", StringComparison.Ordinal) &&
                    Guid.TryParseExact(name.AsSpan(key.Length + 1), "N", out _))
                    context.Response.Cookies.Delete(name);
            }
        }
    }

    private static CookieOptions Options(DateTimeOffset? expires) =>
        new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Expires = expires };
}
