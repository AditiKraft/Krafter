namespace AditiKraft.Krafter.Contracts.Contracts.Auth;

public sealed record TwoFactorChallengeResponse(string Id, DateTimeOffset ExpiresAt);
