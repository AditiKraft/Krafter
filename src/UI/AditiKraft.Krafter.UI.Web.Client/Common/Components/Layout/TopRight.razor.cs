using AditiKraft.Krafter.UI.Web.Client.Infrastructure.Auth;
using Microsoft.AspNetCore.WebUtilities;

namespace AditiKraft.Krafter.UI.Web.Client.Common.Components.Layout;

public partial class TopRight(
    IAuthenticationService authenticationService,
    NavigationManager navigationManager,
    AccountSecurityNavigationGuard securityNavigationGuard,
    NotificationService notificationService
) : ComponentBase
{
    private string PasswordUrl => QueryHelpers.AddQueryString(
        "/account/change-password", "ReturnUrl", navigationManager.ToBaseRelativePath(navigationManager.Uri));

    private async Task SignOutAsync()
    {
        if (securityNavigationGuard.BlockingMessage is { } message)
        {
            notificationService.Notify(NotificationSeverity.Warning, "Stay on this page", message);
            return;
        }

        if (!await authenticationService.LogoutAsync("Signed out from the account menu."))
        {
            notificationService.Notify(NotificationSeverity.Error, "Sign-out failed", authenticationService.ErrorMessage);
        }
    }
}
