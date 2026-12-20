using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using AditiKraft.Krafter.Backend.Common.Tenants;
using AditiKraft.Krafter.Backend.Features.Users.Common;
using AditiKraft.Krafter.Backend.Infrastructure.Persistence;
using AditiKraft.Krafter.Backend.Web.Configuration;
using AditiKraft.Krafter.Contracts.Common.Auth;
using AditiKraft.Krafter.Contracts.Common.Models;
using AditiKraft.Krafter.Contracts.Contracts.Auth;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OtpNet;
using QRCoder;

namespace AditiKraft.Krafter.Backend.Features.Auth.Common;

public sealed class TwoFactorService(
    ApplicationDbContext db, UserManager<ApplicationUser> users, ITokenService tokens,
    ITenantGetterService tenant, [FromKeyedServices(TwoFactorProtectionOptions.ProviderKey)] IDataProtectionProvider protection, TimeProvider clock,
    IOptions<SecuritySettings> security, IOptions<TwoFactorProtectionOptions> protectionOptions, ILogger<TwoFactorService> logger,
    SessionValidator sessions)
{
    private const int MaxAttempts = 5;
    // Persisted login challenges encode primary verification time as ExpiresAt minus this fixed lifetime.
    private static readonly TimeSpan LoginChallengeLifetime = TimeSpan.FromMinutes(5);
    private DateTimeOffset Now => clock.GetUtcNow();
    private string TenantId => tenant.Tenant.Id ?? throw new InvalidOperationException("Tenant context is required.");

    internal async Task<T> LockedAsync<T>(string userId, Func<Task<T>> action, CancellationToken cancellationToken,
        Func<string, int, T>? unavailable = null)
    {
        try
        {
            return await AccountAuthenticationTransaction.RunAsync(db, TenantId, userId, action, cancellationToken);
        }
        catch (CryptographicException) when (unavailable is not null)
        {
            // Translate the failure only after rollback so a replacement cannot spend its proof without a new key.
            db.ChangeTracker.Clear();
            logger.LogError("Authenticator cryptography unavailable for tenant {TenantId}, user {UserId}.", TenantId, userId);
            return unavailable("Authenticator verification is temporarily unavailable. Please try again later.", 503);
        }
    }

    internal async Task<bool> EligibleAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        user.IsActive && !user.IsDeleted && user.TenantId == TenantId && !await IsLockedOutAsync(user, cancellationToken) &&
        (!security.Value.RequireConfirmedAccount || user.EmailConfirmed);

    private async Task<bool> IsLockedOutAsync(ApplicationUser user, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool lockedOut = await users.IsLockedOutAsync(user);
        cancellationToken.ThrowIfCancellationRequested();
        return lockedOut;
    }

    private async Task<bool> UpdateFailureCountAsync(ApplicationUser user, CancellationToken cancellationToken, bool reset = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IdentityResult result = reset
            ? await users.ResetAccessFailedCountAsync(user)
            : await users.AccessFailedAsync(user);
        // Identity can reject a concurrent account change. Do not retry its stale
        // tracked user in the enclosing MFA transaction's final SaveChanges.
        if (!result.Succeeded)
        {
            db.Entry(user).State = EntityState.Detached;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return result.Succeeded;
    }

    public async Task<Response<LoginResponse>> PasswordLoginAsync(TokenRequest request, string ip, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrEmpty(request.Password) || request.Password.Length > PasswordLimits.MaximumLength)
        {
            return Response<LoginResponse>.Unauthorized("Invalid email or password. If the problem persists, try again later.");
        }

        string email = request.Email.Trim().Normalize();
        ApplicationUser? found = await users.FindByEmailAsync(email);
        if (found is null)
        {
            return Response<LoginResponse>.Unauthorized("Invalid email or password. If the problem persists, try again later.");
        }

        return await LockedAsync(found.Id, async () =>
        {
            ApplicationUser? user = await users.FindByIdAsync(found.Id);
            // The login address may have changed while this request waited for the account lock.
            if (user is null || user.NormalizedEmail != users.NormalizeEmail(email) || !await EligibleAsync(user, cancellationToken) ||
                !await users.HasPasswordAsync(user))
            {
                return Response<LoginResponse>.Unauthorized("Invalid email or password. If the problem persists, try again later.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!await users.CheckPasswordAsync(user, request.Password))
            {
                await UpdateFailureCountAsync(user, cancellationToken);
                return Response<LoginResponse>.Unauthorized("Invalid email or password. If the problem persists, try again later.");
            }
            return await StartLoginAsync(user, ip, "pwd", Now, cancellationToken);
        }, cancellationToken);
    }

    public Task<Response<LoginResponse>> ExternalLoginAsync(string userId, string ip, CancellationToken cancellationToken,
        long authenticatedAt, string verifiedEmail, int expectedVersion) => LockedAsync(userId, async () =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        ApplicationUser? user = await users.FindByIdAsync(userId);
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset now = Now;
        if (user is null || !await EligibleAsync(user, cancellationToken) ||
            string.IsNullOrWhiteSpace(verifiedEmail) || user.NormalizedEmail != users.NormalizeEmail(verifiedEmail) ||
            user.AuthenticationVersion != expectedVersion || authenticatedAt > now.ToUnixTimeSeconds() ||
            authenticatedAt <= (now - LoginChallengeLifetime).ToUnixTimeSeconds())
        {
            return Response<LoginResponse>.Unauthorized("Unable to sign in.");
        }

        DateTimeOffset primaryTime = DateTimeOffset.FromUnixTimeSeconds(authenticatedAt);
        return await StartLoginAsync(user, ip, "google", primaryTime, cancellationToken);
    }, cancellationToken);

    internal async Task<Response<LoginResponse>> StartLoginAsync(ApplicationUser user, string ip, string method,
        DateTimeOffset primaryTime, CancellationToken cancellationToken)
    {
        if (!user.TwoFactorEnabled)
        {
            if (!await UpdateFailureCountAsync(user, cancellationToken, reset: true))
            {
                return Response<LoginResponse>.Unauthorized("Unable to sign in. Please try again.");
            }

            var authentication = new TokenAuthentication(primaryTime.ToUnixTimeSeconds(), method)
            {
                GoogleVerifiedEmail = method == "google" ? user.Email : null
            };
            TokenResponse issued = await tokens.IssueAsync(user, ip, authentication, cancellationToken);
            return Response<LoginResponse>.Success(LoginResponse.Completed(issued));
        }
        // Only one pending primary-login challenge per account; retries do not reset account failures.
        foreach (TwoFactorChallenge old in await db.TwoFactorChallenges
            .Where(x => x.UserId == user.Id && x.Purpose == TwoFactorChallenge.Login).ToListAsync(cancellationToken))
        {
            old.IsDeleted = true;
        }

        var (id, challenge) = NewChallenge(user, TwoFactorChallenge.Login, primaryTime + LoginChallengeLifetime);
        challenge.PrimaryMethod = method;
        if (method == "google")
        {
            // The verified address can change while the second factor is pending.
            challenge.ProtectedKey = GoogleEmailHash(user);
        }
        await db.SaveChangesAsync(cancellationToken);
        return Response<LoginResponse>.Success(LoginResponse.Pending(id, challenge.ExpiresAt));
    }

    public async Task<Response<TokenResponse>> CompleteLoginAsync(TwoFactorRequest request, string ip, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string hash = Hash(request.ChallengeId);
        string? userId = await db.TwoFactorChallenges.Where(x => x.Id == hash && x.Purpose == TwoFactorChallenge.Login)
            .Select(x => x.UserId).SingleOrDefaultAsync(cancellationToken);
        if (userId is null)
        {
            return Response<TokenResponse>.Unauthorized("Invalid or expired verification request.");
        }

        return await LockedAsync(userId, async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            ApplicationUser? user = await users.FindByIdAsync(userId);
            cancellationToken.ThrowIfCancellationRequested();
            var challenge = await ValidChallengeAsync(hash, user, TwoFactorChallenge.Login, cancellationToken);
            if (user is null || challenge is null || !user.TwoFactorEnabled || !await EligibleAsync(user, cancellationToken) ||
                (challenge.PrimaryMethod == "google" && challenge.ProtectedKey != GoogleEmailHash(user)))
            {
                return Response<TokenResponse>.Unauthorized("Invalid or expired verification request.");
            }

            bool lastRecoveryCode = request.UseRecoveryCode &&
                await db.TwoFactorRecoveryCodes.CountAsync(x => x.UserId == user.Id, cancellationToken) == 1;
            if (!await ConsumeFactorAsync(user, request.Code, request.UseRecoveryCode, cancellationToken))
            {
                if (await RecordChallengeFailureAsync(user, challenge, cancellationToken))
                {
                    return Response<TokenResponse>.Unauthorized("Too many verification attempts. Wait and start sign-in again.");
                }
                return Response<TokenResponse>.BadRequest("Invalid or already used code. Wait for a new code, or use a recovery code.");
            }
            challenge.IsDeleted = true;
            if (!await UpdateFailureCountAsync(user, cancellationToken, reset: true))
            {
                // The transaction's final save must not consume a valid proof on a failed sign-in.
                db.ChangeTracker.Clear();
                return Response<TokenResponse>.Unauthorized("Unable to sign in. Please try again.");
            }

            string? sessionId = null;
            if (lastRecoveryCode)
            {
                // A final recovery login can authorize one replacement in this exact session.
                // Keep the spent code unavailable to login and every other management operation.
                sessionId = Guid.NewGuid().ToString("N");
                var continuation = NewChallenge(user, TwoFactorChallenge.RecoverySetup,
                    Now.AddMinutes(5), sessionId).Challenge;
                continuation.ProtectedKey = RecoverySetupHash(request.Code);
            }

            long authenticatedAt = (challenge.ExpiresAt - LoginChallengeLifetime).ToUnixTimeSeconds();
            var authentication = new TokenAuthentication(authenticatedAt, challenge.PrimaryMethod ?? "pwd")
            {
                MfaVerified = true,
                SessionId = sessionId
            };
            TokenResponse issued = await tokens.IssueAsync(user, ip, authentication, cancellationToken);
            return Response<TokenResponse>.Success(issued);
        }, cancellationToken, Response<TokenResponse>.CustomError);
    }

    private async Task<bool> RecordChallengeFailureAsync(ApplicationUser user, TwoFactorChallenge challenge,
        CancellationToken cancellationToken)
    {
        challenge.Attempts++;
        bool updated = await UpdateFailureCountAsync(user, cancellationToken);
        if (!updated || challenge.Attempts >= MaxAttempts || await IsLockedOutAsync(user, cancellationToken))
        {
            challenge.IsDeleted = true;
            challenge.ProtectedKey = null;
        }
        await db.SaveChangesAsync(cancellationToken);
        return challenge.IsDeleted;
    }

    public async Task<Response<TwoFactorStatusResponse>> StatusAsync(string userId, ClaimsPrincipal? principal = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ApplicationUser? user = await users.FindByIdAsync(userId);
        cancellationToken.ThrowIfCancellationRequested();
        if (user is null)
        {
            return Response<TwoFactorStatusResponse>.Unauthorized("Unable to load account.");
        }

        int remaining = await db.TwoFactorRecoveryCodes.CountAsync(x => x.UserId == userId, cancellationToken);
        TwoFactorChallenge? continuation = user.TwoFactorEnabled && remaining == 0 && principal is not null
            ? await RecoverySetupAsync(user, principal, cancellationToken) : null;
        return Response<TwoFactorStatusResponse>.Success(new(user.TwoFactorEnabled, remaining, await users.HasPasswordAsync(user))
        {
            RecoveryReplacementExpiresAt = continuation?.ExpiresAt
        });
    }

    internal sealed record EnrollmentEmail(TwoFactorChallengeResponse Challenge, string Address, string Code);

    internal Task<Response<EnrollmentEmail>> PrepareEnrollmentEmailAsync(string userId, ClaimsPrincipal principal,
        CancellationToken cancellationToken) => LockedAsync(userId, async () =>
    {
        // This short-lived email proof also authorizes passkey changes. Only authenticator
        // setup and confirmation require storage for a persistent TOTP secret.
        ApplicationUser? user = await users.FindByIdAsync(userId);
        if (user is null || !await ValidateManagementSessionAsync(user, principal, cancellationToken) ||
            user.TwoFactorEnabled || !TryGetGoogleEnrollmentDeadline(user, principal, out DateTimeOffset signInDeadline) ||
            await users.HasPasswordAsync(user))
        {
            return Response<EnrollmentEmail>.Forbidden("Sign in with Google again using the account's verified email, then request a code within five minutes.");
        }

        DateTimeOffset latestAllowedExpiry = Now.AddMinutes(4);
        // Include consumed challenges so redeeming a code cannot reset the resend limit.
        if (await db.TwoFactorChallenges.IgnoreQueryFilters().AnyAsync(x => x.TenantId == TenantId &&
            x.UserId == userId && x.Purpose == TwoFactorChallenge.EnrollmentEmail &&
            x.ExpiresAt > latestAllowedExpiry, cancellationToken))
        {
            return Response<EnrollmentEmail>.CustomError("Wait one minute before requesting another code.", 429);
        }

        foreach (TwoFactorChallenge previous in await db.TwoFactorChallenges
            .Where(x => x.UserId == userId && x.Purpose == TwoFactorChallenge.EnrollmentEmail)
            .ToListAsync(cancellationToken))
        {
            previous.IsDeleted = true;
        }
        var (id, challenge) = NewChallenge(user, TwoFactorChallenge.EnrollmentEmail, Now.AddMinutes(5));
        string code = RandomNumberGenerator.GetInt32(100_000_000).ToString("D8", System.Globalization.CultureInfo.InvariantCulture);
        challenge.ProtectedKey = Convert.ToHexString(EnrollmentEmailDigest(id, user, principal, code));
        await db.SaveChangesAsync(cancellationToken);
        // Keep the stored five-minute lifetime for the account resend limit across sign-ins.
        DateTimeOffset deadline = signInDeadline < challenge.ExpiresAt ? signInDeadline : challenge.ExpiresAt;
        return Response<EnrollmentEmail>.Success(new(new(id, deadline), user.Email!, code));
    }, cancellationToken);

    private bool TryGetGoogleEnrollmentDeadline(ApplicationUser user, ClaimsPrincipal principal, out DateTimeOffset deadline)
    {
        deadline = default;
        DateTimeOffset now = Now;
        if (principal.FindFirstValue(AppClaimTypes.AuthenticationMethod) != "google" ||
            !long.TryParse(principal.FindFirstValue(AppClaimTypes.AuthenticationTime), out long primaryTime) ||
            primaryTime > now.ToUnixTimeSeconds() || primaryTime <= now.AddMinutes(-5).ToUnixTimeSeconds() ||
            string.IsNullOrEmpty(principal.FindFirstValue(AppClaimTypes.SessionId)) ||
            principal.FindFirstValue(AppClaimTypes.GoogleVerifiedEmail) is not { Length: > 0 } verified ||
            string.IsNullOrWhiteSpace(user.Email) || user.NormalizedEmail != users.NormalizeEmail(verified))
        {
            return false;
        }

        deadline = DateTimeOffset.FromUnixTimeSeconds(primaryTime).AddMinutes(5);
        return true;
    }

    // Only the initiating browser holds the random handle. Its hash is the row ID, so a database
    // copy alone cannot test guesses for the short emailed code. Refresh preserves the original session identifier.
    private static byte[] EnrollmentEmailDigest(string handle, ApplicationUser user, ClaimsPrincipal principal, string code) =>
        HMACSHA256.HashData(Convert.FromHexString(handle), Encoding.UTF8.GetBytes(string.Join('\n',
            user.NormalizedEmail, user.SecurityStamp, principal.FindFirstValue(AppClaimTypes.SessionId), code)));

    private async Task<bool> ConsumeEnrollmentEmailAsync(ApplicationUser user, TwoFactorManagementRequest request,
        ClaimsPrincipal principal, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Code) || !TryGetGoogleEnrollmentDeadline(user, principal, out _) ||
            request.EnrollmentEmailId is not { Length: 64 } id || !id.All(char.IsAsciiHexDigit))
        {
            return false;
        }

        var challenge = await ValidChallengeAsync(Hash(id), user, TwoFactorChallenge.EnrollmentEmail, cancellationToken);
        if (challenge is not { ProtectedKey: { } emailCodeDigest })
        {
            return false;
        }

        bool accepted = CryptographicOperations.FixedTimeEquals(Convert.FromHexString(emailCodeDigest),
            EnrollmentEmailDigest(id, user, principal, request.Code.Trim()));
        if (!accepted)
        {
            challenge.Attempts++;
            if (challenge.Attempts >= MaxAttempts) challenge.IsDeleted = true;
            await UpdateFailureCountAsync(user, cancellationToken);
        }
        else
        {
            challenge.IsDeleted = true;
            challenge.ProtectedKey = null;
        }
        await db.SaveChangesAsync(cancellationToken);
        return accepted;
    }

    public Task<Response<TwoFactorSetupResponse>> BeginEnrollmentAsync(string userId, TwoFactorManagementRequest request,
        ClaimsPrincipal principal, CancellationToken cancellationToken = default) => LockedAsync(userId, async () =>
    {
        if (!protectionOptions.Value.EnrollmentAllowed)
        {
            return Response<TwoFactorSetupResponse>.CustomError("Authenticator setup is unavailable until secure key storage is configured.", 503);
        }

        cancellationToken.ThrowIfCancellationRequested();
        ApplicationUser? user = await users.FindByIdAsync(userId);
        cancellationToken.ThrowIfCancellationRequested();
        if (user is null || !await ValidateManagementSessionAsync(user, principal, cancellationToken) ||
            !await ManagementProofAsync(user, request, principal, cancellationToken, allowRecoverySetup: true))
        {
            return Response<TwoFactorSetupResponse>.Unauthorized("Verify your password or enrolled factor. For a Google-only account, sign in again and enter the emailed code within five minutes.");
        }

        foreach (TwoFactorChallenge old in await db.TwoFactorChallenges
            .Where(x => x.UserId == userId && x.Purpose == TwoFactorChallenge.Enrollment)
            .ToListAsync(cancellationToken))
        {
            old.IsDeleted = true;
            old.ProtectedKey = null;
        }

        string secret = Base32Encoding.ToString(RandomNumberGenerator.GetBytes(20));
        var (id, challenge) = NewChallenge(user, TwoFactorChallenge.Enrollment, Now.AddMinutes(5));
        challenge.ProtectedKey = Protector(userId).Protect(secret);
        string issuer = "AditiKraft.Krafter";
        string label = Uri.EscapeDataString($"{issuer}:{tenant.Tenant.Identifier ?? TenantId} ({user.Email})");
        string uri = $"otpauth://totp/{label}?secret={secret}&issuer={Uri.EscapeDataString(issuer)}&digits=6&period=30&algorithm=SHA1";
        using QRCodeData data = QRCodeGenerator.GenerateQrCode(uri, QRCodeGenerator.ECCLevel.Q);
        using var svg = new SvgQRCode(data);
        await db.SaveChangesAsync(cancellationToken);
        return Response<TwoFactorSetupResponse>.Success(new(id, secret, svg.GetGraphic(4), challenge.ExpiresAt));
    }, cancellationToken, Response<TwoFactorSetupResponse>.CustomError);

    public Task<Response> CancelEnrollmentAsync(string userId, CancelTwoFactorEnrollmentRequest request,
        ClaimsPrincipal principal, CancellationToken cancellationToken = default) => LockedAsync(userId, async () =>
    {
        ApplicationUser? user = await users.FindByIdAsync(userId);
        if (user is null || !await ValidateManagementSessionAsync(user, principal, cancellationToken))
        {
            return Response.Unauthorized("Sign in again to manage your authenticator.");
        }

        // A retry or a cancellation from an older tab must leave a newer setup alone.
        var challenge = await ValidChallengeAsync(Hash(request.EnrollmentId), user, TwoFactorChallenge.Enrollment,
            cancellationToken);
        if (challenge is not null)
        {
            challenge.IsDeleted = true;
            challenge.ProtectedKey = null;
            await db.SaveChangesAsync(cancellationToken);
        }
        return Response.Success();
    }, cancellationToken);

    public Task<Response<RecoveryCodesResponse>> ConfirmEnrollmentAsync(string userId, TwoFactorRequest request,
        ClaimsPrincipal principal, CancellationToken cancellationToken = default) => LockedAsync(userId, async () =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        ApplicationUser? user = await users.FindByIdAsync(userId);
        cancellationToken.ThrowIfCancellationRequested();
        var challenge = await ValidChallengeAsync(Hash(request.ChallengeId), user, TwoFactorChallenge.Enrollment,
            cancellationToken);
        if (user is null || challenge is not { ProtectedKey: { } protectedAuthenticatorKey } ||
            !await ValidateManagementSessionAsync(user, principal, cancellationToken))
        {
            return Response<RecoveryCodesResponse>.Unauthorized("Setup expired. Begin setup again.");
        }

        if (!protectionOptions.Value.EnrollmentAllowed)
        {
            return Response<RecoveryCodesResponse>.CustomError("Authenticator setup is unavailable until secure key storage is configured.", 503);
        }

        if (string.IsNullOrWhiteSpace(request.Code))
        {
            return Response<RecoveryCodesResponse>.BadRequest("Enter your authenticator code.");
        }

        string secret = Protector(userId).Unprotect(protectedAuthenticatorKey);
        if (request.UseRecoveryCode || !VerifyTotp(secret, request.Code, out long step))
        {
            if (await RecordChallengeFailureAsync(user, challenge, cancellationToken))
            {
                return Response<RecoveryCodesResponse>.Unauthorized("Too many verification attempts. Wait and begin setup again.");
            }
            return Response<RecoveryCodesResponse>.BadRequest("Invalid code. Check your authenticator and try again.");
        }
        TwoFactorCredential? credential = await db.TwoFactorCredentials.SingleOrDefaultAsync(x => x.UserId == userId, cancellationToken);
        if (credential is null)
        {
            credential = new TwoFactorCredential { UserId = userId, TenantId = TenantId };
            db.TwoFactorCredentials.Add(credential);
        }
        credential.ProtectedKey = protectedAuthenticatorKey;
        credential.LastAcceptedStep = step;
        user.TwoFactorEnabled = true;
        await RevokeSessionsAsync(user, cancellationToken);
        IReadOnlyList<string> codes = await ReplaceRecoveryCodesAsync(user, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return Response<RecoveryCodesResponse>.Success(new(codes));
    }, cancellationToken, Response<RecoveryCodesResponse>.CustomError);

    public Task<Response> DisableAsync(string userId, TwoFactorManagementRequest request, ClaimsPrincipal principal, CancellationToken cancellationToken = default) => LockedAsync(userId, async () =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        ApplicationUser? user = await users.FindByIdAsync(userId);
        cancellationToken.ThrowIfCancellationRequested();
        if (user is null || !user.TwoFactorEnabled || !await ValidateManagementSessionAsync(user, principal, cancellationToken) ||
            !await ManagementProofAsync(user, request, principal, cancellationToken))
        {
            return Response.Unauthorized("A valid authenticator or recovery code is required.");
        }

        user.TwoFactorEnabled = false;
        TwoFactorCredential? credential = await db.TwoFactorCredentials.SingleOrDefaultAsync(x => x.UserId == userId, cancellationToken);
        if (credential is not null)
        {
            credential.ProtectedKey = null;
            credential.LastAcceptedStep = -1;
        }
        foreach (TwoFactorRecoveryCode code in await db.TwoFactorRecoveryCodes.Where(x => x.UserId == userId).ToListAsync(cancellationToken))
        {
            code.IsDeleted = true;
        }

        await RevokeSessionsAsync(user, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return Response.Success("Two-factor authentication disabled. Sign in again.");
    }, cancellationToken, Response.CustomError);

    public Task<Response<RecoveryCodesResponse>> RegenerateAsync(string userId, TwoFactorManagementRequest request,
        ClaimsPrincipal principal, CancellationToken cancellationToken = default) => LockedAsync(userId, async () =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        ApplicationUser? user = await users.FindByIdAsync(userId);
        cancellationToken.ThrowIfCancellationRequested();
        if (user is null || !user.TwoFactorEnabled || !await ValidateManagementSessionAsync(user, principal, cancellationToken) ||
            !await ManagementProofAsync(user, request, principal, cancellationToken))
        {
            return Response<RecoveryCodesResponse>.Unauthorized("A valid authenticator or recovery code is required.");
        }

        IReadOnlyList<string> codes = await ReplaceRecoveryCodesAsync(user, cancellationToken);
        await RevokeSessionsAsync(user, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return Response<RecoveryCodesResponse>.Success(new(codes));
    }, cancellationToken, Response<RecoveryCodesResponse>.CustomError);

    internal async Task<bool> ValidateManagementSessionAsync(ApplicationUser user, ClaimsPrincipal principal, CancellationToken cancellationToken)
    {
        // Middleware may have authenticated this request before another transition revoked it.
        // Recheck its original claims against the state reloaded under the account lock.
        return principal.Identity?.IsAuthenticated == true &&
            principal.FindFirstValue(ClaimTypes.NameIdentifier) == user.Id &&
            await sessions.ValidateAsync(principal, cancellationToken);
    }

    private async Task<TwoFactorChallenge?> RecoverySetupAsync(ApplicationUser user, ClaimsPrincipal principal, CancellationToken cancellationToken)
    {
        string? sessionId = principal.FindFirstValue(AppClaimTypes.SessionId);
        if (string.IsNullOrEmpty(sessionId)) return null;
        var continuation = await ValidChallengeAsync(Hash(sessionId), user, TwoFactorChallenge.RecoverySetup,
            cancellationToken);
        if (continuation is null) return null;

        // Sign-out and another completed sign-in retire this session's refresh credential.
        UserRefreshToken? refresh = await db.UserRefreshTokens.AsNoTracking()
            .SingleOrDefaultAsync(x => x.UserId == user.Id, cancellationToken);
        return refresh is not null && refresh.BelongsToSession(sessionId) && refresh.RefreshTokenExpiryTime > Now.UtcDateTime
            ? continuation : null;
    }

    internal async Task<bool> ManagementProofAsync(ApplicationUser user, TwoFactorManagementRequest request, ClaimsPrincipal principal,
        CancellationToken cancellationToken, bool allowRecoverySetup = false)
    {
        if (user.TwoFactorEnabled)
        {
            if (string.IsNullOrWhiteSpace(request.Code)) return false;
            if (await ConsumeFactorAsync(user, request.Code, request.UseRecoveryCode, cancellationToken))
            {
                return true;
            }

            if (allowRecoverySetup && request.UseRecoveryCode &&
                await RecoverySetupAsync(user, principal, cancellationToken) is
                    { ProtectedKey: { } recoveryHash } continuation &&
                CryptographicOperations.FixedTimeEquals(Convert.FromHexString(recoveryHash),
                    Convert.FromHexString(RecoverySetupHash(request.Code))))
            {
                continuation.IsDeleted = true;
                continuation.ProtectedKey = null;
                return true;
            }

            await UpdateFailureCountAsync(user, cancellationToken);
            return false;
        }
        cancellationToken.ThrowIfCancellationRequested();
        bool hasPassword = await users.HasPasswordAsync(user);
        cancellationToken.ThrowIfCancellationRequested();
        if (!hasPassword)
        {
            return await ConsumeEnrollmentEmailAsync(user, request, principal, cancellationToken);
        }
        if (string.IsNullOrWhiteSpace(request.Password))
        {
            return false;
        }

        bool verified = await users.CheckPasswordAsync(user, request.Password);
        cancellationToken.ThrowIfCancellationRequested();
        if (!verified)
        {
            await UpdateFailureCountAsync(user, cancellationToken);
        }
        return verified;
    }

    private async Task<bool> ConsumeFactorAsync(ApplicationUser user, string code, bool recovery, CancellationToken cancellationToken)
    {
        if (recovery)
        {
            string normalized = Normalize(code).ToUpperInvariant();
            string hash = RecoveryCodeHash(normalized);
            string legacyHash = Hash(normalized);
            TwoFactorRecoveryCode? entry = await db.TwoFactorRecoveryCodes.SingleOrDefaultAsync(x =>
                x.UserId == user.Id && (x.CodeHash == hash || x.CodeHash == legacyHash), cancellationToken);
            if (entry is null)
            {
                return false;
            }

            entry.IsDeleted = true;
            return true;
        }
        TwoFactorCredential? credential = await db.TwoFactorCredentials.SingleOrDefaultAsync(x => x.UserId == user.Id, cancellationToken);
        if (credential?.ProtectedKey is null)
        {
            return false;
        }

        string secret = Protector(user.Id).Unprotect(credential.ProtectedKey);
        if (!VerifyTotp(secret, code, out long step) || step <= credential.LastAcceptedStep)
        {
            return false;
        }

        credential.LastAcceptedStep = step;
        return true;
    }

    private bool VerifyTotp(string secret, string input, out long step)
    {
        string code = Normalize(input);
        step = -1;
        return code.Length == 6 && code.All(c => c is >= '0' and <= '9') &&
            new Totp(Base32Encoding.ToBytes(secret)).VerifyTotp(Now.UtcDateTime, code, out step, new VerificationWindow(previous: 1, future: 1));
    }

    private async Task<TwoFactorChallenge?> ValidChallengeAsync(string hash, ApplicationUser? user, string purpose, CancellationToken cancellationToken)
    {
        if (user is null)
        {
            return null;
        }

        return await db.TwoFactorChallenges.SingleOrDefaultAsync(x => x.Id == hash && x.UserId == user.Id &&
            x.Purpose == purpose && x.AuthenticationVersion == user.AuthenticationVersion && x.Attempts < MaxAttempts && x.ExpiresAt > Now, cancellationToken);
    }

    private (string Id, TwoFactorChallenge Challenge) NewChallenge(ApplicationUser user, string purpose, DateTimeOffset expiresAt,
        string? id = null)
    {
        id ??= Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var challenge = new TwoFactorChallenge
        {
            Id = Hash(id),
            UserId = user.Id,
            TenantId = TenantId,
            Purpose = purpose,
            AuthenticationVersion = user.AuthenticationVersion,
            ExpiresAt = expiresAt
        };
        db.TwoFactorChallenges.Add(challenge);
        return (id, challenge);
    }

    private async Task<IReadOnlyList<string>> ReplaceRecoveryCodesAsync(ApplicationUser user, CancellationToken cancellationToken)
    {
        foreach (TwoFactorRecoveryCode old in await db.TwoFactorRecoveryCodes.Where(x => x.UserId == user.Id).ToListAsync(cancellationToken))
        {
            old.IsDeleted = true;
        }

        var codes = new List<string>();
        for (int i = 0; i < 10; i++)
        {
            string raw = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            codes.Add(string.Join('-', Enumerable.Range(0, 8).Select(j => raw.Substring(j * 4, 4))));
            db.TwoFactorRecoveryCodes.Add(new TwoFactorRecoveryCode
            {
                Id = Guid.NewGuid().ToString(),
                UserId = user.Id,
                TenantId = TenantId,
                CodeHash = RecoveryCodeHash(raw)
            });
        }
        return codes;
    }

    internal async Task RevokeSessionsAsync(ApplicationUser user, CancellationToken cancellationToken)
    {
        user.AuthenticationVersion++;
        logger.LogInformation("Account security changed; previous sessions revoked. Tenant {TenantId}, user {UserId}, version {Version}.",
            TenantId, user.Id, user.AuthenticationVersion);
        user.SecurityStamp = Guid.NewGuid().ToString();
        user.ConcurrencyStamp = Guid.NewGuid().ToString();
        user.AccessFailedCount = 0;
        foreach (TwoFactorChallenge c in await db.TwoFactorChallenges.Where(x => x.UserId == user.Id).ToListAsync(cancellationToken))
        {
            c.IsDeleted = true;
            c.ProtectedKey = null;
        }
        UserRefreshToken? refresh = await db.UserRefreshTokens.SingleOrDefaultAsync(x => x.UserId == user.Id, cancellationToken);
        refresh?.Revoke(Now.UtcDateTime);
    }

    private IDataProtector Protector(string userId) => protection.CreateProtector("Krafter.Totp.v1", TenantId, userId);
    private static string GoogleEmailHash(ApplicationUser user) => Hash(user.NormalizedEmail);
    private static string RecoverySetupHash(string? code) => Hash(Normalize(code).ToUpperInvariant());
    private static string RecoveryCodeHash(string code) =>
        "v1:" + Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(code)));
    private static string Normalize(string? code) => (code ?? string.Empty).Replace(" ", "").Replace("-", "").Trim();
    private static string Hash(string? value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value ?? string.Empty)));
}
