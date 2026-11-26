using AditiKraft.Krafter.Contracts.Contracts.Auth;
using AditiKraft.Krafter.UI.Web.Client.Infrastructure.Auth;

namespace AditiKraft.Krafter.UI.Web.Client.Features.Auth.Common;

internal sealed class BrowserPasskeyPrompt(IJSRuntime js) : IAsyncDisposable
{
    internal sealed record Result(string? CeremonyId = null, string? CredentialJson = null, string? Error = null);
    private readonly string owner = Guid.NewGuid().ToString("N");
    private readonly CancellationTokenSource lifetime = new();

    public async Task<Result> RunAsync(bool register, Func<CancellationToken, Task<Response<PasskeyOptionsResponse>>> getOptions)
    {
        CancellationToken token = lifetime.Token;
        try
        {
            if (!await js.InvokeAsync<bool>("krafterPasskeys.supported", token))
                return new(Error: "Passkeys need a supported browser and a secure connection. Use another browser or sign in another way.");

            var options = await AuthApiErrors.CallAsync(() => getOptions(token), token);
            if (options.IsError) return new(Error: options.Message ?? "Unable to start the passkey request.");

            var result = await js.InvokeAsync<Result>("krafterPasskeys.prompt", token, owner, register, options.Data!.OptionsJson);
            return result with { CeremonyId = options.Data.CeremonyId };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return new(Error: "The passkey request was canceled.");
        }
        catch (JSException)
        {
            return new(Error: "Unable to open the passkey prompt. Reload the page and try again.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel();
        try { await js.InvokeVoidAsync("krafterPasskeys.cancel", owner); }
        catch (JSException) { }
        finally { lifetime.Dispose(); }
    }
}
