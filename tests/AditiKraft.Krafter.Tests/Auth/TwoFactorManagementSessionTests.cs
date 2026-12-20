using System.Security.Claims;
using AditiKraft.Krafter.Backend.Features.Auth;
using AditiKraft.Krafter.Backend.Features.Auth.Common;
using AditiKraft.Krafter.Backend.Features.Users;
using AditiKraft.Krafter.Backend.Features.Users.Common;
using AditiKraft.Krafter.Contracts.Common.Auth;
using AditiKraft.Krafter.Contracts.Contracts.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AditiKraft.Krafter.Tests.Auth;

[Collection("MFA PostgreSQL")]
public sealed class TwoFactorManagementSessionTests
{
    [Fact]
    public async Task GoogleOnlyAccountCannotBeLockedThroughPasswordLoginAsync()
    {
        using var harness = new MfaHarness();
        using MfaScope scope = harness.Scope();
        var user = await scope.AddUserAsync();
        Assert.True((await scope.Users.RemovePasswordAsync(user)).Succeeded);
        var unknown = await scope.Mfa.PasswordLoginAsync(new() { Email = "unknown@example.com", Password = "wrong" }, "test");
        for (int attempt = 0; attempt < 5; attempt++)
        {
            var rejected = await scope.Mfa.PasswordLoginAsync(MfaHarness.PasswordRequest(), "test");
            Assert.Equal(401, rejected.StatusCode);
            Assert.Equal(unknown.Message, rejected.Message);
            Assert.Null(rejected.Data);
        }
        Assert.Equal(0, (await scope.Db.Users.AsNoTracking().SingleAsync()).AccessFailedCount);
        Assert.False(await scope.Users.IsLockedOutAsync(user));
        Assert.True((await scope.GoogleLoginAsync(user.Id)).Data!.IsCompleted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BlankManagementProofDoesNotSpendAttemptsAsync(bool google)
    {
        using var harness = new MfaHarness();
        using MfaScope scope = harness.Scope();
        var user = await scope.AddUserAsync();
        if (google) Assert.True((await scope.Users.RemovePasswordAsync(user)).Succeeded);
        var principal = google
            ? MfaHarness.Principal((await scope.GoogleLoginAsync(user.Id)).Data!.Tokens!)
            : await harness.ManagementPrincipalAsync(scope, user.Id);
        var proof = google ? await harness.EnrollmentEmailProofAsync(scope, user.Id, principal)
            : new TwoFactorManagementRequest { Password = MfaHarness.Password };
        var blank = new TwoFactorManagementRequest { Password = " ", Code = "\t", EnrollmentEmailId = proof.EnrollmentEmailId };
        Assert.False(new TwoFactorManagementRequestValidator().Validate(blank).IsValid);
        Assert.True((await scope.Mfa.BeginEnrollmentAsync(user.Id, blank, principal)).IsError);
        Assert.Equal(0, user.AccessFailedCount);
        if (google) Assert.Equal(0, (await scope.Db.TwoFactorChallenges.SingleAsync()).Attempts);

        var setup = (await scope.Mfa.BeginEnrollmentAsync(user.Id, proof, principal)).Data!;
        var input = new TwoFactorRequest { ChallengeId = setup.EnrollmentId, Code = " " };
        Assert.Equal(400, (await scope.Mfa.ConfirmEnrollmentAsync(user.Id, input, principal)).StatusCode);
        Assert.Equal(0, user.AccessFailedCount);
        Assert.Equal(0, (await scope.Db.TwoFactorChallenges.SingleAsync()).Attempts);
        input.Code = harness.Code(setup.SharedKey);
        Assert.False((await scope.Mfa.ConfirmEnrollmentAsync(user.Id, input, principal)).IsError);

        var current = await harness.ManagementPrincipalAsync(scope, user.Id);
        blank.Password = MfaHarness.Password;
        Assert.True((await scope.Mfa.DisableAsync(user.Id, blank, current)).IsError);
        Assert.True((await scope.Mfa.RegenerateAsync(user.Id, blank, current)).IsError);
        Assert.True((await scope.Mfa.BeginEnrollmentAsync(user.Id, blank, current)).IsError);
        Assert.Equal(0, (await scope.Db.Users.AsNoTracking().SingleAsync()).AccessFailedCount);
        Assert.Equal(10, await scope.Db.TwoFactorRecoveryCodes.CountAsync());
        Assert.True((await scope.Mfa.DisableAsync(user.Id, new() { Code = "wrong" }, current)).IsError);
        Assert.Equal(1, (await scope.Db.Users.AsNoTracking().SingleAsync()).AccessFailedCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LastRecoveryLoginCanOnlyStartOneReplacementInTheSameSessionAsync(bool google)
    {
        using var harness = new MfaHarness();
        using MfaScope scope = harness.Scope();
        var user = await scope.AddUserAsync();
        var enrollment = await harness.EnrollAsync(scope, user);
        ClaimsPrincipal previous = await SpendAllButLastAsync(scope, user.Id, enrollment.Codes);
        var proof = new TwoFactorManagementRequest { Code = enrollment.Codes[^1], UseRecoveryCode = true };
        ClaimsPrincipal current = await LoginAsync(scope, user.Id, proof.Code, google);
        var status = (await scope.Mfa.StatusAsync(user.Id, current)).Data!;
        Assert.Equal(0, status.RecoveryCodesRemaining);
        Assert.Equal(harness.Clock.GetUtcNow().AddMinutes(5), status.RecoveryReplacementExpiresAt);
        Assert.Null((await scope.Mfa.StatusAsync(user.Id, previous)).Data!.RecoveryReplacementExpiresAt);
        Assert.Equal(401, (await scope.Mfa.BeginEnrollmentAsync(user.Id, proof, previous)).StatusCode);
        Assert.Equal(401, (await scope.Mfa.RegenerateAsync(user.Id, proof, current)).StatusCode);
        Assert.Equal(401, (await scope.Mfa.DisableAsync(user.Id, proof, current)).StatusCode);

        var setup = (await scope.Mfa.BeginEnrollmentAsync(user.Id, proof, current)).Data!;
        Assert.True((await scope.Db.Users.SingleAsync()).TwoFactorEnabled);
        Assert.Null((await scope.Mfa.StatusAsync(user.Id, current)).Data!.RecoveryReplacementExpiresAt);
        Assert.Equal(401, (await scope.Mfa.BeginEnrollmentAsync(user.Id, proof, current)).StatusCode);
        var confirmed = await scope.Mfa.ConfirmEnrollmentAsync(user.Id,
            new() { ChallengeId = setup.EnrollmentId, Code = harness.Code(setup.SharedKey) }, current);
        Assert.Equal(10, confirmed.Data!.Codes.Count);
        Assert.False(await scope.Sessions.ValidateAsync(current));
        harness.Clock.Advance(TimeSpan.FromSeconds(30));
        var login = await scope.GoogleLoginAsync(user.Id);
        var completed = await scope.Mfa.CompleteLoginAsync(new()
            { ChallengeId = login.Data!.Challenge!.Id, Code = harness.Code(setup.SharedKey) }, "test");
        Assert.False(completed.IsError);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FinalCodeCannotSignInAgainOrReplaceAfterExpiryOrLogoutAsync(bool logout)
    {
        using var harness = new MfaHarness();
        using MfaScope scope = harness.Scope();
        var user = await scope.AddUserAsync();
        var enrollment = await harness.EnrollAsync(scope, user);
        await SpendAllButLastAsync(scope, user.Id, enrollment.Codes);
        var proof = new TwoFactorManagementRequest { Code = enrollment.Codes[^1], UseRecoveryCode = true };
        var primary = await scope.Mfa.PasswordLoginAsync(MfaHarness.PasswordRequest(), "test");
        var signedIn = (await scope.Mfa.CompleteLoginAsync(new()
            { ChallengeId = primary.Data!.Challenge!.Id, Code = proof.Code, UseRecoveryCode = true }, "test")).Data!;
        var current = MfaHarness.Principal(signedIn);
        var login = await scope.GoogleLoginAsync(user.Id);
        Assert.Equal(400, (await scope.Mfa.CompleteLoginAsync(new()
            { ChallengeId = login.Data!.Challenge!.Id, Code = proof.Code, UseRecoveryCode = true }, "test")).StatusCode);
        Assert.Equal(401, (await scope.Mfa.BeginEnrollmentAsync(user.Id,
            new() { Code = enrollment.Codes[0], UseRecoveryCode = true }, current)).StatusCode);
        Assert.NotNull((await scope.Mfa.StatusAsync(user.Id, current)).Data!.RecoveryReplacementExpiresAt);

        if (logout)
        {
            var revoke = ActivatorUtilities.CreateInstance<RevokeSession.Handler>(scope.Services);
            await revoke.RevokeAsync(signedIn.Token, default);
        }
        else
        {
            harness.Clock.Advance(TimeSpan.FromMinutes(5));
        }
        Assert.Null((await scope.Mfa.StatusAsync(user.Id, current)).Data!.RecoveryReplacementExpiresAt);
        Assert.Equal(401, (await scope.Mfa.BeginEnrollmentAsync(user.Id, proof, current)).StatusCode);
        Assert.True(user.TwoFactorEnabled);
        Assert.Empty(await scope.Db.TwoFactorRecoveryCodes.ToListAsync());
    }

    private static async Task<ClaimsPrincipal> SpendAllButLastAsync(MfaScope scope, string userId, IReadOnlyList<string> codes)
    {
        ClaimsPrincipal previous = await LoginAsync(scope, userId, codes[0], google: true);
        for (int index = 1; index < codes.Count - 1; index++)
            previous = await LoginAsync(scope, userId, codes[index], google: true);
        Assert.Null((await scope.Mfa.StatusAsync(userId, previous)).Data!.RecoveryReplacementExpiresAt);
        return previous;
    }

    [Theory]
    [InlineData("setup", false)]
    [InlineData("confirm", false)]
    [InlineData("cancel", false)]
    [InlineData("disable", false)]
    [InlineData("regenerate", false)]
    [InlineData("setup", true)]
    [InlineData("confirm", true)]
    [InlineData("cancel", true)]
    [InlineData("disable", true)]
    [InlineData("regenerate", true)]
    public async Task ManagementRejectsRevokedVersionsAndMissingMfaWithoutConsumingProofAsync(string operation, bool missingMfa)
    {
        using var harness = new MfaHarness();
        using MfaScope setup = harness.Scope();
        ApplicationUser user = await setup.AddUserAsync();
        (_, IReadOnlyList<string> codes) = await harness.EnrollAsync(setup, user);
        ClaimsPrincipal original = await LoginAsync(setup, user.Id, codes[0]);
        ClaimsPrincipal current = original;
        ClaimsPrincipal rejected;
        if (missingMfa)
        {
            rejected = new ClaimsPrincipal(new ClaimsIdentity(original.Claims
                .Where(claim => claim.Type != AppClaimTypes.Mfa), "test"));
        }
        else
        {
            // A successful password reset revokes the original session while retaining its factor.
            var reset = await new ResetPassword.Handler(setup.Users, setup.Db).ResetPasswordAsync(new()
            {
                Email = user.Email,
                Token = await setup.Users.GeneratePasswordResetTokenAsync(user),
                Password = MfaHarness.Password
            });
            Assert.False(reset.IsError);
            current = await LoginAsync(setup, user.Id, codes[1]);
            rejected = original;
        }

        TwoFactorRequest? confirmation = null;
        if (operation is "confirm" or "cancel")
        {
            var enrollment = await setup.Mfa.BeginEnrollmentAsync(user.Id,
                new() { Code = codes[2], UseRecoveryCode = true }, current);
            Assert.False(enrollment.IsError);
            confirmation = new TwoFactorRequest
            {
                ChallengeId = enrollment.Data!.EnrollmentId,
                Code = harness.Code(enrollment.Data.SharedKey)
            };
        }

        int version = (await setup.Db.Users.AsNoTracking().SingleAsync()).AuthenticationVersion;
        string? protectedKey = (await setup.Db.TwoFactorCredentials.AsNoTracking().SingleAsync()).ProtectedKey;
        int recoveryCount = await setup.Db.TwoFactorRecoveryCodes.CountAsync();
        string[] challenges = await setup.Db.TwoFactorChallenges.OrderBy(challenge => challenge.Id)
            .Select(challenge => challenge.Id).ToArrayAsync();
        using MfaScope operationScope = harness.Scope();
        Assert.Equal(401, await ManageAsync(operationScope, operation, user.Id, rejected, codes[3], confirmation));

        using MfaScope check = harness.Scope();
        ApplicationUser saved = (await check.Users.FindByIdAsync(user.Id))!;
        Assert.True(saved.TwoFactorEnabled);
        Assert.Equal(version, saved.AuthenticationVersion);
        Assert.Equal(0, saved.AccessFailedCount);
        Assert.Equal(protectedKey, (await check.Db.TwoFactorCredentials.SingleAsync()).ProtectedKey);
        Assert.Equal(recoveryCount, await check.Db.TwoFactorRecoveryCodes.CountAsync());
        Assert.Equal(challenges, await check.Db.TwoFactorChallenges.OrderBy(challenge => challenge.Id)
            .Select(challenge => challenge.Id).ToArrayAsync());
        Assert.All(await check.Db.TwoFactorChallenges.ToListAsync(), challenge => Assert.Equal(0, challenge.Attempts));
        // The current session can use the identical proof; rejection must not burn it.
        Assert.Equal(200, await ManageAsync(check, operation, user.Id, current, codes[3], confirmation));
    }

    [PostgresMfaFact]
    public Task PreviouslyAuthenticatedGoogleSetupCannotSurviveMfaDisableAsync() =>
        VerifyQueuedGoogleManagementAsync(confirm: false);

    [PostgresMfaFact]
    public Task PreviouslyAuthenticatedConfirmationCannotConsumeANewEnrollmentAsync() =>
        VerifyQueuedGoogleManagementAsync(confirm: true);

    private static async Task VerifyQueuedGoogleManagementAsync(bool confirm)
    {
        using var harness = new MfaHarness(Environment.GetEnvironmentVariable("KRAFTER_TEST_POSTGRES")!);
        string tenantId = Guid.NewGuid().ToString();
        using MfaScope setup = harness.Scope(tenantId);
        await setup.Db.Database.MigrateAsync();
        ApplicationUser user = await setup.AddUserAsync();
        (_, IReadOnlyList<string> codes) = await harness.EnrollAsync(setup, user);
        user = (await setup.Users.FindByIdAsync(user.Id))!;
        Assert.True((await setup.Users.RemovePasswordAsync(user)).Succeeded);
        ClaimsPrincipal original = await LoginAsync(setup, user.Id, codes[0], google: true);
        using MfaScope waiting = harness.Scope(tenantId);
        // HTTP middleware accepted this principal before endpoint body binding/lock acquisition.
        // Also leave its old account tracked so validation must occur after the lock's reload.
        Assert.True(await waiting.Sessions.ValidateAsync(original));

        using MfaScope changing = harness.Scope(tenantId);
        Assert.False((await changing.Mfa.DisableAsync(user.Id,
            new() { Code = codes[1], UseRecoveryCode = true }, original)).IsError);
        int disabledVersion = (await changing.Db.Users.AsNoTracking().SingleAsync(x => x.Id == user.Id)).AuthenticationVersion;

        using MfaScope fresh = harness.Scope(tenantId);
        var login = await fresh.GoogleLoginAsync(user.Id);
        Assert.False(login.IsError);
        ClaimsPrincipal current = MfaHarness.Principal(login.Data!.Tokens!);
        TwoFactorSetupResponse? enrollment = null;
        TwoFactorManagementRequest proof = await harness.EnrollmentEmailProofAsync(fresh, user.Id, current);
        if (confirm)
        {
            var begun = await fresh.Mfa.BeginEnrollmentAsync(user.Id, proof, current);
            Assert.False(begun.IsError);
            enrollment = begun.Data!;
            Assert.Equal(401, (await waiting.Mfa.ConfirmEnrollmentAsync(user.Id,
                new() { ChallengeId = enrollment.EnrollmentId, Code = harness.Code(enrollment.SharedKey) }, original)).StatusCode);
        }
        else
        {
            Assert.Equal(401, (await waiting.Mfa.BeginEnrollmentAsync(user.Id, proof, original)).StatusCode);
        }

        using MfaScope check = harness.Scope(tenantId);
        ApplicationUser saved = (await check.Users.FindByIdAsync(user.Id))!;
        Assert.False(saved.TwoFactorEnabled);
        Assert.Equal(disabledVersion, saved.AuthenticationVersion);
        Assert.Equal(0, saved.AccessFailedCount);
        Assert.Null((await check.Db.TwoFactorCredentials.SingleAsync(x => x.UserId == user.Id)).ProtectedKey);
        Assert.Equal(0, await check.Db.TwoFactorRecoveryCodes.CountAsync(x => x.UserId == user.Id));
        Assert.Equal(1, await check.Db.TwoFactorChallenges.CountAsync(x => x.UserId == user.Id));
        Assert.All(await check.Db.TwoFactorChallenges.Where(x => x.UserId == user.Id).ToListAsync(),
            challenge => Assert.Equal(0, challenge.Attempts));

        if (enrollment is null)
        {
            var begun = await check.Mfa.BeginEnrollmentAsync(user.Id, proof, current);
            Assert.False(begun.IsError);
            enrollment = begun.Data!;
        }
        // A fresh Google session can still enroll one authenticator and receive its recovery batch.
        var completed = await check.Mfa.ConfirmEnrollmentAsync(user.Id,
            new() { ChallengeId = enrollment.EnrollmentId, Code = harness.Code(enrollment.SharedKey) }, current);
        Assert.False(completed.IsError);
        Assert.Equal(10, completed.Data!.Codes.Count);
        Assert.Equal(1, await check.Db.TwoFactorCredentials.CountAsync(x => x.UserId == user.Id));
        Assert.Equal(disabledVersion + 1, (await check.Db.Users.AsNoTracking().SingleAsync(x => x.Id == user.Id)).AuthenticationVersion);
    }

    private static async Task<ClaimsPrincipal> LoginAsync(MfaScope scope, string userId, string code, bool google = false)
    {
        var primary = google
            ? await scope.GoogleLoginAsync(userId)
            : await scope.Mfa.PasswordLoginAsync(MfaHarness.PasswordRequest(), "test");
        Assert.False(primary.IsError);
        var completed = await scope.Mfa.CompleteLoginAsync(new()
        { ChallengeId = primary.Data!.Challenge!.Id, Code = code, UseRecoveryCode = true }, "test");
        Assert.False(completed.IsError);
        return MfaHarness.Principal(completed.Data!);
    }

    private static async Task<int> ManageAsync(MfaScope scope, string operation, string userId,
        ClaimsPrincipal principal, string recoveryCode, TwoFactorRequest? confirmation)
    {
        var proof = new TwoFactorManagementRequest { Code = recoveryCode, UseRecoveryCode = true };
        return operation switch
        {
            "setup" => (await scope.Mfa.BeginEnrollmentAsync(userId, proof, principal)).StatusCode,
            "confirm" => (await scope.Mfa.ConfirmEnrollmentAsync(userId, confirmation!, principal)).StatusCode,
            "cancel" => (await scope.Mfa.CancelEnrollmentAsync(userId, new() { EnrollmentId = confirmation!.ChallengeId }, principal)).StatusCode,
            "disable" => (await scope.Mfa.DisableAsync(userId, proof, principal)).StatusCode,
            "regenerate" => (await scope.Mfa.RegenerateAsync(userId, proof, principal)).StatusCode,
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
    }
}
