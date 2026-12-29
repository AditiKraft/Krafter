using AditiKraft.Krafter.UI.Web.Client.Infrastructure.Auth;

namespace AditiKraft.Krafter.UI.Web.Client.Common.Components.Layout;

public partial class TopRight(
    IAuthenticationService authenticationService,
    AccountSecurityNavigationGuard securityNavigationGuard,
    NotificationService notificationService
) : ComponentBase
{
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
