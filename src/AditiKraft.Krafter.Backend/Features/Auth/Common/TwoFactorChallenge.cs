using AditiKraft.Krafter.Backend.Common.Entities;

namespace AditiKraft.Krafter.Backend.Features.Auth.Common;

public sealed class TwoFactorChallenge : ITenant
{
    // Persisted purposes determine what the shared ProtectedKey column holds.
    internal const string Login = "login";                  // Google email hash, otherwise null
    internal const string Enrollment = "enroll";            // Protected authenticator secret
    internal const string EnrollmentEmail = "enroll-email"; // Session-bound email code digest
    internal const string RecoverySetup = "recovery-setup"; // Spent recovery code hash

    public string Id { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string TenantId { get; set; } = string.Empty;
    public string Purpose { get; set; } = string.Empty;
    public string? PrimaryMethod { get; set; }
    public int AuthenticationVersion { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public int Attempts { get; set; }
    public string? ProtectedKey { get; set; }
    public bool IsDeleted { get; set; }
}
