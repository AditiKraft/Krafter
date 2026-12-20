using System.Security.Claims;
using System.Text.Json;
using AditiKraft.Krafter.Contracts.Common;
using AditiKraft.Krafter.Contracts.Common.Models;
using AditiKraft.Krafter.Contracts.Contracts.Auth;
using AditiKraft.Krafter.UI.Web.Client.Features.Auth;
using AditiKraft.Krafter.UI.Web.Client.Infrastructure.Auth;
using AditiKraft.Krafter.UI.Web.Client.Infrastructure.Services;
using Blazored.SessionStorage;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Radzen;
using Radzen.Blazor;

namespace AditiKraft.Krafter.Tests.Auth;

public sealed class LoginFailureRenderingTests
{
    [Fact]
    public async Task OpenPasskeyPromptClearsPasswordAndSuppressesAQueuedSessionRedirect()
    {
        await using var page = new LoginPage("", "/users", authenticated: true);
        var finish = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        page.Browser.PasskeysSupported = true;
        page.Browser.Prompt = () => finish.Task;
        await page.RenderAsync();
        await page.RunAsync(async () =>
        {
            page.Form.Data.Password = "unfinished-password";
            Task click = page.PasskeyButton.Click.InvokeAsync(new MouseEventArgs());
            try
            {
                Assert.Equal(1, page.Browser.Prompts);
                Assert.Empty(page.Form.Data.Password);
                Assert.True(page.PasskeyButton.Disabled);
                Assert.True(page.GoogleButton.Disabled);
                await page.GoogleButton.Click.InvokeAsync(new MouseEventArgs());
                await page.Form.Submit.InvokeAsync(page.Form.Data);
                Assert.Equal(0, page.Browser.NonceWrites);
                Assert.Equal(0, page.Authentication.PasswordExchanges);
                await ((IHandleAfterRender)page.Component).OnAfterRenderAsync();
                Assert.Null(page.Navigation.Target);
            }
            finally
            {
                finish.TrySetResult("""{"error":"The passkey request was canceled."}""");
                await click.WaitAsync(TimeSpan.FromSeconds(5));
            }
            Assert.Contains("The passkey request was canceled.", page.Root.ToHtmlString());
            Assert.False(page.PasskeyButton.Disabled);
            Assert.Null(page.Navigation.Target);
        });
    }

    [Fact]
    public async Task LeavingLoginCancelsTheActivePasskeyPromptWithoutStartingAnExchange()
    {
        await using var page = new LoginPage("", "/users", authenticated: false);
        var finish = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        page.Browser.PasskeysSupported = true;
        page.Browser.Prompt = () => finish.Task;
        await page.RenderAsync();

        await page.RunAsync(async () =>
        {
            Task click = page.PasskeyButton.Click.InvokeAsync(new MouseEventArgs());
            try
            {
                Assert.NotNull(page.Browser.PromptOwner);
                await page.DisposeRendererAsync();
                await click.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(page.Browser.PromptOwner, page.Browser.CanceledOwner);
                Assert.Equal(0, page.Authentication.PasskeyExchanges);
                Assert.Null(page.Navigation.Target);
            }
            finally
            {
                finish.TrySetResult("""{"credentialJson":"{}"}""");
            }
        });
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"credentialJson\":\"[]\"}")]
    [InlineData("exception")]
    [InlineData("canceled")]
    public async Task MissingOrCanceledPasskeyResultNeverStartsAnExchangeAndAllowsRetry(string response)
    {
        await using var page = new LoginPage("", "/users", authenticated: false);
        page.Browser.PasskeysSupported = true;
        page.Browser.Prompt = () => response switch
        {
            "exception" => throw new InvalidOperationException("private-device-error"),
            "canceled" => throw new OperationCanceledException(),
            _ => Task.FromResult(response)
        };
        await page.RenderAsync();
        await page.RunAsync(async () =>
        {
            page.Form.Data.Password = "unfinished-password";
            await page.PasskeyButton.Click.InvokeAsync(new MouseEventArgs());
            Assert.Empty(page.Form.Data.Password);
            Assert.Equal(0, page.Authentication.PasskeyExchanges);
            Assert.Null(page.Navigation.Target);
            Assert.False(page.PasskeyButton.Disabled);
            Assert.Contains("role=\"alert\"", page.Root.ToHtmlString());
            Assert.DoesNotContain("private-device-error", page.Root.ToHtmlString());

            page.Browser.Prompt = () => Task.FromResult("""{"credentialJson":"{}"}""");
            await page.PasskeyButton.Click.InvokeAsync(new MouseEventArgs());
            Assert.Equal(1, page.Authentication.PasskeyExchanges);
            Assert.Equal("/users", page.Navigation.Target);
        });
    }

    [Theory]
    [InlineData("/account/passkeys?tab=security", false, "/account/passkeys?tab=security")]
    [InlineData("/account/passkeys?tab=security", true, "/account/passkeys?tab=security")]
    [InlineData("/login?ReturnUrl=%2Fusers%3Ffilter%3Dactive", false, "/users?filter=active")]
    [InlineData("/login?ReturnUrl=%2Fusers%3Ffilter%3D%2Flogin%23details", true, "/users?filter=/login#details")]
    [InlineData("/login?ReturnUrl=%2F%2Foutside.example.test", true, "/")]
    [InlineData("/Account/Login", false, "/")]
    public async Task PasskeySignInReturnsToTheRequestedLocalPage(string path, bool requireMfa, string expected)
    {
        await using var page = new LoginPage("https://blue.example.test" + path, authenticated: false);
        page.Browser.PasskeysSupported = true;
        page.Authentication.ChallengeOnLogin = requireMfa;
        await page.RenderAsync();

        await page.RunAsync(async () =>
        {
            await page.PasskeyButton.Click.InvokeAsync(new MouseEventArgs());
            Assert.Equal(1, page.Authentication.PasskeyExchanges);
            if (requireMfa)
            {
                Assert.Null(page.Navigation.Target);
                Assert.DoesNotContain("Sign in with a passkey", page.Root.ToHtmlString());
                TwoFactorRequest request = page.VerificationForm.Data;
                request.Code = "123456";
                await page.VerificationForm.Submit.InvokeAsync(request);
            }
            Assert.Equal(expected, page.Navigation.Target);
        });
    }

    [Fact]
    public async Task UnsupportedBrowserKeepsTheSignInFormAvailable()
    {
        await using var page = new LoginPage("", "/users", authenticated: false);
        await page.RenderAsync();
        await page.RunAsync(async () =>
        {
            await page.PasskeyButton.Click.InvokeAsync(new MouseEventArgs());
            string html = page.Root.ToHtmlString();
            Assert.Contains("Passkeys need a supported browser and a secure connection.", html);
            Assert.Contains("name=\"Email\"", html);
            Assert.False(page.PasskeyButton.Disabled);
            Assert.Null(page.Navigation.Target);
        });
    }

    [Theory]
    [InlineData(false, "login-with-google-dark.svg")]
    [InlineData(true, "login-with-google-light.svg")]
    public async Task GoogleSignInRendersNamedButtonWithDecorativeThemeAsset(bool darkTheme, string asset)
    {
        await using var page = new LoginPage("", "/users", authenticated: false, darkTheme: darkTheme);
        await page.RenderAsync();
        await page.RunAsync(() =>
        {
            Assert.Equal(ButtonType.Button, page.GoogleButton.ButtonType);
            Assert.True(page.GoogleButton.Click.HasDelegate);
            Assert.False(page.GoogleButton.Disabled);
            Assert.Equal("Sign in with Google", page.GoogleButton.Attributes["aria-label"]);
            Assert.Equal(asset, page.GoogleImage.Path);
            Assert.Equal("", page.GoogleImage.AlternateText);
            Assert.False(page.GoogleImage.Click.HasDelegate);

            // Inspect actual Razor/Radzen output; browser Tab/Enter/Space validation is separate.
            string html = page.Root.ToHtmlString();
            int label = html.IndexOf("aria-label=\"Sign in with Google\"", StringComparison.Ordinal);
            Assert.True(label >= 0);
            int opening = html.LastIndexOf("<button", label, StringComparison.Ordinal);
            int closing = html.IndexOf("</button>", label, StringComparison.Ordinal);
            Assert.True(opening >= 0 && closing > label);
            string buttonHtml = html[opening..closing];
            Assert.Contains("type=\"button\"", buttonHtml);
            Assert.Contains($"src=\"{asset}\"", buttonHtml);
            Assert.Contains("alt=\"\"", buttonHtml);
            Assert.Contains("aria-hidden=\"true\"", buttonHtml);
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GoogleSignInTracksThemeChangesAfterItsInitialRender(bool darkTheme)
    {
        await using var page = new LoginPage("", "/users", authenticated: false, darkTheme: darkTheme);
        await page.RenderAsync();
        await page.RunAsync(async () =>
        {
            RadzenButton button = page.GoogleButton;
            TokenRequest input = page.Component.TokenRequestInput;
            input.Email = "unfinished@example.test";

            // Use the real publisher after rendering, as stored preferences and theme controls do.
            foreach (bool nextDarkTheme in new[] { !darkTheme, darkTheme })
            {
                await page.Theme.SetThemePreference(nextDarkTheme
                    ? ThemeManager.ThemePreference.Dark : ThemeManager.ThemePreference.Light);

                string asset = nextDarkTheme ? "login-with-google-light.svg" : "login-with-google-dark.svg";
                Assert.Equal(asset, page.GoogleImage.Path);
                Assert.Contains($"src=\"{asset}\"", page.Root.ToHtmlString());
                Assert.Contains("value=\"unfinished@example.test\"", page.Root.ToHtmlString());
                Assert.Same(button, page.GoogleButton);
                Assert.Same(input, page.Component.TokenRequestInput);
                Assert.Equal("unfinished@example.test", input.Email);
                Assert.Null(page.Navigation.Target);
            }
        });
    }

    [Fact]
    public async Task ThemeChangesAfterLoginDisposalDoNotRenderOrNavigate()
    {
        await using var page = new LoginPage("", "/users", authenticated: false);
        await page.RenderAsync();
        await page.DisposeRendererAsync();

        await page.Theme.SetThemePreference(ThemeManager.ThemePreference.Dark);
        await page.Theme.SetThemePreference(ThemeManager.ThemePreference.Light);

        Assert.Null(page.Navigation.Target);
    }

    [Theory]
    [InlineData("google-auth-failed", "Unable to sign in with Google. Please try again.")]
    [InlineData("invalid-google-state", "Google sign-in expired or could not be verified. Please try again.")]
    public async Task KnownOAuthErrorsRemainVisibleEvenWithAnExistingSession(string error, string message)
    {
        await using var page = new LoginPage(error, "/account/two-factor?tab=codes#help", authenticated: true);
        await page.RenderAsync();

        await page.RunAsync(async () =>
        {
            // Static rendering omits this callback. Exercise the actual redirect decision as hydration does.
            await ((IHandleAfterRender)page.Component).OnAfterRenderAsync();
            Assert.Contains("role=\"alert\"", page.Root.ToHtmlString());
            Assert.Contains(message, page.Root.ToHtmlString());
            Assert.Null(page.Navigation.Target);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnExistingSessionKeepsAnotherAccountsChallengeUntilVerificationOrCancellation(bool cancel)
    {
        await using var page = new LoginPage("", "/account/two-factor?tab=codes#help", authenticated: true);
        page.Authentication.PendingChallenge = new("account-b-challenge", DateTimeOffset.UtcNow.AddMinutes(5));
        await page.RenderAsync();

        await page.RunAsync(async () =>
        {
            await ((IHandleAfterRender)page.Component).OnAfterRenderAsync();
            Assert.Null(page.Navigation.Target);
            Assert.Contains("Two-factor verification", page.Root.ToHtmlString());
            Assert.Contains("name=\"VerificationCode\"", page.Root.ToHtmlString());
            Assert.DoesNotContain("name=\"Email\"", page.Root.ToHtmlString());

            if (cancel)
            {
                await page.CancelVerificationButton.Click.InvokeAsync(new MouseEventArgs());
                await ((IHandleAfterRender)page.Component).OnAfterRenderAsync();
                Assert.Null(page.Navigation.Target);
                Assert.Contains("name=\"Email\"", page.Root.ToHtmlString());
                Assert.DoesNotContain("Two-factor verification", page.Root.ToHtmlString());
            }
            else
            {
                TwoFactorRequest request = page.VerificationForm.Data;
                request.Code = "test-recovery-code";
                request.UseRecoveryCode = true;
                await page.VerificationForm.Submit.InvokeAsync(request);
                Assert.Equal("test-recovery-code", page.Authentication.VerifiedCode);
                Assert.True(page.Authentication.VerifiedWithRecoveryCode);
                Assert.Empty(request.Code);
                Assert.False(request.UseRecoveryCode);
                Assert.Equal("/account/two-factor?tab=codes#help", page.Navigation.Target);
            }
            Assert.Null(page.Authentication.PendingChallenge);
        });
    }

    [Fact]
    public async Task CancelingPasswordMfaReturnsToTheFormWithAnEmptyPassword()
    {
        await using var page = new LoginPage("", "/users", authenticated: false);
        page.Authentication.ChallengeOnLogin = true;
        await page.RenderAsync();
        await page.RunAsync(async () =>
        {
            TokenRequest input = page.Form.Data;
            input.Email = "alice@example.test";
            input.Password = "accepted-password";
            await page.Form.Submit.InvokeAsync(input);
            Assert.Empty(input.Password);
            TwoFactorRequest verification = page.VerificationForm.Data;
            verification.UseRecoveryCode = true;
            verification.Code = "unsent-recovery-code";
            await page.CancelVerificationButton.Click.InvokeAsync(new MouseEventArgs());
            Assert.Empty(verification.Code);
            Assert.False(verification.UseRecoveryCode);
            Assert.Equal("alice@example.test", page.Component.TokenRequestInput.Email);
            Assert.Empty(page.Component.TokenRequestInput.Password);
        });
    }

    [Fact]
    public async Task ACurrentHandoffFailureRemainsVisibleEvenWithAnExistingSession()
    {
        const string message = "Unable to complete authentication. Please try again.";
        await using var page = new LoginPage("", "/users", authenticated: true);
        page.Authentication.ErrorMessage = message;
        await page.RenderAsync();

        await page.RunAsync(async () =>
        {
            await ((IHandleAfterRender)page.Component).OnAfterRenderAsync();
            Assert.Contains("role=\"alert\"", page.Root.ToHtmlString());
            Assert.Contains(message, page.Root.ToHtmlString());
            Assert.Contains("name=\"Email\"", page.Root.ToHtmlString());
            Assert.Null(page.Navigation.Target);
        });
    }

    [Theory]
    [InlineData(null, "/")]
    [InlineData("", "/")]
    [InlineData("/", "/")]
    [InlineData("/users", "/users")]
    [InlineData("/users?filter=active#details", "/users?filter=active#details")]
    [InlineData("/users?filter=/login#details", "/users?filter=/login#details")]
    [InlineData("/users#link=/Account/Login", "/users#link=/Account/Login")]
    [InlineData("/account/two-factor?tab=codes#help", "/account/two-factor?tab=codes#help")]
    [InlineData("/users?query=line%0Abreak", "/users?query=line%0Abreak")]
    [InlineData("https://redirect.invalid/after-login", "/")]
    [InlineData("//redirect.invalid/after-login", "/")]
    [InlineData("/\\redirect.invalid/after-login", "/")]
    [InlineData("/LOGIN?ReturnUrl=/users", "/")]
    [InlineData("/Account/Login", "/")]
    [InlineData("/Account/Login?ReturnUrl=/users", "/")]
    [InlineData("/google-complete#handoff=ignored", "/")]
    public async Task AllLoginCompletionPathsUseOnlySafeLocalTargets(string? returnUrl, string expected)
    {
        await using var password = new LoginPage("", returnUrl, authenticated: false);
        await password.RenderAsync();
        await password.RunAsync(() => password.Form.Submit.InvokeAsync(password.Form.Data));
        Assert.Equal(expected, password.Navigation.Target);

        await using var mfa = new LoginPage("", returnUrl, authenticated: false);
        mfa.Authentication.PendingChallenge = new("challenge", DateTimeOffset.UtcNow.AddMinutes(5));
        await mfa.RenderAsync();
        await mfa.RunAsync(() => mfa.VerificationForm.Submit.InvokeAsync(mfa.VerificationForm.Data));
        Assert.Equal(expected, mfa.Navigation.Target);

        await using var signedIn = new LoginPage("", returnUrl, authenticated: true);
        await signedIn.RenderAsync();
        await signedIn.RunAsync(() => ((IHandleAfterRender)signedIn.Component).OnAfterRenderAsync());
        Assert.Equal(expected, signedIn.Navigation.Target);
        Assert.False(signedIn.Navigation.ForceLoad);
    }

    [Theory]
    [InlineData("/%09/redirect.invalid/after-login")]
    [InlineData("/%0a/redirect.invalid/after-login")]
    [InlineData("/%0d/redirect.invalid/after-login")]
    [InlineData("/users?query=%00value")]
    [InlineData("/users#%7Fvalue")]
    public async Task QueryDecodedControlsCannotChangeThePostLoginOrigin(string encoded)
    {
        string decoded = Uri.UnescapeDataString(encoded);
        Assert.Contains(decoded, char.IsControl);
        await AllLoginCompletionPathsUseOnlySafeLocalTargets(decoded, "/");
    }

    [Fact]
    public async Task LoginOnAProtectedRoutePreservesTheQueryAndFragment()
    {
        const string path = "/users?filter=/login#details";
        await using var page = new LoginPage("https://blue.example.test" + path, authenticated: false);
        await page.RenderAsync();
        await page.RunAsync(() => page.Form.Submit.InvokeAsync(page.Form.Data));

        Assert.Equal(path, page.Navigation.Target);
    }

    [Theory]
    [InlineData("private-provider-response")]
    [InlineData("<script>private-provider-response</script>")]
    [InlineData("google-auth-failed:private-provider-response")]
    public async Task UnknownErrorQueryTextIsNeverDisplayed(string error)
    {
        await using var page = new LoginPage(error, "/users", authenticated: false);
        await page.RenderAsync();
        await page.RunAsync(() =>
        {
            string visibleText = System.Text.RegularExpressions.Regex.Replace(page.Root.ToHtmlString(), "<[^>]*>", "");
            Assert.DoesNotContain("private-provider-response", visibleText);
            Assert.DoesNotContain("role=\"alert\"", page.Root.ToHtmlString());
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData("/account/two-factor?tab=codes#help", "/account/two-factor?tab=codes#help")]
    [InlineData("//outside.example.test", "/")]
    [InlineData("/\t/outside.example.test", "/")]
    public async Task RetryingGoogleKeepsTheTenantAndOnlyASafeReturnTarget(string returnUrl, string expected)
    {
        await using var page = new LoginPage("google-auth-failed", returnUrl, authenticated: false);
        await page.RenderAsync();
        await page.RunAsync(() => page.GoogleButton.Click.InvokeAsync(new MouseEventArgs()));

        var start = new Uri(page.Navigation.Target!);
        Assert.Equal("app.example.test", start.Host);
        Assert.Equal("/authentication/google/start", start.AbsolutePath);
        var query = QueryHelpers.ParseQuery(start.Query);
        Assert.Equal("https://blue.example.test", query["origin"].ToString());
        Assert.Equal(expected, query["returnUrl"].ToString());
        Assert.True(page.Navigation.ForceLoad);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SavingGoogleNonceBlocksOtherSignInsAndSuppressesStaleRedirects(bool dispose)
    {
        await using var page = new LoginPage("", "/users", authenticated: true);
        var stored = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        page.Browser.NonceWrite = stored.Task;
        page.Browser.PasskeysSupported = true;
        await page.RenderAsync();

        await page.RunAsync(async () =>
        {
            Task click = page.GoogleButton.Click.InvokeAsync(new MouseEventArgs());
            try
            {
                Assert.True(page.GoogleButton.Disabled);
                Assert.True(page.PasskeyButton.Disabled);
                await page.GoogleButton.Click.InvokeAsync(new MouseEventArgs());
                await page.PasskeyButton.Click.InvokeAsync(new MouseEventArgs());
                await page.Form.Submit.InvokeAsync(page.Form.Data);
                await ((IHandleAfterRender)page.Component).OnAfterRenderAsync();

                Assert.Equal(0, page.Browser.Prompts);
                Assert.Equal(1, page.Browser.NonceWrites);
                Assert.Equal(0, page.Authentication.PasswordExchanges);
                Assert.Null(page.Navigation.Target);
                if (dispose) await page.DisposeRendererAsync();
            }
            finally
            {
                stored.TrySetResult();
                await click.WaitAsync(TimeSpan.FromSeconds(5));
            }
        });

        if (dispose)
            Assert.Null(page.Navigation.Target);
        else
            Assert.Equal("/authentication/google/start", new Uri(page.Navigation.Target!).AbsolutePath);
    }

    [Fact]
    public async Task APasswordRetryClearsTheOldGoogleErrorAndPreservesItsLocalDestination()
    {
        await using var page = new LoginPage("google-auth-failed", "/account/two-factor?tab=codes#help", authenticated: false);
        await page.RenderAsync();
        await page.RunAsync(() => page.Form.Submit.InvokeAsync(page.Form.Data));

        Assert.Equal("/account/two-factor?tab=codes#help", page.Navigation.Target);
        await page.RunAsync(() =>
        {
            Assert.DoesNotContain("Unable to sign in with Google", page.Root.ToHtmlString());
            return Task.CompletedTask;
        });
    }

    private sealed class LoginPage : IAsyncDisposable
    {
        private readonly ServiceProvider services;
        private readonly HtmlRenderer renderer;
        private readonly Components components;
        private readonly bool authenticated;
        private bool rendererDisposed;
        public Navigation Navigation { get; }
        public CompletedAuthentication Authentication { get; } = new();
        public LoginJavaScript Browser { get; } = new();
        public HtmlRootComponent Root { get; private set; }

        public LoginPage(string error, string? returnUrl, bool authenticated, bool darkTheme = false)
            : this(QueryHelpers.AddQueryString("https://blue.example.test/login",
                new Dictionary<string, string?> { ["error"] = error, ["ReturnUrl"] = returnUrl }), authenticated, darkTheme)
        {
        }

        public LoginPage(string uri, bool authenticated, bool darkTheme = false)
        {
            this.authenticated = authenticated;
            Navigation = new Navigation(uri);
            var registrations = new ServiceCollection();
            registrations.AddLogging();
            registrations.AddSingleton<NavigationManager>(Navigation);
            registrations.AddSupplyValueFromQueryProvider();
            registrations.AddSingleton<IJSRuntime>(Browser);
            registrations.AddSingleton<IPasskeyLoginApi, PasskeyOptionsApi>();
            registrations.AddSingleton<IAuthenticationService>(Authentication);
            registrations.AddSingleton<ThemeService>();
            registrations.AddSingleton<ThemeManager>();
            registrations.AddBlazoredSessionStorage();
            registrations.AddSingleton(new AppUrls { RootUiUrl = "https://app.example.test", TenantBaseDomain = "example.test" });
            registrations.AddSingleton<Components>();
            registrations.AddSingleton<IComponentActivator>(provider => provider.GetRequiredService<Components>());
            services = registrations.BuildServiceProvider();
            services.GetRequiredService<ThemeService>().SetTheme(darkTheme ? "material-dark" : "material");
            components = services.GetRequiredService<Components>();
            renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        }

        public Login Component => components.All.OfType<Login>().Single();
        public ThemeManager Theme => services.GetRequiredService<ThemeManager>();
        public RadzenButton GoogleButton => components.All.OfType<RadzenButton>().Single(button =>
            button.Attributes?.TryGetValue("aria-label", out object? label) == true && Equals(label, "Sign in with Google"));
        public RadzenButton PasskeyButton => components.All.OfType<RadzenButton>().Single(button => button.Text == "Sign in with a passkey");
        public RadzenImage GoogleImage => components.All.OfType<RadzenImage>().Single();
        public RadzenTemplateForm<TokenRequest> Form => components.All.OfType<RadzenTemplateForm<TokenRequest>>().Single();
        public RadzenTemplateForm<TwoFactorRequest> VerificationForm => components.All.OfType<RadzenTemplateForm<TwoFactorRequest>>().Single();
        public RadzenButton CancelVerificationButton => components.All.OfType<RadzenButton>().Single(button => button.Text == "Cancel");
        public Task RunAsync(Func<Task> action) => renderer.Dispatcher.InvokeAsync(action);

        public Task RenderAsync() => RunAsync(async () =>
        {
            var identity = authenticated ? new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "alice")], "test") : new ClaimsIdentity();
            RenderFragment content = builder => { builder.OpenComponent<Login>(0); builder.CloseComponent(); };
            Root = await renderer.RenderComponentAsync<CascadingValue<Task<AuthenticationState>>>(ParameterView.FromDictionary(
                new Dictionary<string, object?>
                {
                    [nameof(CascadingValue<Task<AuthenticationState>>.Value)] = Task.FromResult(new AuthenticationState(new ClaimsPrincipal(identity))),
                    [nameof(CascadingValue<Task<AuthenticationState>>.ChildContent)] = content
                }));
        });

        public async ValueTask DisposeRendererAsync()
        {
            if (rendererDisposed)
                return;
            rendererDisposed = true;
            await renderer.DisposeAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await DisposeRendererAsync();
            await services.DisposeAsync();
        }
    }

    private sealed class Components(IServiceProvider services) : IComponentActivator
    {
        public List<IComponent> All { get; } = [];
        public IComponent CreateInstance(Type type)
        {
            IComponent component;
            if (type == typeof(Login))
            {
                NavigationManager navigation = services.GetRequiredService<NavigationManager>();
                component = new Login(services.GetRequiredService<IAuthenticationService>(), null!, navigation,
                    services.GetRequiredService<ThemeManager>(), services.GetRequiredService<AppUrls>(),
                    services.GetRequiredService<ISessionStorageService>());
            }
            else component = (IComponent)ActivatorUtilities.CreateInstance(services, type);
            All.Add(component);
            return component;
        }
    }

    private sealed class Navigation : NavigationManager
    {
        public string? Target { get; private set; }
        public bool ForceLoad { get; private set; }
        public Navigation(string uri) => Initialize("https://blue.example.test/", uri);
        protected override void NavigateToCore(string uri, bool forceLoad) { Target = uri; ForceLoad = forceLoad; }
    }

    private sealed class CompletedAuthentication : IAuthenticationService
    {
        public TwoFactorChallengeResponse? PendingChallenge { get; set; }
        public string? ErrorMessage { get; set; }
        public string? VerifiedCode { get; private set; }
        public bool VerifiedWithRecoveryCode { get; private set; }
        public event Action<string?>? LoginChange { add { } remove { } }
        public bool ChallengeOnLogin { get; set; }
        public int PasskeyExchanges { get; private set; }
        public int PasswordExchanges { get; private set; }

        public Task<bool> LoginWithPasskeyAsync(PasskeyLoginRequest request)
        {
            PasskeyExchanges++;
            return CompleteLoginAsync();
        }

        public Task<bool> LoginAsync(TokenRequest model)
        {
            PasswordExchanges++;
            return CompleteLoginAsync();
        }

        private Task<bool> CompleteLoginAsync()
        {
            if (ChallengeOnLogin) PendingChallenge = new("challenge", DateTimeOffset.UtcNow.AddMinutes(5));
            return Task.FromResult(!ChallengeOnLogin);
        }
        public Task<bool> LogoutAsync(string methodName, long? expectedSessionVersion = null) => Task.FromResult(true);
        public Task<bool> VerifyTwoFactorAsync(string code, bool recovery)
        {
            Assert.NotNull(PendingChallenge);
            VerifiedCode = code;
            VerifiedWithRecoveryCode = recovery;
            PendingChallenge = null;
            return Task.FromResult(true);
        }
        public Task<bool> RefreshAsync() => throw new NotSupportedException();
        public void CancelTwoFactor() { PendingChallenge = null; ErrorMessage = null; }
    }

    private sealed class PasskeyOptionsApi : IPasskeyLoginApi
    {
        public Task<Response<PasskeyOptionsResponse>> LoginOptionsAsync(string? browserProof = null, CancellationToken cancellationToken = default)
            => Task.FromResult(Response<PasskeyOptionsResponse>.Success(new("ceremony", "{}")));
        public Task<Response<LoginResponse>> LoginAsync(PasskeyLoginRequest request, string? browserProof = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private sealed class LoginJavaScript : IJSRuntime
    {
        public bool PasskeysSupported { get; set; }
        public int Prompts { get; private set; }
        public Func<Task<string>> Prompt { get; set; } = () => Task.FromResult("""{"credentialJson":"{}"}""");
        public string? PromptOwner { get; private set; }
        public string? CanceledOwner { get; private set; }
        public Task NonceWrite { get; set; } = Task.CompletedTask;
        public int NonceWrites { get; private set; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public async ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            switch (identifier)
            {
                case "krafterPasskeys.supported":
                    return (TValue)(object)PasskeysSupported;
                case "krafterPasskeys.prompt":
                    Prompts++;
                    PromptOwner = (string)args![0]!;
                    return JsonSerializer.Deserialize<TValue>(await Prompt().WaitAsync(cancellationToken), JsonSerializerOptions.Web)!;
                case "krafterPasskeys.cancel":
                    CanceledOwner = (string)args![0]!;
                    break;
                case "sessionStorage.setItem" when args is ["krafter-google-browser-nonce", _]:
                    NonceWrites++;
                    if (NonceWrites == 1) await NonceWrite;
                    break;
            }
            return default!;
        }
    }
}
