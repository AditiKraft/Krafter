using System.Security.Claims;
using AditiKraft.Krafter.Backend.Features.Auth;
using AditiKraft.Krafter.Backend.Features.Auth.Common;
using AditiKraft.Krafter.Backend.Features.Users.Common;
using AditiKraft.Krafter.Contracts.Contracts.Auth;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AditiKraft.Krafter.Tests.Auth;

[Collection("MFA PostgreSQL")]
public sealed class PasskeyManagementTests
{
    [PostgresMfaFact]
    public async Task ManagementShowsAndRenamesOnlyTheCurrentUsersPasskeys()
    {
        using var harness = new MfaHarness(Environment.GetEnvironmentVariable("KRAFTER_TEST_POSTGRES"));
        using MfaScope scope = harness.Scope(Guid.NewGuid().ToString("N"));
        await scope.Db.Database.MigrateAsync();
        ApplicationUser owner = await scope.AddUserAsync();
        var peer = new ApplicationUser { Id = Guid.NewGuid().ToString(), UserName = "peer@example.com",
            Email = "peer@example.com", IsActive = true };
        Assert.True((await scope.Users.CreateAsync(peer, MfaHarness.Password)).Succeeded);
        string key = await AddPasskeyAsync(scope, owner);
        var ownerSession = await harness.ManagementPrincipalAsync(scope, owner.Id);
        var peerSession = await harness.ManagementPrincipalAsync(scope, peer.Id);
        var list = ActivatorUtilities.CreateInstance<GetUserPasskeys.Handler>(scope.Services);
        var rename = ActivatorUtilities.CreateInstance<RenamePasskey.Handler>(scope.Services);
        var delete = ActivatorUtilities.CreateInstance<DeletePasskey.Handler>(scope.Services);
        var change = new RenamePasskeyRequest { CredentialId = key, Name = "  Laptop  " };

        Assert.Empty((await list.GetAsync(peerSession, default)).Data!);
        Assert.Equal(404, (await rename.RenameAsync(peerSession, change, default)).StatusCode);
        Assert.Equal(404, (await delete.DeleteAsync(peerSession, new() { CredentialId = key,
            Proof = new() { Password = MfaHarness.Password } }, default)).StatusCode);
        Assert.Equal("Phone", Assert.Single((await list.GetAsync(ownerSession, default)).Data!).Name);
        Assert.False((await rename.RenameAsync(ownerSession, change, default)).IsError);
        UserPasskeyDto updated = Assert.Single((await list.GetAsync(ownerSession, default)).Data!);
        Assert.Equal(key, updated.CredentialId);
        Assert.Equal("Laptop", updated.Name);
    }

    [PostgresMfaFact]
    public async Task IncorrectRegistrationProofReturnsForbiddenAndCountsOneFailedAttempt()
    {
        using var harness = new MfaHarness(Environment.GetEnvironmentVariable("KRAFTER_TEST_POSTGRES"));
        using MfaScope scope = harness.Scope(Guid.NewGuid().ToString("N"));
        await scope.Db.Database.MigrateAsync();
        ApplicationUser user = await scope.AddUserAsync();
        var login = await scope.Mfa.PasswordLoginAsync(MfaHarness.PasswordRequest(), "test");
        var principal = MfaHarness.Principal(login.Data!.Tokens!);
        var begin = ActivatorUtilities.CreateInstance<BeginPasskeyRegistration.Handler>(scope.Services);

        var empty = await begin.BeginAsync(principal, new(), AuthTransactionStore.NewSecret(), default);
        Assert.Equal(403, empty.StatusCode);
        Assert.Equal(0, await scope.Db.Users.Where(x => x.Id == user.Id).Select(x => x.AccessFailedCount).SingleAsync());

        var result = await begin.BeginAsync(principal, new() { Password = "incorrect" },
            AuthTransactionStore.NewSecret(), default);

        Assert.Equal(403, result.StatusCode);
        Assert.Null(result.Data);
        Assert.Equal(1, await scope.Db.Users.Where(x => x.Id == user.Id).Select(x => x.AccessFailedCount).SingleAsync());
    }

    [PostgresMfaFact]
    public async Task PasskeyChangesLeaveTheLastRecoveryCodeAvailableForSignInAsync()
    {
        using var harness = new MfaHarness(Environment.GetEnvironmentVariable("KRAFTER_TEST_POSTGRES"));
        using MfaScope scope = harness.Scope(Guid.NewGuid().ToString("N"));
        await scope.Db.Database.MigrateAsync();
        ApplicationUser user = await scope.AddUserAsync();
        string key = await AddPasskeyAsync(scope, user);
        (_, var codes) = await harness.EnrollAsync(scope, user);

        async Task<ClaimsPrincipal> SignInAsync(string code)
        {
            var login = await scope.GoogleLoginAsync(user.Id);
            var verified = await scope.Mfa.CompleteLoginAsync(new()
            {
                ChallengeId = login.Data!.Challenge!.Id, Code = code, UseRecoveryCode = true
            }, "test");
            Assert.False(verified.IsError, verified.Message);
            return MfaHarness.Principal(verified.Data!);
        }

        foreach (string code in codes.SkipLast(2)) await SignInAsync(code);
        var session = await SignInAsync(codes[^2]);
        var proof = new TwoFactorManagementRequest { Code = codes[^1], UseRecoveryCode = true };
        var begin = ActivatorUtilities.CreateInstance<BeginPasskeyRegistration.Handler>(scope.Services);
        var delete = ActivatorUtilities.CreateInstance<DeletePasskey.Handler>(scope.Services);

        var registration = await begin.BeginAsync(session, proof, AuthTransactionStore.NewSecret(), default);
        Assert.Equal(403, registration.StatusCode);
        Assert.Null(registration.Data);
        var removal = await delete.DeleteAsync(session, new() { CredentialId = key, Proof = proof }, default);
        Assert.Equal(403, removal.StatusCode);
        Assert.True(await scope.Sessions.ValidateAsync(session));
        Assert.Single(await scope.Users.GetPasskeysAsync(user));
        Assert.Equal(1, (await scope.Mfa.StatusAsync(user.Id)).Data!.RecoveryCodesRemaining);
        await SignInAsync(codes[^1]);
    }

    [PostgresMfaFact]
    public async Task RemovingAPasskeyRequiresCurrentSessionAndEnrolledFactor()
    {
        using var harness = new MfaHarness(Environment.GetEnvironmentVariable("KRAFTER_TEST_POSTGRES"));
        using MfaScope scope = harness.Scope(Guid.NewGuid().ToString("N"));
        await scope.Db.Database.MigrateAsync();
        ApplicationUser user = await scope.AddUserAsync();
        string key = await AddPasskeyAsync(scope, user);
        ClaimsPrincipal oldSession = await harness.ManagementPrincipalAsync(scope, user.Id);
        (_, var recoveryCodes) = await harness.EnrollAsync(scope, user);
        var login = await scope.Mfa.PasswordLoginAsync(MfaHarness.PasswordRequest(), "test");
        var verified = await scope.Mfa.CompleteLoginAsync(new()
        {
            ChallengeId = login.Data!.Challenge!.Id, Code = recoveryCodes[0], UseRecoveryCode = true
        }, "test");
        var currentSession = MfaHarness.Principal(verified.Data!);
        var delete = ActivatorUtilities.CreateInstance<DeletePasskey.Handler>(scope.Services);
        var proof = new DeletePasskeyRequest
        {
            CredentialId = key, Proof = new() { Code = recoveryCodes[1], UseRecoveryCode = true }
        };

        Assert.Equal(401, (await delete.DeleteAsync(oldSession, proof, default)).StatusCode);
        Assert.Equal(403, (await delete.DeleteAsync(currentSession, new() { CredentialId = key,
            Proof = new() { Password = MfaHarness.Password } }, default)).StatusCode);
        Assert.Equal(0, await scope.Db.Users.Where(x => x.Id == user.Id).Select(x => x.AccessFailedCount).SingleAsync());
        var list = ActivatorUtilities.CreateInstance<GetUserPasskeys.Handler>(scope.Services);
        Assert.Single((await list.GetAsync(currentSession, default)).Data!);

        Assert.False((await delete.DeleteAsync(currentSession, proof, default)).IsError);
        Assert.False(await scope.Sessions.ValidateAsync(currentSession));
        Assert.Empty(await scope.Users.GetPasskeysAsync(user));
    }

    private static async Task<string> AddPasskeyAsync(MfaScope scope, ApplicationUser owner)
    {
        byte[] id = Guid.NewGuid().ToByteArray();
        var key = new UserPasskeyInfo(id, [1, 2, 3], DateTimeOffset.UtcNow, 0, ["internal"], true,
            true, true, [], []) { Name = "Phone" };
        scope.Services.GetRequiredService<PasskeyCeremonies>().AddRegistration(owner, key);
        await scope.Db.SaveChangesAsync();
        scope.Db.ChangeTracker.Clear();
        return WebEncoders.Base64UrlEncode(id);
    }
}
