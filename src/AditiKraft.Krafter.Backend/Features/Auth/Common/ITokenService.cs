using AditiKraft.Krafter.Backend.Features.Users.Common;
using AditiKraft.Krafter.Contracts.Contracts.Auth;

namespace AditiKraft.Krafter.Backend.Features.Auth.Common;

public interface ITokenService
{
    Task<TokenResponse> IssueAsync(ApplicationUser user, string ipAddress,
        TokenAuthentication authentication, CancellationToken cancellationToken = default);
}
