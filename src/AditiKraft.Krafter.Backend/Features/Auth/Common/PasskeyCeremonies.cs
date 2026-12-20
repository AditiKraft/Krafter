using System.Text.Json;
using AditiKraft.Krafter.Backend.Common.Tenants;
using AditiKraft.Krafter.Backend.Features.Users.Common;
using AditiKraft.Krafter.Backend.Infrastructure.Persistence;
using AditiKraft.Krafter.Contracts.Common;
using AditiKraft.Krafter.Contracts.Common.Auth;
using AditiKraft.Krafter.Contracts.Contracts.Auth;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace AditiKraft.Krafter.Backend.Features.Auth.Common;

public sealed class PasskeyCeremonies(IPasskeyHandler<ApplicationUser> handler, IAuthTransactionStore transactions,
    ApplicationDbContext db, ITenantGetterService tenants, AppUrls urls, TimeProvider clock)
{
    private const string Registration = "passkey-create";
    private const string Login = "passkey-get";
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    private sealed record RegistrationState(string AttestationState, bool UsedRecoveryCode, DateTimeOffset ExpiresAt);
    internal sealed record LoginState(string AssertionState, DateTimeOffset ExpiresAt);

    private string TenantId => tenants.Tenant.Id ?? throw new InvalidOperationException("Passkeys require a resolved tenant.");

    internal static void ConfigureOptions(IdentityPasskeyOptions options)
    {
        options.ResidentKeyRequirement = "required";
        options.UserVerificationRequirement = "required";
        options.AuthenticatorTimeout = Lifetime;
        options.ValidateOrigin = context =>
        {
            HttpRequest expected = context.HttpContext.Request;
            bool secure = expected.IsHttps || expected.Host.Host == "localhost";
            return ValueTask.FromResult(secure && !context.CrossOrigin && context.TopOrigin is null &&
                string.Equals(context.Origin, $"{expected.Scheme}://{expected.Host}", StringComparison.Ordinal));
        };
    }

    public async Task<PasskeyOptionsResponse> BeginRegistrationAsync(ApplicationUser user,
        string sessionBinding, string browserProof, CancellationToken cancellationToken, bool usedRecoveryCode = false)
    {
        HttpContext context = GetPublicContext();
        cancellationToken.ThrowIfCancellationRequested();
        PasskeyCreationOptionsResult options = await handler.MakeCreationOptionsAsync(new PasskeyUserEntity
        {
            Id = user.Id,
            Name = user.UserName ?? user.Id,
            DisplayName = user.Name ?? user.UserName ?? user.Id
        }, context);
        cancellationToken.ThrowIfCancellationRequested();
        string proof = Bind(context, browserProof, user, sessionBinding);
        var state = new RegistrationState(options.AttestationState!, usedRecoveryCode, clock.GetUtcNow().Add(Lifetime));
        string id = await transactions.CreateAsync(Registration, TenantId, AuthTransactionStore.Hash(proof), state,
            state.ExpiresAt, cancellationToken, db.Database.CurrentTransaction?.GetDbTransaction());
        return new PasskeyOptionsResponse(id, options.CreationOptionsJson);
    }

    public async Task<(UserPasskeyInfo Passkey, bool UsedRecoveryCode, DateTimeOffset ExpiresAt)?> FinishRegistrationAsync(ApplicationUser user, string sessionBinding,
        string browserProof, string ceremonyId, string credentialJson, CancellationToken cancellationToken)
    {
        HttpContext context = GetPublicContext();
        string proof = Bind(context, browserProof, user, sessionBinding);
        var state = await transactions.TakeAsync<RegistrationState>(ceremonyId, Registration, proof, TenantId, cancellationToken);
        if (string.IsNullOrEmpty(state?.AttestationState)) return null;
        cancellationToken.ThrowIfCancellationRequested();
        PasskeyAttestationResult result = await handler.PerformAttestationAsync(new PasskeyAttestationContext
        {
            HttpContext = context, AttestationState = state.AttestationState, CredentialJson = credentialJson
        });
        cancellationToken.ThrowIfCancellationRequested();
        return result.Succeeded && result.UserEntity.Id == user.Id ? (result.Passkey, state.UsedRecoveryCode, state.ExpiresAt) : null;
    }

    public async Task<PasskeyOptionsResponse> BeginLoginAsync(string browserProof,
        CancellationToken cancellationToken)
    {
        HttpContext context = GetPublicContext();
        cancellationToken.ThrowIfCancellationRequested();
        PasskeyRequestOptionsResult options = await handler.MakeRequestOptionsAsync(null, context);
        cancellationToken.ThrowIfCancellationRequested();
        var state = new LoginState(options.AssertionState!, clock.GetUtcNow().Add(Lifetime));
        string id = await transactions.CreateAsync(Login, TenantId, AuthTransactionStore.Hash(Bind(context, browserProof)),
            state, state.ExpiresAt, cancellationToken);
        return new PasskeyOptionsResponse(id, options.RequestOptionsJson);
    }

    // Resolve the account lock from stored credential ownership before verifying the signature
    // and updating its counter. The opaque browser userHandle never selects the lock.
    public async Task<string?> GetLoginUserIdAsync(string credentialJson, CancellationToken cancellationToken)
    {
        byte[] id;
        try
        {
            using JsonDocument document = JsonDocument.Parse(credentialJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("id", out JsonElement property) ||
                property.ValueKind != JsonValueKind.String ||
                property.GetString() is not { Length: > 0 and <= PasskeyLimits.MaximumEncodedCredentialIdLength } encoded)
            {
                return null;
            }
            id = WebEncoders.Base64UrlDecode(encoded);
            if (id.Length is 0 or > PasskeyLimits.MaximumCredentialIdBytes) return null;
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            return null;
        }
        return await db.UserPasskeys.Where(key => key.CredentialId.SequenceEqual(id))
            .Select(key => key.UserId).SingleOrDefaultAsync(cancellationToken);
    }

    internal Task<LoginState?> TakeLoginAsync(string browserProof, string ceremonyId, CancellationToken cancellationToken) =>
        transactions.TakeAsync<LoginState>(ceremonyId, Login, Bind(GetPublicContext(), browserProof), TenantId, cancellationToken);

    internal async Task<UserPasskeyInfo?> FinishLoginAsync(ApplicationUser user, LoginState state,
        string credentialJson, CancellationToken cancellationToken)
    {
        HttpContext context = GetPublicContext();
        if (state.ExpiresAt <= clock.GetUtcNow()) return null;
        cancellationToken.ThrowIfCancellationRequested();
        PasskeyAssertionResult<ApplicationUser> result = await handler.PerformAssertionAsync(new PasskeyAssertionContext
        {
            HttpContext = context, AssertionState = state.AssertionState, CredentialJson = credentialJson
        });
        cancellationToken.ThrowIfCancellationRequested();
        return result.Succeeded && result.User.Id == user.Id && result.User.TenantId == TenantId
            ? result.Passkey : null;
    }

    // Registration must be an INSERT. Identity's AddOrUpdate also accepts an existing
    // credential ID, which could race with another account registering that same ID.
    public void AddRegistration(ApplicationUser user, UserPasskeyInfo passkey) =>
        db.UserPasskeys.Add(new IdentityUserPasskey<string>
        {
            UserId = user.Id,
            CredentialId = passkey.CredentialId,
            Data = new IdentityPasskeyData
            {
                Name = passkey.Name, PublicKey = passkey.PublicKey, CreatedAt = passkey.CreatedAt,
                Transports = passkey.Transports, SignCount = passkey.SignCount, IsUserVerified = passkey.IsUserVerified,
                IsBackupEligible = passkey.IsBackupEligible, IsBackedUp = passkey.IsBackedUp,
                AttestationObject = passkey.AttestationObject, ClientDataJson = passkey.ClientDataJson
            }
        });

    private static string Bind(HttpContext context, string browserProof, ApplicationUser? user = null, string? session = null) =>
        AuthTransactionStore.Hash(JsonSerializer.Serialize(new
        {
            browserProof, context.Request.Scheme, Host = context.Request.Host.Value, UserId = user?.Id,
            Version = user?.AuthenticationVersion, NormalizedEmail = user?.NormalizedEmail, session
        }));

    private HttpContext GetPublicContext()
    {
        // The backend can be behind the Blazor host. Always derive the RP and origin from
        // configured UI URLs and the resolved tenant, independent of request/forwarding headers.
        Uri origin = urls.GetTenantUiUri(tenants.Tenant.Identifier);
        var context = new DefaultHttpContext();
        context.Request.Scheme = origin.Scheme;
        // Browser origins use the ASCII hostname and omit a default port.
        context.Request.Host = origin.IsDefaultPort
            ? new HostString(origin.IdnHost)
            : new HostString(origin.IdnHost, origin.Port);
        return context;
    }
}
