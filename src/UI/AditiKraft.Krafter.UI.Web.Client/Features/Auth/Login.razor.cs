using System.Security.Cryptography;
using System.Text;
using AditiKraft.Krafter.Contracts.Common;
using AditiKraft.Krafter.Contracts.Common.Auth;
using AditiKraft.Krafter.Contracts.Contracts.Auth;
using AditiKraft.Krafter.UI.Web.Client.Features.Auth.Common;
using AditiKraft.Krafter.UI.Web.Client.Infrastructure.Auth;
using Microsoft.AspNetCore.WebUtilities;

namespace AditiKraft.Krafter.UI.Web.Client.Features.Auth;

public partial class Login(
    IAuthenticationService authenticationService,
    AuthTokenService tokenService,
    NavigationManager navigationManager,
    ThemeManager themeManager,
    AppUrls appUrls,
    Blazored.SessionStorage.ISessionStorageService sessionStorage
) : ComponentBase, IAsyncDisposable
{
    [CascadingParameter] public Task<AuthenticationState> AuthState { get; set; } = default!;

    [SupplyParameterFromQuery(Name = "ReturnUrl")]
    public string? ReturnUrl { get; set; }

    [SupplyParameterFromQuery(Name = "error")]
    public string? Error { get; set; }

    private string? QueryErrorMessage => _signInStarted ? null : Error switch
    {
        "google-auth-failed" => "Unable to sign in with Google. Please try again.",
        "invalid-google-state" => "Google sign-in expired or could not be verified. Please try again.",
        _ => null
    };
    private string? sessionCheckError;
    private BrowserPasskeyPrompt? passkeyPrompt;
    private string? passkeyError;
    private string? DisplayError => passkeyError ?? authenticationService.ErrorMessage ?? QueryErrorMessage ?? sessionCheckError;

    [CascadingParameter] public bool IsMobileDevice { get; set; }

    private bool isBusy;
    public TokenRequest TokenRequestInput { get; set; } = new();
    private readonly TwoFactorRequest verification = new();
    private bool _shouldRedirect;
    private bool _signInStarted;
    private bool _disposed;

    protected override void OnInitialized()
    {
        themeManager.ThemeChangeRequested += OnThemeChangedAsync;
    }

    private Task OnThemeChangedAsync(string _)
    {
        if (_disposed)
            return Task.CompletedTask;

        return InvokeAsync(() =>
        {
            if (!_disposed)
                StateHasChanged();
        });
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        TokenRequestInput.Password = verification.Code = string.Empty;
        themeManager.ThemeChangeRequested -= OnThemeChangedAsync;
        if (passkeyPrompt is not null) await passkeyPrompt.DisposeAsync();
    }

    protected override async Task OnInitializedAsync()
    {
        AuthenticationState authState = await AuthState;
        if (_disposed || _signInStarted || authenticationService.PendingChallenge is not null || DisplayError is not null)
        {
            // Keep the current sign-in challenge or failure visible even if another session exists.
            return;
        }
        if (authState.User.Identity?.IsAuthenticated is true)
        {
            // A local JWT can remain unexpired after another tab/device revokes its session.
            // Revalidate at the login boundary before redirecting an apparently signed-in user.
            if (OperatingSystem.IsBrowser() && !await ValidateExistingSessionAsync())
            {
                return;
            }

            _shouldRedirect = true;
        }
    }

    private async Task<bool> ValidateExistingSessionAsync()
    {
        long sessionVersion = tokenService.SessionVersion;
        CurrentSessionStatus status = await tokenService.CheckCurrentSessionAsync();
        if (_disposed || _signInStarted || tokenService.SessionVersion != sessionVersion || authenticationService.PendingChallenge is not null)
        {
            return false;
        }

        sessionCheckError = status == CurrentSessionStatus.Unavailable
            ? "Unable to check your existing session. Reload this page to try again."
            : null;
        return status == CurrentSessionStatus.Valid && DisplayError is null;
    }

    protected override void OnAfterRender(bool firstRender)
    {
        if (_shouldRedirect && !_disposed && !_signInStarted)
        {
            _shouldRedirect = false;
            navigationManager.NavigateTo(SafeReturnUrl());
        }
    }

    private bool TryStartSignIn()
    {
        if (isBusy || _disposed) return false;

        // A session check can finish during a device prompt or Google nonce write.
        _signInStarted = true;
        _shouldRedirect = false;
        passkeyError = null;
        sessionCheckError = null;
        isBusy = true;
        return true;
    }

    private string SafeReturnUrl()
    {
        if (!string.IsNullOrEmpty(ReturnUrl))
            return LocalReturnPath.Normalize(ReturnUrl);

        // AuthorizeRouteView can render Login in place on a protected page.
        var current = new Uri(navigationManager.Uri);
        return LocalReturnPath.Normalize(current.PathAndQuery + current.Fragment);
    }

    private async Task CreateTokenAsync(TokenRequest loginArgs)
    {
        if (!TryStartSignIn()) return;
        try
        {
            if (await authenticationService.LoginAsync(loginArgs) && !_disposed)
                navigationManager.NavigateTo(SafeReturnUrl());
        }
        finally
        {
            loginArgs.Password = string.Empty;
            isBusy = false;
        }
    }

    private async Task SignInWithPasskeyAsync()
    {
        if (authenticationService.PendingChallenge is not null || !TryStartSignIn()) return;

        TokenRequestInput.Password = string.Empty;
        try
        {
            passkeyPrompt ??= new BrowserPasskeyPrompt(Js);
            var credential = await passkeyPrompt.RunAsync(register: false, ct => Passkeys.LoginOptionsAsync(cancellationToken: ct));
            if (_disposed) return;
            if (credential.Error is not null)
            {
                passkeyError = credential.Error;
                return;
            }

            bool success = await authenticationService.LoginWithPasskeyAsync(new PasskeyLoginRequest
            {
                CeremonyId = credential.CeremonyId!,
                CredentialJson = credential.CredentialJson!
            });
            if (success && !_disposed)
                navigationManager.NavigateTo(SafeReturnUrl());
        }
        catch (Exception)
        {
            passkeyError = "Unable to sign in with a passkey. Try again or use another sign-in method.";
        }
        finally
        {
            TokenRequestInput.Password = string.Empty;
            isBusy = false;
        }
    }

    private async Task VerifyTwoFactorAsync(TwoFactorRequest request)
    {
        if (!TryStartSignIn()) return;
        try
        {
            if (await authenticationService.VerifyTwoFactorAsync(request.Code, request.UseRecoveryCode) && !_disposed)
                navigationManager.NavigateTo(SafeReturnUrl());
        }
        finally
        {
            request.Code = string.Empty;
            if (authenticationService.PendingChallenge is null) request.UseRecoveryCode = false;
            isBusy = false;
        }
    }

    private void CancelVerification()
    {
        if (isBusy || _disposed) return;

        verification.Code = string.Empty;
        verification.UseRecoveryCode = false;
        authenticationService.CancelTwoFactor();
    }

    private async Task StartGoogleLoginAsync()
    {
        if (!TryStartSignIn()) return;
        try
        {
            string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            await sessionStorage.SetItemAsStringAsync("krafter-google-browser-nonce", nonce);
            if (_disposed) return;

            string start = new Uri(appUrls.GetRootUiUri(), "/authentication/google/start").AbsoluteUri;
            string url = QueryHelpers.AddQueryString(start, new Dictionary<string, string?>
            {
                ["origin"] = new Uri(navigationManager.BaseUri).GetLeftPart(UriPartial.Authority),
                ["returnUrl"] = SafeReturnUrl(),
                ["nonceHash"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(nonce)))
            });
            navigationManager.NavigateTo(url, forceLoad: true);
        }
        finally
        {
            isBusy = false;
        }
    }
}
