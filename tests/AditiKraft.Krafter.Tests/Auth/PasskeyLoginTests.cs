using System.Formats.Cbor;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AditiKraft.Krafter.Backend.Features.Auth;
using AditiKraft.Krafter.Backend.Features.Auth.Common;
using AditiKraft.Krafter.Backend.Infrastructure.Persistence;
using AditiKraft.Krafter.Contracts.Common;
using AditiKraft.Krafter.Contracts.Common.Auth;
using AditiKraft.Krafter.Contracts.Contracts.Auth;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace AditiKraft.Krafter.Tests.Auth;

[Collection("MFA PostgreSQL")]
public sealed class PasskeyLoginTests
{
    [PostgresMfaFact]
    public async Task SignedPasskeyAssertionStillRequiresTheEnrolledTotpBeforeIssuingTokens()
    {
        string database = SingleConnectionDatabase();
        using var harness = new MfaHarness(database);
        string tenantId = Guid.NewGuid().ToString("N");
        using MfaScope scope = harness.Scope(tenantId);
        await scope.Db.Database.MigrateAsync();
        await using var state = new TenantDbContext(new DbContextOptionsBuilder<TenantDbContext>().UseNpgsql(database).Options);
        await state.Database.MigrateAsync();
        var store = new AuthTransactionStore(state, new EphemeralDataProtectionProvider(), harness.Clock);
        var ceremonies = ActivatorUtilities.CreateInstance<PasskeyCeremonies>(scope.Services, store);
        var login = ActivatorUtilities.CreateInstance<PasskeyLogin.Handler>(scope.Services, ceremonies);

        var user = await scope.AddUserAsync();
        (string totpSecret, _) = await harness.EnrollAsync(scope, user);
        using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[] id = RandomNumberGenerator.GetBytes(32);
        ceremonies.AddRegistration(user, new UserPasskeyInfo(id, EncodePublicKey(signingKey), harness.Clock.GetUtcNow(),
            0, ["internal"], true, false, false, [], []));
        await scope.Db.SaveChangesAsync();

        string browser = AuthTransactionStore.NewSecret();
        Uri origin = scope.Services.GetRequiredService<AppUrls>().GetTenantUiUri(tenantId);
        async Task<PasskeyLoginRequest> NewAssertion()
        {
            var options = await ceremonies.BeginLoginAsync(browser, default);
            return new()
            {
                CeremonyId = options.CeremonyId,
                CredentialJson = SignAssertion(signingKey, id, user.Id, origin, options.OptionsJson)
            };
        }

        var expired = await NewAssertion();
        harness.Clock.Advance(TimeSpan.FromMinutes(6));
        Assert.Equal(401, (await login.LoginAsync(expired, browser, "test", default)).StatusCode);
        Assert.False(await scope.Db.TwoFactorChallenges.AnyAsync(challenge => challenge.Purpose == "login"));

        var request = await NewAssertion();
        var pending = await login.LoginAsync(request, browser, "test", default);
        Assert.False(pending.IsError, pending.Message);
        Assert.True(pending.Data!.RequiresTwoFactor);
        Assert.Null(pending.Data.Tokens);
        Assert.False(await scope.Db.UserRefreshTokens.AnyAsync(row => row.UserId == user.Id && row.RefreshToken != null));
        Assert.Equal(401, (await login.LoginAsync(request, browser, "test", default)).StatusCode);

        harness.Clock.Advance(TimeSpan.FromSeconds(30));
        var completed = await scope.Mfa.CompleteLoginAsync(new()
        {
            ChallengeId = pending.Data.Challenge!.Id, Code = harness.Code(totpSecret)
        }, "test");
        Assert.False(completed.IsError, completed.Message);
        ClaimsPrincipal session = MfaHarness.Principal(completed.Data!);
        Assert.Equal("passkey", session.FindFirstValue(AppClaimTypes.AuthenticationMethod));
        Assert.Equal("true", session.FindFirstValue(AppClaimTypes.Mfa));
        Assert.True(await scope.Sessions.ValidateAsync(session));
    }

    internal static string SingleConnectionDatabase() =>
        new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("KRAFTER_TEST_POSTGRES")!)
        {
            MaxPoolSize = 1, Timeout = 5, ApplicationName = "PasskeyTests"
        }.ConnectionString;

    internal static byte[] EncodePublicKey(ECDsa signingKey)
    {
        // WebAuthn stores an ES256 public key as a COSE EC2 map.
        ECPoint point = signingKey.ExportParameters(false).Q;
        var key = new CborWriter(CborConformanceMode.Ctap2Canonical);
        key.WriteStartMap(5);
        key.WriteInt32(1);
        key.WriteInt32(2); // kty: EC2
        key.WriteInt32(3);
        key.WriteInt32(-7); // alg: ES256
        key.WriteInt32(-1);
        key.WriteInt32(1); // crv: P-256
        key.WriteInt32(-2);
        key.WriteByteString(point.X!);
        key.WriteInt32(-3);
        key.WriteByteString(point.Y!);
        key.WriteEndMap();
        return key.Encode();
    }

    private static string SignAssertion(ECDsa key, byte[] id, string userId, Uri origin, string optionsJson)
    {
        using var options = JsonDocument.Parse(optionsJson);
        byte[] clientData = JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "webauthn.get", challenge = options.RootElement.GetProperty("challenge").GetString(),
            origin = origin.GetLeftPart(UriPartial.Authority), crossOrigin = false
        });
        // The authenticator reports user presence, user verification, and a signature counter of one.
        byte[] authenticatorData = [.. SHA256.HashData(Encoding.UTF8.GetBytes(origin.Host)), 0x05, 0, 0, 0, 1];
        byte[] signedData = [.. authenticatorData, .. SHA256.HashData(clientData)];
        byte[] signature = key.SignData(signedData, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        return JsonSerializer.Serialize(new
        {
            id = WebEncoders.Base64UrlEncode(id), type = "public-key", clientExtensionResults = new { },
            response = new
            {
                clientDataJSON = WebEncoders.Base64UrlEncode(clientData),
                authenticatorData = WebEncoders.Base64UrlEncode(authenticatorData),
                signature = WebEncoders.Base64UrlEncode(signature),
                userHandle = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(userId))
            }
        });
    }
}
