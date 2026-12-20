using AditiKraft.Krafter.Backend.Common.Auth;
using AditiKraft.Krafter.Backend.Features.Users;
using AditiKraft.Krafter.Backend.Features.Users.Common;
using AditiKraft.Krafter.Contracts.Contracts.Auth;
using AditiKraft.Krafter.Tests.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AditiKraft.Krafter.Tests.Users;

public sealed class UserEmailChangeTests
{
    [Fact]
    public async Task ProfileEmailChangeInvalidatesPreviouslyIssuedPasswordResetToken()
    {
        using var harness = new MfaHarness();
        using MfaScope scope = harness.Scope();
        ApplicationUser user = await scope.AddUserAsync();
        string token = await scope.Users.GeneratePasswordResetTokenAsync(user);
        string? stamp = user.SecurityStamp;
        int version = user.AuthenticationVersion;
        var current = (CurrentUser)scope.Services.GetRequiredService<ICurrentUser>();
        current.SetCurrentUser(DomainTestServices.Principal(user.Id));
        var mutations = ActivatorUtilities.CreateInstance<UserMutationService>(scope.Services, new DomainJobs());

        var changed = await mutations.UpdateAsync(user.Id,
            new() { FirstName = "First", LastName = "Last", Email = "changed@example.com" }, CancellationToken.None);
        Assert.False(changed.IsError, changed.Message);

        using MfaScope fresh = harness.Scope();
        ApplicationUser saved = await fresh.Db.Users.SingleAsync();
        Assert.Equal("changed@example.com", saved.Email);
        Assert.NotEqual(stamp, saved.SecurityStamp);
        Assert.Equal(version + 1, saved.AuthenticationVersion);
        var reset = new ResetPassword.Handler(fresh.Users, fresh.Db);
        var rejected = await reset.ResetPasswordAsync(new()
        { Email = saved.Email, Token = token, Password = "ChangedPassword1!" });
        Assert.Equal(400, rejected.StatusCode);
        saved = await fresh.Db.Users.SingleAsync();
        Assert.Equal(version + 1, saved.AuthenticationVersion);
        Assert.True(await fresh.Users.CheckPasswordAsync(saved, MfaHarness.Password));
        var accepted = await reset.ResetPasswordAsync(new()
        { Email = saved.Email, Token = await fresh.Users.GeneratePasswordResetTokenAsync(saved), Password = "ChangedPassword1!" });
        Assert.False(accepted.IsError, accepted.Message);
    }

    [Fact]
    public async Task TenantEmailChangeInvalidatesPendingGoogleOnlySetupEvenForANewSession()
    {
        using var harness = new MfaHarness();
        using MfaScope scope = harness.Scope();
        ApplicationUser user = await scope.AddUserAsync();
        Assert.True((await scope.Users.RemovePasswordAsync(user)).Succeeded);
        var original = MfaHarness.Principal((await scope.GoogleLoginAsync(user.Id)).Data!.Tokens!);
        var proof = await harness.EnrollmentEmailProofAsync(scope, user.Id, original);
        var setup = await scope.Mfa.BeginEnrollmentAsync(user.Id, proof, original);
        Assert.False(setup.IsError, setup.Message);
        var confirmation = new TwoFactorRequest
        { ChallengeId = setup.Data!.EnrollmentId, Code = harness.Code(setup.Data.SharedKey) };

        using MfaScope editing = harness.Scope();
        var mutations = ActivatorUtilities.CreateInstance<UserMutationService>(editing.Services, new DomainJobs());
        var changed = await mutations.UpdateEmailAsync(user.Id, "changed@example.com", CancellationToken.None);
        Assert.False(changed.IsError, changed.Message);

        using MfaScope fresh = harness.Scope();
        Assert.False(await fresh.Sessions.ValidateAsync(original));
        Assert.Equal(401, (await fresh.Mfa.ConfirmEnrollmentAsync(user.Id, confirmation, original)).StatusCode);
        var current = MfaHarness.Principal((await fresh.GoogleLoginAsync(user.Id)).Data!.Tokens!);
        Assert.True(await fresh.Sessions.ValidateAsync(current));
        Assert.Equal(401, (await fresh.Mfa.ConfirmEnrollmentAsync(user.Id, confirmation, current)).StatusCode);
        Assert.False((await fresh.Db.Users.AsNoTracking().SingleAsync()).TwoFactorEnabled);
        Assert.Empty(await fresh.Db.TwoFactorCredentials.ToListAsync());
        Assert.Empty(await fresh.Db.TwoFactorRecoveryCodes.ToListAsync());
    }
}
