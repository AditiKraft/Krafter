namespace AditiKraft.Krafter.Backend.Features.Auth.Common;

public sealed class TokenAuthentication(long authenticatedAt, string method)
{
    public long AuthenticatedAt { get; } = authenticatedAt;
    public string Method { get; } = method;
    public bool MfaVerified { get; init; }
    public string? GoogleVerifiedEmail { get; init; }
    public string? SessionId { get; init; }
}
