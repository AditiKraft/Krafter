using AditiKraft.Krafter.UI.Web.Infrastructure.Auth;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;

namespace AditiKraft.Krafter.Tests.Auth;

public sealed class PasskeyBrowserBindingTests
{
    [Theory]
    [InlineData("/api/passkeys/registration-options", "/api/passkeys/register")]
    [InlineData("/api/passkeys/login-options/", "/api/passkeys/login")]
    public async Task OptionsBindCompletionToTheHostOnlyCookie(string begin, string finish)
    {
        var middleware = new PasskeyBrowserMiddleware(_ => Task.CompletedTask);
        HttpContext options = Request(begin);
        await middleware.InvokeAsync(options);
        var cookie = SetCookieHeaderValue.Parse(Assert.Single(options.Response.Headers.SetCookie)!);
        Assert.Equal("__Host-Krafter.Passkey", cookie.Name.ToString());
        Assert.True(cookie.HttpOnly && cookie.Secure);
        Assert.Equal(Microsoft.Net.Http.Headers.SameSiteMode.Strict, cookie.SameSite);
        Assert.Equal("/", cookie.Path.ToString());
        Assert.False(cookie.Domain.HasValue);
        string proof = cookie.Value.ToString();
        Assert.Equal(64, proof.Length);
        Assert.Equal(proof, options.Request.Headers["X-Krafter-Passkey-Browser"].ToString());

        HttpContext completion = Request(finish);
        completion.Request.Headers.Cookie = $"{cookie.Name}={proof}";
        completion.Request.Headers["X-Krafter-Passkey-Browser"] = "spoofed";
        await middleware.InvokeAsync(completion);
        Assert.Equal(proof, completion.Request.Headers["X-Krafter-Passkey-Browser"].ToString());
        Assert.False(completion.Response.Headers.ContainsKey(HeaderNames.SetCookie));

        HttpContext otherBrowser = Request(finish);
        otherBrowser.Request.Headers["X-Krafter-Passkey-Browser"] = proof;
        await middleware.InvokeAsync(otherBrowser);
        Assert.False(otherBrowser.Request.Headers.ContainsKey("X-Krafter-Passkey-Browser"));
        Assert.False(otherBrowser.Response.Headers.ContainsKey(HeaderNames.SetCookie));
    }

    [Theory]
    [InlineData("https://other.example", "1")]
    [InlineData("https://ui.example", "")]
    public async Task InvalidPostIsRejectedBeforeIssuingACookie(string origin, string marker)
    {
        using ServiceProvider services = new ServiceCollection().AddOptions().BuildServiceProvider();
        HttpContext context = Request("/api/passkeys/login-options");
        context.RequestServices = services;
        context.Request.Headers.Origin = origin;
        context.Request.Headers["X-Krafter-Mfa"] = marker;
        await new PasskeyBrowserMiddleware(_ => throw new InvalidOperationException()).InvokeAsync(context);
        Assert.Equal(403, context.Response.StatusCode);
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
        Assert.False(context.Response.Headers.ContainsKey(HeaderNames.SetCookie));
    }

    private static HttpContext Request(string path)
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("ui.example");
        context.Request.Path = path;
        context.Request.Method = "POST";
        context.Request.Headers["X-Krafter-Mfa"] = "1";
        return context;
    }
}
