namespace AditiKraft.Krafter.Contracts.Common.Auth;

public static class PasskeyLimits
{
    public const int MaximumNameLength = 100;
    public const int MaximumCeremonyIdLength = 128;
    public const int MaximumCredentialJsonLength = 131_072;
    public const int MaximumCredentialIdBytes = 1_023;

    // Unpadded base64url uses one character per six bits, rounded up.
    public const int MaximumEncodedCredentialIdLength = (MaximumCredentialIdBytes * 8 + 5) / 6;
}
