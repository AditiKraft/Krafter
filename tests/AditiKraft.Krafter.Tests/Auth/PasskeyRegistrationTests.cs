using System.Formats.Cbor;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AditiKraft.Krafter.Backend.Features.Auth;
using AditiKraft.Krafter.Backend.Features.Auth.Common;
using AditiKraft.Krafter.Backend.Features.Users.Common;
using AditiKraft.Krafter.Backend.Infrastructure.Persistence;
using AditiKraft.Krafter.Contracts.Common;
using AditiKraft.Krafter.Contracts.Contracts.Auth;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace AditiKraft.Krafter.Tests.Auth;

[Collection("MFA PostgreSQL")]
public sealed class PasskeyRegistrationTests : IDisposable
{
    private readonly string tenantId = Guid.NewGuid().ToString("N");
    private readonly string browser = AuthTransactionStore.NewSecret();
    private readonly FailRevocation failure = new();
    private readonly MfaHarness harness;
    private readonly MfaScope scope;
    private readonly TenantDbContext state;
    private readonly BeginPasskeyRegistration.Handler begin;
    private readonly RegisterPasskey.Handler register;

    public PasskeyRegistrationTests()
    {
        string database = PasskeyLoginTests.SingleConnectionDatabase();
        harness = new MfaHarness(database, interceptor: failure);
        scope = harness.Scope(tenantId);
        state = new TenantDbContext(new DbContextOptionsBuilder<TenantDbContext>().UseNpgsql(database).Options);
        var store = new AuthTransactionStore(state, new EphemeralDataProtectionProvider(), harness.Clock);
        var ceremonies = ActivatorUtilities.CreateInstance<PasskeyCeremonies>(scope.Services, store);
        begin = ActivatorUtilities.CreateInstance<BeginPasskeyRegistration.Handler>(scope.Services, ceremonies);
        register = ActivatorUtilities.CreateInstance<RegisterPasskey.Handler>(scope.Services, ceremonies);
    }

    [PostgresMfaFact]
    public async Task RegistrationWithOnePooledConnectionAddsTheKeyAndRevokesTheSession()
    {
        var user = await CreateUserAsync();
        var login = await scope.Mfa.PasswordLoginAsync(MfaHarness.PasswordRequest(), "test");
        var session = MfaHarness.Principal(login.Data!.Tokens!);
        var request = await BeginAsync(session, new() { Password = MfaHarness.Password });

        var result = await register.RegisterAsync(session, request, browser, default);
        Assert.False(result.IsError, result.Message);
        using var check = harness.Scope(tenantId);
        Assert.Equal(request.Name, (await check.Db.UserPasskeys.SingleAsync()).Data.Name);
        Assert.False(await check.Sessions.ValidateAsync(session));
        Assert.Null((await check.Db.UserRefreshTokens.SingleAsync(x => x.UserId == user.Id)).RefreshToken);
        Assert.Equal(400, (await register.RegisterAsync(session, request, browser, default)).StatusCode);
    }

    [PostgresMfaFact]
    public async Task FailedRevocationRollsBackTheKeyButDoesNotRestoreTheChallenge()
    {
        var user = await CreateUserAsync();
        var login = await scope.Mfa.PasswordLoginAsync(MfaHarness.PasswordRequest(), "test");
        var session = MfaHarness.Principal(login.Data!.Tokens!);
        var request = await BeginAsync(session, new() { Password = MfaHarness.Password });
        failure.Enabled = true;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            register.RegisterAsync(session, request, browser, default));
        Assert.Equal("Simulated revocation failure", error.Message);
        using var check = harness.Scope(tenantId);
        Assert.False(await check.Db.UserPasskeys.AnyAsync());
        Assert.True(await check.Sessions.ValidateAsync(session));
        var token = await check.Db.UserRefreshTokens.SingleAsync(x => x.UserId == user.Id);
        Assert.Equal(login.Data.Tokens!.RefreshToken, token.RefreshToken);
        Assert.Equal(400, (await register.RegisterAsync(session, request, browser, default)).StatusCode);
    }

    [PostgresMfaFact]
    public async Task AnotherSignInSpendingTheLastCodeDuringThePromptPreventsRegistration()
    {
        var user = await CreateUserAsync();
        (_, var codes) = await harness.EnrollAsync(scope, user);
        async Task<ClaimsPrincipal> SignInAsync(string code)
        {
            using var device = harness.Scope(tenantId);
            var login = await device.GoogleLoginAsync(user.Id);
            var verified = await device.Mfa.CompleteLoginAsync(new()
            {
                ChallengeId = login.Data!.Challenge!.Id, Code = code, UseRecoveryCode = true
            }, "test");
            Assert.False(verified.IsError, verified.Message);
            return MfaHarness.Principal(verified.Data!);
        }

        foreach (string code in codes.SkipLast(3)) await SignInAsync(code);
        var session = await SignInAsync(codes[^3]);
        var request = await BeginAsync(session, new() { Code = codes[^2], UseRecoveryCode = true });
        var otherDevice = await SignInAsync(codes[^1]);

        var result = await register.RegisterAsync(session, request, browser, default);
        Assert.Equal(403, result.StatusCode);
        using var check = harness.Scope(tenantId);
        Assert.False(await check.Db.UserPasskeys.AnyAsync());
        Assert.True(await check.Sessions.ValidateAsync(otherDevice));
        Assert.False(await check.Db.TwoFactorRecoveryCodes.AnyAsync());
    }

    private async Task<ApplicationUser> CreateUserAsync()
    {
        await scope.Db.Database.MigrateAsync();
        await state.Database.MigrateAsync();
        return await scope.AddUserAsync();
    }

    private async Task<PasskeyRegistrationRequest> BeginAsync(ClaimsPrincipal session, TwoFactorManagementRequest proof)
    {
        var options = await begin.BeginAsync(session, proof, browser, default);
        Assert.False(options.IsError, options.Message);
        Uri origin = scope.Services.GetRequiredService<AppUrls>().GetTenantUiUri(tenantId);
        return new()
        {
            Name = "Test device", CeremonyId = options.Data!.CeremonyId,
            CredentialJson = Attestation(origin, options.Data.OptionsJson)
        };
    }

    private static string Attestation(Uri origin, string optionsJson)
    {
        using var options = JsonDocument.Parse(optionsJson);
        byte[] clientData = JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "webauthn.create", challenge = options.RootElement.GetProperty("challenge").GetString(),
            origin = origin.GetLeftPart(UriPartial.Authority), crossOrigin = false
        });
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[] credential = RandomNumberGenerator.GetBytes(32);
        // User present, verified, attested credential data, zero counter and anonymous AAGUID.
        byte[] data = [.. SHA256.HashData(Encoding.UTF8.GetBytes(origin.Host)), 0x45, 0, 0, 0, 0,
            .. new byte[16], 0, (byte)credential.Length, .. credential, .. PasskeyLoginTests.EncodePublicKey(key)];
        var cbor = new CborWriter();
        cbor.WriteStartMap(3);
        cbor.WriteTextString("fmt");
        cbor.WriteTextString("none");
        cbor.WriteTextString("attStmt");
        cbor.WriteStartMap(0);
        cbor.WriteEndMap();
        cbor.WriteTextString("authData");
        cbor.WriteByteString(data);
        cbor.WriteEndMap();
        string id = WebEncoders.Base64UrlEncode(credential);
        return JsonSerializer.Serialize(new
        {
            id, rawId = id, type = "public-key", clientExtensionResults = new { },
            response = new
            {
                clientDataJSON = WebEncoders.Base64UrlEncode(clientData),
                attestationObject = WebEncoders.Base64UrlEncode(cbor.Encode()), transports = new[] { "internal" },
                authenticatorData = WebEncoders.Base64UrlEncode(data), publicKeyAlgorithm = -7,
                publicKey = WebEncoders.Base64UrlEncode(key.ExportSubjectPublicKeyInfo())
            }
        });
    }

    private sealed class FailRevocation : SaveChangesInterceptor
    {
        public bool Enabled { get; set; }
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Enabled && eventData.Context!.ChangeTracker.Entries<ApplicationUser>()
                    .Any(entry => entry.Property(user => user.AuthenticationVersion).IsModified))
                throw new InvalidOperationException("Simulated revocation failure");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    public void Dispose()
    {
        state.Dispose();
        scope.Dispose();
        harness.Dispose();
    }
}
