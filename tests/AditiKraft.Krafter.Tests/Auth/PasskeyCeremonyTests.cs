using System.Text.Json;
using AditiKraft.Krafter.Backend.Features.Auth.Common;
using AditiKraft.Krafter.Backend.Features.Users.Common;
using AditiKraft.Krafter.Backend.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AditiKraft.Krafter.Tests.Auth;

[Collection("Google OAuth PostgreSQL")]
public sealed class PasskeyCeremonyTests
{
    [Theory]
    [InlineData("https://blue.example.test:7443", false, null, true)]
    [InlineData("https://green.example.test:7443", false, null, false)]
    [InlineData("https://blue.example.test", false, null, false)]
    [InlineData("http://blue.example.test:7443", false, null, false)]
    [InlineData("https://blue.example.test:7443", true, "https://blue.example.test:7443", false)]
    public async Task OriginValidationRequiresTheConfiguredSchemeHostAndPort(string origin, bool crossOrigin,
        string? topOrigin, bool expected)
    {
        var options = new IdentityPasskeyOptions();
        PasskeyCeremonies.ConfigureOptions(options);
        var context = new DefaultHttpContext();
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("blue.example.test", 7443);

        bool accepted = await options.ValidateOrigin!(new PasskeyOriginValidationContext
        {
            HttpContext = context, Origin = origin, CrossOrigin = crossOrigin, TopOrigin = topOrigin
        });

        Assert.Equal(expected, accepted);
    }

    [OAuthPostgresFact]
    public async Task RegistrationIsBoundToTheStartingBrowserTenantAccountVersionEmailAndSession()
    {
        using var harness = new MfaHarness();
        using MfaScope blue = harness.Scope("blue");
        using MfaScope green = harness.Scope("green");
        ApplicationUser user = await blue.AddUserAsync();
        await using var state = TransactionDatabase();
        await state.Database.MigrateAsync();
        var store = new AuthTransactionStore(state, new EphemeralDataProtectionProvider(), harness.Clock);
        var ceremonies = ActivatorUtilities.CreateInstance<PasskeyCeremonies>(blue.Services, store);
        var otherTenant = ActivatorUtilities.CreateInstance<PasskeyCeremonies>(green.Services, store);
        string browser = AuthTransactionStore.NewSecret();
        string session = Guid.NewGuid().ToString("N");

        var registration = await ceremonies.BeginRegistrationAsync(user, session, browser, default);
        using var options = JsonDocument.Parse(registration.OptionsJson);
        var root = options.RootElement;
        Assert.Equal("blue.example.test", root.GetProperty("rp").GetProperty("id").GetString());
        Assert.Equal("required", root.GetProperty("authenticatorSelection").GetProperty("userVerification").GetString());
        Assert.Equal("required", root.GetProperty("authenticatorSelection").GetProperty("residentKey").GetString());
        string rowId = AuthTransactionStore.Hash(registration.CeremonyId);

        async Task RejectWithoutConsuming(PasskeyCeremonies endpoint, string binding, string proof)
        {
            Assert.Null(await endpoint.FinishRegistrationAsync(user, binding, proof, registration.CeremonyId, "{}", default));
            Assert.True(await state.GoogleLoginTransactions.AnyAsync(row => row.Id == rowId));
        }

        await RejectWithoutConsuming(ceremonies, session, AuthTransactionStore.NewSecret());
        await RejectWithoutConsuming(ceremonies, Guid.NewGuid().ToString("N"), browser);
        await RejectWithoutConsuming(otherTenant, session, browser);
        user.AuthenticationVersion++;
        await RejectWithoutConsuming(ceremonies, session, browser);
        user.AuthenticationVersion--;
        string? originalEmail = user.NormalizedEmail;
        user.NormalizedEmail = "CHANGED@EXAMPLE.COM";
        await RejectWithoutConsuming(ceremonies, session, browser);
        user.NormalizedEmail = originalEmail;

        Assert.Null(await ceremonies.FinishLoginAsync(user, browser, registration.CeremonyId, "{}", default));
        Assert.True(await state.GoogleLoginTransactions.AnyAsync(row => row.Id == rowId));

        // Once the matching request reaches Identity, even an invalid credential spends the challenge.
        Assert.Null(await ceremonies.FinishRegistrationAsync(user, session, browser, registration.CeremonyId, "{}", default));
        Assert.False(await state.GoogleLoginTransactions.AnyAsync(row => row.Id == rowId));
        Assert.Null(await ceremonies.FinishRegistrationAsync(user, session, browser, registration.CeremonyId, "{}", default));
    }

    [OAuthPostgresFact]
    public async Task DiscoverableLoginRequestsFreshChallengesForTheTenant()
    {
        using var harness = new MfaHarness();
        using MfaScope scope = harness.Scope("blue");
        await using var state = TransactionDatabase();
        await state.Database.MigrateAsync();
        var store = new AuthTransactionStore(state, new EphemeralDataProtectionProvider(), harness.Clock);
        var ceremonies = ActivatorUtilities.CreateInstance<PasskeyCeremonies>(scope.Services, store);
        string browser = AuthTransactionStore.NewSecret();

        var first = await ceremonies.BeginLoginAsync(browser, default);
        var second = await ceremonies.BeginLoginAsync(browser, default);
        using var firstOptions = JsonDocument.Parse(first.OptionsJson);
        using var secondOptions = JsonDocument.Parse(second.OptionsJson);
        var root = firstOptions.RootElement;
        Assert.Equal("blue.example.test", root.GetProperty("rpId").GetString());
        Assert.Equal("required", root.GetProperty("userVerification").GetString());
        Assert.Equal(0, root.GetProperty("allowCredentials").GetArrayLength());
        Assert.NotEqual(root.GetProperty("challenge").GetString(), secondOptions.RootElement.GetProperty("challenge").GetString());

    }

    private static TenantDbContext TransactionDatabase() => new(new DbContextOptionsBuilder<TenantDbContext>()
        .UseNpgsql(Environment.GetEnvironmentVariable("KRAFTER_TEST_OAUTH_POSTGRES")!).Options);
}
