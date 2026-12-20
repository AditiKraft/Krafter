using AditiKraft.Krafter.Contracts.Common;
using AditiKraft.Krafter.Contracts.Contracts.Auth;
using AditiKraft.Krafter.UI.Web.Client.Features.Auth.Common;
using AditiKraft.Krafter.UI.Web.Client.Common.Models;
using AditiKraft.Krafter.UI.Web.Client.Infrastructure.Auth;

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

    private string? QueryErrorMessage => Error switch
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

    public bool isBusy { get; set; }
    public TokenRequest TokenRequestInput { get; set; } = new();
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

            if (!string.IsNullOrWhiteSpace(LocalAppState.GoogleLoginReturnUrl) &&
                (string.IsNullOrWhiteSpace(ReturnUrl) || ReturnUrl == "/"))
            {
                ReturnUrl = LocalAppState.GoogleLoginReturnUrl;
                LocalAppState.GoogleLoginReturnUrl = "";
            }

            if (!string.IsNullOrWhiteSpace(ReturnUrl) &&
                (ReturnUrl.Contains("/login", StringComparison.InvariantCultureIgnoreCase)
                 || ReturnUrl.Contains("Account/Login", StringComparison.InvariantCultureIgnoreCase)))
            {
                ReturnUrl = "/";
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

    private void PrepareSignIn()
    {
        // A device prompt can stay open long before the credential exchange advances SessionVersion.
        _signInStarted = true;
        _shouldRedirect = false;
        passkeyError = null;
        Error = null;
        sessionCheckError = null;
        // AuthorizeRouteView can show Login in place on a protected route.
        if (string.IsNullOrEmpty(ReturnUrl))
        {
            ReturnUrl = new Uri(navigationManager.Uri).PathAndQuery;
        }
    }

    private async Task CreateToken(TokenRequest loginArgs)
    {
        if (isBusy || _disposed) return;
        PrepareSignIn();
        isBusy = true;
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
        if (isBusy || _disposed) return;
        PrepareSignIn();
        isBusy = true;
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
            if (success && !_disposed) navigationManager.NavigateTo(SafeReturnUrl());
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

    private readonly TwoFactorRequest verification = new();

    private async Task VerifyTwoFactor(TwoFactorRequest _)
    {
        if (isBusy || _disposed) return;
        Error = null;
        isBusy = true;
        try
        {
            if (await authenticationService.VerifyTwoFactorAsync(verification.Code, verification.UseRecoveryCode) && !_disposed)
                navigationManager.NavigateTo(SafeReturnUrl());
        }
        finally
        {
            verification.Code = string.Empty;
            if (authenticationService.PendingChallenge is null) verification.UseRecoveryCode = false;
            isBusy = false;
        }
    }

    private void CancelVerification()
    {
        verification.Code = string.Empty;
        verification.UseRecoveryCode = false;
        authenticationService.CancelTwoFactor();
    }

    private string SafeReturnUrl() => LocalReturnUrl.Normalize(ReturnUrl);

    private async Task StartGoogleLogin()
    {
        if (isBusy) return;
        PrepareSignIn();

        string nonce = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        await sessionStorage.SetItemAsStringAsync("krafter-google-browser-nonce", nonce);
        string nonceHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(nonce)));
        string origin = new Uri(navigationManager.BaseUri).GetLeftPart(UriPartial.Authority);
        string start = new Uri(appUrls.GetRootUiUri(), "/authentication/google/start").AbsoluteUri;
        navigationManager.NavigateTo(Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(start,
            new Dictionary<string, string?> { ["origin"] = origin, ["returnUrl"] = SafeReturnUrl(), ["nonceHash"] = nonceHash }), true);
    }
}
