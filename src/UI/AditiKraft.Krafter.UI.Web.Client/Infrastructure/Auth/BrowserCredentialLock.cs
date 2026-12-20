namespace AditiKraft.Krafter.UI.Web.Client.Infrastructure.Auth;

public sealed class BrowserCredentialLock(IJSRuntime js)
{
    private const string Module = "./js/browserCredentialLock.js";

    // The coordinator only runs one operation per tab. Hold the origin-wide lock from the
    // first storage read through HTTP response cookie processing and the last storage write.
    internal async Task<T> ExecuteAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken)
    {
        await using IJSObjectReference module = await js.InvokeAsync<IJSObjectReference>("import", Module);
        try
        {
            await module.InvokeVoidAsync("acquire", cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return await operation();
        }
        finally
        {
            // Cancellation of a JS interop await does not cancel the queued Web Lock request.
            await module.InvokeVoidAsync("release");
        }
    }
}
