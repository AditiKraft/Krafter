using System.Security.Claims;
using AditiKraft.Krafter.Backend.Common.Tenants;
using AditiKraft.Krafter.Backend.Features.Users.Common;
using AditiKraft.Krafter.Backend.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace AditiKraft.Krafter.Backend.Features.Auth.Common;

internal sealed class PasskeyAccounts(ApplicationDbContext db, UserManager<ApplicationUser> users,
    ITenantGetterService tenant, TwoFactorService twoFactor)
{
    public const int MaximumCredentials = 10;
    public const string VerifyAccount = "Verify your password or enrolled factor. For a Google-only account, sign in with Google again and enter the emailed code.";

    public Task<T> WithManagementAccountAsync<T>(ClaimsPrincipal principal, T denied,
        Func<ApplicationUser, Task<T>> action, CancellationToken cancellationToken)
    {
        string? id = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(id)) return Task.FromResult(denied);

        return AccountAuthenticationTransaction.RunAsync(db, tenant.Tenant.Id!, id, async () =>
        {
            var user = await users.FindByIdAsync(id);
            if (user is null || !await twoFactor.ValidateManagementSessionAsync(user, principal, cancellationToken))
                return denied;
            return await action(user);
        }, cancellationToken);
    }

    public async Task<IdentityUserPasskey<string>?> FindCredentialAsync(ApplicationUser user, string credentialId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(credentialId) || credentialId.Length > 1364) return null;
        byte[] key;
        try { key = WebEncoders.Base64UrlDecode(credentialId); }
        catch (FormatException) { return null; }
        return await db.UserPasskeys.SingleOrDefaultAsync(x => x.UserId == user.Id && x.CredentialId.SequenceEqual(key), cancellationToken);
    }
}
