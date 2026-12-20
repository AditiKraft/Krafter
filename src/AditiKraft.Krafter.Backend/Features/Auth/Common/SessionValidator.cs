using System.Security.Claims;
using AditiKraft.Krafter.Backend.Common.Tenants;
using AditiKraft.Krafter.Backend.Features.Users.Common;
using AditiKraft.Krafter.Backend.Web.Configuration;
using AditiKraft.Krafter.Contracts.Common.Auth;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace AditiKraft.Krafter.Backend.Features.Auth.Common;

public sealed class SessionValidator(UserManager<ApplicationUser> users, ITenantGetterService tenant, IOptions<SecuritySettings> security)
{
    public async Task<bool> ValidateAsync(ClaimsPrincipal principal, CancellationToken cancellationToken = default) =>
        await FindValidSessionAsync(principal, cancellationToken) is not null;

    internal async Task<(ApplicationUser User, long AuthenticatedAt)?> FindValidSessionAsync(
        ClaimsPrincipal principal, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string? id = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(id) || principal.FindFirstValue(AppClaimTypes.TenantId) != tenant.Tenant.Id ||
            !tenant.Tenant.IsActive || tenant.Tenant.IsDeleted || tenant.Tenant.ValidUpto < DateTime.UtcNow ||
            !long.TryParse(principal.FindFirstValue(AppClaimTypes.AuthenticationTime), out long authenticatedAt) || authenticatedAt <= 0)
        {
            return null;
        }

        ApplicationUser? user = await users.FindByIdAsync(id);
        cancellationToken.ThrowIfCancellationRequested();
        if (user is not { IsActive: true, IsDeleted: false })
        {
            return null;
        }

        bool lockedOut = await users.IsLockedOutAsync(user);
        cancellationToken.ThrowIfCancellationRequested();
        bool valid = !lockedOut && (!security.Value.RequireConfirmedAccount || user.EmailConfirmed) &&
            int.TryParse(principal.FindFirstValue(AppClaimTypes.AuthenticationVersion), out int version) &&
            version == user.AuthenticationVersion &&
            (!user.TwoFactorEnabled || principal.FindFirstValue(AppClaimTypes.Mfa) == "true");
        return valid ? (user, authenticatedAt) : null;
    }
}
