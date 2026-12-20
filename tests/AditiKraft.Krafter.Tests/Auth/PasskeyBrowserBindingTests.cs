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
    [InlineData("/api/passkeys/login-options", "/api/passkeys/login")]
    [InlineData("/api/passkeys/registration-options", "/api/passkeys/register")]
    public async Task ConcurrentFirstPromptsUseIndependentCookiesAsync(string begin, string finish)
    {
        var middleware = new PasskeyBrowserMiddleware(_ => Task.CompletedTask);
        const string tabHeader = "X-Krafter-Passkey-Tab";
        string first = Guid.NewGuid().ToString("N");
        string second = Guid.NewGuid().ToString("N");

        async Task<SetCookieHeaderValue> StartAsync(string tab)
        {
            HttpContext request = Request(begin);
            request.Request.Headers[tabHeader] = tab;
            await middleware.InvokeAsync(request);
            return SetCookieHeaderValue.Parse(Assert.Single(request.Response.Headers.SetCookie)!);
        }

        // Neither request has a cookie yet. Both responses reach the same browser cookie jar.
        var left = await StartAsync(first);
        var right = await StartAsync(second);
        Assert.NotEqual(left.Name, right.Name);
        Assert.NotEqual(left.Value, right.Value);
        Assert.True(left.MaxAge >= TimeSpan.FromMinutes(5));
        string cookies = $"{left.Name}={left.Value}; {right.Name}={right.Value}";
        foreach (var (tab, cookie) in new[] { (first, left), (second, right) })
        {
            HttpContext completion = Request(finish);
            completion.Request.Headers[tabHeader] = tab;
            completion.Request.Headers.Cookie = cookies;
            await middleware.InvokeAsync(completion);
            Assert.Equal(cookie.Value.ToString(), completion.Request.Headers["X-Krafter-Passkey-Browser"].ToString());
        }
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
