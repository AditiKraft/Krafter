using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using AditiKraft.Krafter.Backend.Features.Auth;
using AditiKraft.Krafter.Backend.Web.Authentication;
using AditiKraft.Krafter.Contracts.Common.Auth;
using AditiKraft.Krafter.Contracts.Common.Models;
using AditiKraft.Krafter.Contracts.Contracts.Auth;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AditiKraft.Krafter.Tests.Auth;

[Collection("MFA PostgreSQL")]
public sealed class TwoFactorLifecycleTests
{
    [PostgresMfaFact]
    public async Task PasswordAccountCanEnrollSignInRefreshRecoverAndDisableMfaAsync()
    {
        using var harness = new MfaHarness(Environment.GetEnvironmentVariable("KRAFTER_TEST_POSTGRES")!);
        string tenant = Guid.NewGuid().ToString();
        string userId;
        using (MfaScope seed = harness.Scope(tenant))
        {
            await seed.Db.Database.MigrateAsync();
            userId = (await seed.AddUserAsync()).Id;
        }

        var options = new JwtBearerOptions();
        new ConfigureJwtBearerOptions(harness.Services.GetRequiredService<IOptions<JwtSettings>>())
            .Configure(JwtBearerDefaults.AuthenticationScheme, options);
        var jwt = new JwtSecurityTokenHandler { MapInboundClaims = options.MapInboundClaims };

        // Use a fresh Identity and EF scope per operation so only committed state carries forward.
        async Task<T> RunAsync<T>(Func<MfaScope, Task<T>> operation)
        {
            using MfaScope scope = harness.Scope(tenant);
            return await operation(scope);
        }

        async Task<ClaimsPrincipal> ValidateAsync(TokenResponse tokens, bool mfa)
        {
            ClaimsPrincipal principal = jwt.ValidateToken(tokens.Token, options.TokenValidationParameters, out _);
            Assert.Equal(userId, principal.FindFirstValue(ClaimTypes.NameIdentifier));
            Assert.Equal(tenant, principal.FindFirstValue(AppClaimTypes.TenantId));
            Assert.Equal("pwd", principal.FindFirstValue(AppClaimTypes.AuthenticationMethod));
            Assert.Equal(mfa ? "true" : "false", principal.FindFirstValue(AppClaimTypes.Mfa));
            Assert.True(await RunAsync(s => s.Sessions.ValidateAsync(principal)));
            return principal;
        }

        async Task<LoginResponse> LoginAsync() =>
            Success(await RunAsync(s => s.Mfa.PasswordLoginAsync(MfaHarness.PasswordRequest(), "test")));

        async Task<string> ChallengeAsync()
        {
            LoginResponse pending = await LoginAsync();
            Assert.True(pending.RequiresTwoFactor);
            Assert.Null(pending.Tokens);
            return pending.Challenge!.Id;
        }

        Task<Response<TokenResponse>> RecoverAsync(string challengeId, string code) =>
            RunAsync(s => s.Mfa.CompleteLoginAsync(new()
            { ChallengeId = challengeId, Code = code, UseRecoveryCode = true }, "test"));

        Task<Response<TokenResponse>> RefreshAsync(TokenResponse pair) =>
            RunAsync(s => ActivatorUtilities.CreateInstance<RefreshToken.Handler>(s.Services)
                .RefreshTokenAsync(new() { Token = pair.Token, RefreshToken = pair.RefreshToken }, "test", CancellationToken.None));

        LoginResponse first = await LoginAsync();
        Assert.True(first.IsCompleted);
        ClaimsPrincipal password = await ValidateAsync(first.Tokens!, mfa: false);
        var setup = Success(await RunAsync(s => s.Mfa.BeginEnrollmentAsync(userId,
            new() { Password = MfaHarness.Password }, password)));
        var enrolled = Success(await RunAsync(s => s.Mfa.ConfirmEnrollmentAsync(userId,
            new() { ChallengeId = setup.EnrollmentId, Code = harness.Code(setup.SharedKey) }, password)));
        Assert.Equal(10, enrolled.Codes.Count);
        Assert.False(await RunAsync(s => s.Sessions.ValidateAsync(password)));
        Assert.Equal(401, (await RefreshAsync(first.Tokens!)).StatusCode);

        string challenge = await ChallengeAsync();
        harness.Clock.Advance(TimeSpan.FromSeconds(30));
        var totp = new TwoFactorRequest { ChallengeId = challenge, Code = harness.Code(setup.SharedKey) };
        TokenResponse signedIn = Success(await RunAsync(s => s.Mfa.CompleteLoginAsync(totp, "test")));
        ClaimsPrincipal verified = await ValidateAsync(signedIn, mfa: true);
        Assert.Equal(401, (await RunAsync(s => s.Mfa.CompleteLoginAsync(totp, "test"))).StatusCode);

        TokenResponse rotated = Success(await RefreshAsync(signedIn));
        Assert.NotEqual(signedIn.RefreshToken, rotated.RefreshToken);
        ClaimsPrincipal refreshed = await ValidateAsync(rotated, mfa: true);
        Assert.Equal(verified.FindFirstValue(AppClaimTypes.AuthenticationTime), refreshed.FindFirstValue(AppClaimTypes.AuthenticationTime));
        Assert.Equal(401, (await RefreshAsync(signedIn)).StatusCode);

        // Cancelling a replacement must retire the setup without refunding the recovery code.
        var replacement = Success(await RunAsync(s => s.Mfa.BeginEnrollmentAsync(userId,
            new() { Code = enrolled.Codes[0], UseRecoveryCode = true }, refreshed)));
        var cancel = await RunAsync(s => s.Mfa.CancelEnrollmentAsync(userId,
            new() { EnrollmentId = replacement.EnrollmentId }, refreshed));
        Assert.False(cancel.IsError);
        Assert.Equal(401, (await RunAsync(s => s.Mfa.ConfirmEnrollmentAsync(userId,
            new() { ChallengeId = replacement.EnrollmentId, Code = harness.Code(replacement.SharedKey) }, refreshed))).StatusCode);
        Assert.Equal(9, Success(await RunAsync(s => s.Mfa.StatusAsync(userId))).RecoveryCodesRemaining);

        string recoveryChallenge = await ChallengeAsync();
        Assert.Equal(400, (await RecoverAsync(recoveryChallenge, enrolled.Codes[0])).StatusCode);
        TokenResponse recovered = Success(await RecoverAsync(recoveryChallenge, enrolled.Codes[1]));
        ClaimsPrincipal recovery = await ValidateAsync(recovered, mfa: true);
        Assert.Equal(8, Success(await RunAsync(s => s.Mfa.StatusAsync(userId))).RecoveryCodesRemaining);

        var regenerated = Success(await RunAsync(s => s.Mfa.RegenerateAsync(userId,
            new() { Code = enrolled.Codes[2], UseRecoveryCode = true }, recovery)));
        Assert.Equal(10, regenerated.Codes.Count);
        Assert.False(await RunAsync(s => s.Sessions.ValidateAsync(recovery)));
        Assert.Equal(401, (await RefreshAsync(recovered)).StatusCode);

        string nextChallenge = await ChallengeAsync();
        Assert.Equal(400, (await RecoverAsync(nextChallenge, enrolled.Codes[3])).StatusCode);
        TokenResponse current = Success(await RecoverAsync(nextChallenge, regenerated.Codes[0]));
        ClaimsPrincipal currentPrincipal = await ValidateAsync(current, mfa: true);
        var disabled = await RunAsync(s => s.Mfa.DisableAsync(userId,
            new() { Code = regenerated.Codes[1], UseRecoveryCode = true }, currentPrincipal));
        Assert.False(disabled.IsError);
        Assert.False(await RunAsync(s => s.Sessions.ValidateAsync(currentPrincipal)));
        Assert.Equal(401, (await RefreshAsync(current)).StatusCode);

        LoginResponse final = await LoginAsync();
        Assert.True(final.IsCompleted);
        Assert.Null(final.Challenge);
        await ValidateAsync(final.Tokens!, mfa: false);
        var status = Success(await RunAsync(s => s.Mfa.StatusAsync(userId)));
        Assert.False(status.IsEnabled);
        Assert.Equal(0, status.RecoveryCodesRemaining);
    }

    private static T Success<T>(Response<T> result) where T : class
    {
        Assert.False(result.IsError, result.Message);
        return Assert.IsType<T>(result.Data);
    }
}
