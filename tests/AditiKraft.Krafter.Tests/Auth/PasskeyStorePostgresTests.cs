using System.Security.Cryptography;
using System.Text.Json;
using AditiKraft.Krafter.Backend.Features.Auth.Common;
using AditiKraft.Krafter.Backend.Features.Users.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace AditiKraft.Krafter.Tests.Auth;

[Collection("MFA PostgreSQL")]
public sealed class PasskeyStorePostgresTests
{
    [PostgresMfaFact]
    public async Task CredentialOwnershipIsTenantScopedAndCredentialIdsAreGloballyUnique()
    {
        using var harness = new MfaHarness(Environment.GetEnvironmentVariable("KRAFTER_TEST_POSTGRES")!);
        using MfaScope first = harness.Scope(Guid.NewGuid().ToString());
        using MfaScope second = harness.Scope(Guid.NewGuid().ToString());
        await first.Db.Database.MigrateAsync();
        ApplicationUser alice = await first.AddUserAsync();
        ApplicationUser bob = await second.AddUserAsync();
        UserPasskeyInfo credential = NewCredential();
        var firstStore = first.Services.GetRequiredService<PasskeyCeremonies>();
        var secondStore = second.Services.GetRequiredService<PasskeyCeremonies>();
        firstStore.AddRegistration(alice, credential);
        await first.Db.SaveChangesAsync();
        string json = JsonSerializer.Serialize(new { id = WebEncoders.Base64UrlEncode(credential.CredentialId) });
        Assert.Equal(alice.Id, await firstStore.GetLoginUserIdAsync(json, default));
        Assert.Null(await secondStore.GetLoginUserIdAsync(json, default));
        Assert.Null(await second.Users.FindByPasskeyIdAsync(credential.CredentialId));
        secondStore.AddRegistration(bob, credential);
        DbUpdateException error = await Assert.ThrowsAsync<DbUpdateException>(() => second.Db.SaveChangesAsync());
        PostgresException conflict = Assert.IsType<PostgresException>(error.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, conflict.SqlState);
        Assert.Equal("PK_AspNetUserPasskeys", conflict.ConstraintName);
        Assert.Equal(alice.Id, (await first.Users.FindByPasskeyIdAsync(credential.CredentialId))!.Id);
    }

    [PostgresMfaFact]
    public async Task IdentityUpdatesPasskeyMetadataAndRemovesTheEntireCredential()
    {
        using var harness = new MfaHarness(Environment.GetEnvironmentVariable("KRAFTER_TEST_POSTGRES")!);
        string tenantId = Guid.NewGuid().ToString();
        using MfaScope setup = harness.Scope(tenantId);
        await setup.Db.Database.MigrateAsync();
        ApplicationUser user = await setup.AddUserAsync();
        UserPasskeyInfo credential = NewCredential();
        setup.Services.GetRequiredService<PasskeyCeremonies>().AddRegistration(user, credential);
        await setup.Db.SaveChangesAsync();

        using MfaScope update = harness.Scope(tenantId);
        ApplicationUser owner = (await update.Users.FindByIdAsync(user.Id))!;
        UserPasskeyInfo saved = Assert.Single(await update.Users.GetPasskeysAsync(owner));
        saved.Name = "Work laptop";
        saved.SignCount++;
        Assert.True((await update.Users.AddOrUpdatePasskeyAsync(owner, saved)).Succeeded);

        using MfaScope remove = harness.Scope(tenantId);
        ApplicationUser account = (await remove.Users.FindByIdAsync(user.Id))!;
        UserPasskeyInfo renamed = Assert.Single(await remove.Users.GetPasskeysAsync(account));
        Assert.Equal("Work laptop", renamed.Name);
        Assert.Equal(1u, renamed.SignCount);
        Assert.Equal(credential.PublicKey, renamed.PublicKey);
        Assert.True((await remove.Users.RemovePasskeyAsync(account, credential.CredentialId)).Succeeded);
        Assert.False(await remove.Db.UserPasskeys.IgnoreQueryFilters()
            .AnyAsync(key => key.CredentialId.SequenceEqual(credential.CredentialId)));
    }

    private static UserPasskeyInfo NewCredential() =>
        new(RandomNumberGenerator.GetBytes(32), [1, 2, 3], DateTimeOffset.UtcNow, 0, ["internal"],
            true, false, false, [4], [5]) { Name = "Personal laptop" };
}
