using AditiKraft.Krafter.Contracts.Common.Auth;
using AditiKraft.Krafter.Contracts.Contracts.Auth;
using AditiKraft.Krafter.UI.Web.Client.Infrastructure.Auth;
using Microsoft.AspNetCore.WebUtilities;

namespace AditiKraft.Krafter.UI.Web.Client.Features.Auth;

public partial class GoogleCallback(IAuthenticationService authenticationService, NavigationManager navigationManager,
    Blazored.SessionStorage.ISessionStorageService sessionStorage) : ComponentBase, IDisposable
{
    private bool _disposed;

    public void Dispose() => _disposed = true;

    protected override async Task OnInitializedAsync()
    {
        if (!OperatingSystem.IsBrowser()) return;

        try
        {
            Uri uri = navigationManager.ToAbsoluteUri(navigationManager.Uri);
            var values = QueryHelpers.ParseQuery(uri.Fragment.TrimStart('#'));
            string handoff = values.GetValueOrDefault("handoff").ToString();
            string? nonce = await sessionStorage.GetItemAsStringAsync("krafter-google-browser-nonce");
            if (_disposed) return;
            if (string.IsNullOrWhiteSpace(handoff) || string.IsNullOrWhiteSpace(nonce))
            {
                navigationManager.NavigateTo("/login?error=invalid-google-state", replace: true);
                return;
            }

            await sessionStorage.RemoveItemAsync("krafter-google-browser-nonce");
            if (_disposed) return;

            string returnUrl = LocalReturnPath.Normalize(values.GetValueOrDefault("returnUrl").ToString());
            bool complete = await authenticationService.LoginAsync(new TokenRequest
            {
                IsExternalLogin = true,
                GoogleHandoff = handoff,
                GoogleBrowserNonce = nonce
            });
            if (_disposed) return;

            // Pending local MFA remains in the scoped authentication service when returning to login.
            string target = complete ? returnUrl : QueryHelpers.AddQueryString("/login", "ReturnUrl", returnUrl);
            navigationManager.NavigateTo(target, replace: true);
        }
        catch (Exception)
        {
            if (!_disposed)
                navigationManager.NavigateTo("/login?error=google-auth-failed", replace: true);
        }
    }
}
