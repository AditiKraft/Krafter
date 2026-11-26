using AditiKraft.Krafter.Contracts.Contracts.Auth;
using Refit;

namespace AditiKraft.Krafter.UI.Web.Client.Features.Auth;

[Headers("X-Krafter-Mfa: 1")]
public interface IPasskeyApi
{
    [Get("/api/passkeys/")]
    Task<Response<List<UserPasskeyDto>>> ListAsync(CancellationToken cancellationToken = default);

    [Post("/api/passkeys/registration-options")]
    Task<Response<PasskeyOptionsResponse>> RegistrationOptionsAsync([Body] TwoFactorManagementRequest proof,
        [Header("X-Krafter-Passkey-Browser")] string? browserProof = null, CancellationToken cancellationToken = default);

    [Post("/api/passkeys/register")]
    Task<Response> RegisterAsync([Body] PasskeyRegistrationRequest request,
        [Header("X-Krafter-Passkey-Browser")] string? browserProof = null, CancellationToken cancellationToken = default);

    [Post("/api/passkeys/rename")]
    Task<Response> RenameAsync([Body] RenamePasskeyRequest request, CancellationToken cancellationToken = default);

    [Post("/api/passkeys/delete")]
    Task<Response> DeleteAsync([Body] DeletePasskeyRequest request, CancellationToken cancellationToken = default);
}
