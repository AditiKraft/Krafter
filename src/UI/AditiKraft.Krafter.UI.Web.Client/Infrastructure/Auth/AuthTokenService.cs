using System.IdentityModel.Tokens.Jwt;
using AditiKraft.Krafter.Contracts.Common.Auth;
using AditiKraft.Krafter.Contracts.Contracts.Auth;
using Microsoft.IdentityModel.Tokens;

namespace AditiKraft.Krafter.UI.Web.Client.Infrastructure.Auth;

internal enum CurrentSessionStatus { Valid, Rejected, Unavailable, Superseded }

public sealed class AuthTokenService(
    IAuthApiService apiService,
    IAuthStorageService storage,
    TokenRefreshCoordinator coordinator)
{
    public long SessionVersion => coordinator.SessionVersion;

    // Rejection belongs to this tab's checked credential. Cookies and local storage are shared by all tabs.
    private string? rejectedToken;
    private (string Token, string? RefreshToken)? rejectedRefresh;
    internal bool IsRejected(string? token) => token is not null && token == rejectedToken;
    internal event Action? CurrentSessionRejected;

    // Automatic logout reacquires the browser lock. A queued sign-in in a different tab
    // changes the stored pair without incrementing this tab's SessionVersion.
    internal async Task<bool> IsRejectedRefreshCurrentAsync() =>
        rejectedRefresh is { } rejected &&
        await storage.GetCachedAuthTokenAsync() == rejected.Token &&
        await storage.GetCachedRefreshTokenAsync() == rejected.RefreshToken;

    public static bool NeedsRefresh(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return true;
        }

        try
        {
            var handler = new JwtSecurityTokenHandler();
            return handler.ReadJwtToken(token).ValidTo <= DateTime.UtcNow.AddMinutes(1);
        }
        catch (Exception exception) when (exception is ArgumentException or SecurityTokenException)
        {
            return true;
        }
    }

    // Used only to correlate credentials. Authentication still requires JWT validation.
    public static Guid? GetSessionId(string token)
    {
        try
        {
            var jwt = new JwtSecurityTokenHandler().ReadJwtToken(token);
            string? value = jwt.Claims.FirstOrDefault(c => c.Type == AppClaimTypes.SessionId)?.Value;
            return Guid.TryParseExact(value, "N", out Guid sessionId) ? sessionId : null;
        }
        catch (Exception exception) when (exception is ArgumentException or SecurityTokenException)
        {
            return null;
        }
    }

    public async Task<bool> RefreshAsync(CancellationToken cancellationToken = default) =>
        await RefreshStatusAsync(cancellationToken) == CurrentSessionStatus.Valid;

    public async Task<bool> RefreshForRealtimeAsync(CancellationToken connectionCancellation) =>
        await RefreshStatusAsync(connectionCancellation, finishRotation: true).WaitAsync(connectionCancellation) == CurrentSessionStatus.Valid;

    internal Task<CurrentSessionStatus> RefreshStatusAsync(CancellationToken cancellationToken = default, bool finishRotation = false) =>
        coordinator.ExecuteAsync(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Read again after waiting: another caller may have saved a refreshed token.
            string? token = await storage.GetCachedAuthTokenAsync().AsTask().WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            rejectedRefresh = null;
            if (!NeedsRefresh(token))
            {
                return CurrentSessionStatus.Valid;
            }

            string? refreshToken = await storage.GetCachedRefreshTokenAsync().AsTask().WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(refreshToken))
            {
                if (!string.IsNullOrWhiteSpace(token)) rejectedRefresh = (token, refreshToken);
                return CurrentSessionStatus.Rejected;
            }

            var request = new RefreshTokenRequest { Token = token, RefreshToken = refreshToken };
            // Once sent, a browser refresh can rotate the only valid proof. A realtime connection
            // may stop waiting, but its teardown must not abandon the shared session's rotation.
            using var deadline = finishRotation ? new CancellationTokenSource(TimeSpan.FromSeconds(100)) : null;
            CancellationToken exchangeCancellation = deadline?.Token ?? cancellationToken;
            Response<TokenResponse> response = await apiService.RefreshTokenAsync(request, exchangeCancellation)
                .WaitAsync(exchangeCancellation);
            exchangeCancellation.ThrowIfCancellationRequested();
            // Also defend against older tabs that do not yet participate in the Web Lock.
            if (await storage.GetCachedAuthTokenAsync().AsTask().WaitAsync(exchangeCancellation) != token ||
                await storage.GetCachedRefreshTokenAsync().AsTask().WaitAsync(exchangeCancellation) != refreshToken)
            {
                return CurrentSessionStatus.Superseded;
            }
            exchangeCancellation.ThrowIfCancellationRequested();
            if (response is { IsError: true, StatusCode: 401 })
            {
                rejectedRefresh = (token, refreshToken);
                return CurrentSessionStatus.Rejected;
            }
            if (response is { IsError: false, Data.Token: { } replacement } &&
                GetSessionId(replacement) != GetSessionId(token))
            {
                return CurrentSessionStatus.Superseded;
            }
            return await SaveTokensAsync(response) ? CurrentSessionStatus.Valid : CurrentSessionStatus.Unavailable;
        }, cancellationToken);

    public async Task<bool> SynchronizeFromServerAsync(CancellationToken cancellationToken = default) =>
        await CheckCurrentSessionAsync(cancellationToken) == CurrentSessionStatus.Valid;

    internal async Task<CurrentSessionStatus> CheckCurrentSessionAsync(CancellationToken cancellationToken = default) =>
        (await SynchronizeSessionAsync(cancellationToken)).Status;

    internal Task<(CurrentSessionStatus Status, TokenResponse? Tokens)> SynchronizeSessionAsync(CancellationToken cancellationToken = default) =>
        coordinator.ExecuteAsync<(CurrentSessionStatus, TokenResponse?)>(async () =>
        {
            string? previous = await storage.GetCachedAuthTokenAsync();
            long version = SessionVersion;
            Response<TokenResponse>? response = await apiService.GetCurrentTokenAsync(cancellationToken);
            if (await storage.GetCachedAuthTokenAsync() != previous ||
                (response?.IsError == true && SessionVersion != version))
            {
                return (CurrentSessionStatus.Superseded, null);
            }

            if (response is { IsError: true, StatusCode: 401 })
            {
                rejectedToken = previous;
                if (previous is not null) CurrentSessionRejected?.Invoke();
                return (CurrentSessionStatus.Rejected, null);
            }

            if (!await SaveTokensAsync(response)) return (CurrentSessionStatus.Unavailable, null);
            rejectedToken = null;
            return (CurrentSessionStatus.Valid, response?.Data);
        }, cancellationToken);

    private async Task<bool> SaveTokensAsync(Response<TokenResponse>? response)
    {
        if (response is not { IsError: false, Data: not null } ||
            string.IsNullOrWhiteSpace(response.Data.Token) ||
            string.IsNullOrWhiteSpace(response.Data.RefreshToken))
        {
            return false;
        }

        // Keep the lock until storage is updated, so waiting callers see the saved result.
        await storage.CacheAuthTokens(response.Data);
        return true;
    }
}
