using System.ComponentModel.DataAnnotations.Schema;
using AditiKraft.Krafter.Backend.Common.Entities;

namespace AditiKraft.Krafter.Backend.Features.Auth.Common;

public class UserRefreshToken : ITenant
{
    public string UserId { get; set; } = null!;
    public string TenantId { get; set; } = null!;
    public string? RefreshToken { get; set; }
    public DateTime RefreshTokenExpiryTime { get; set; }

    [NotMapped] public DateTime TokenExpiryTime { get; set; }

    public void Revoke(DateTime nowUtc)
    {
        RefreshToken = null;
        RefreshTokenExpiryTime = nowUtc;
    }

    // A refresh rotates the random secret and keeps the original signed session ID.
    public bool BelongsToSession(string? sessionId) =>
        !string.IsNullOrEmpty(sessionId) && RefreshToken?.StartsWith(sessionId + ".", StringComparison.Ordinal) == true;
}



