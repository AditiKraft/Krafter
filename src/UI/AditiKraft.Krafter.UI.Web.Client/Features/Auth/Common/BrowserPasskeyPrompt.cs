using System.Text.Json;
using AditiKraft.Krafter.Contracts.Common.Auth;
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

            token.ThrowIfCancellationRequested();
            var options = await AuthApiErrors.CallAsync(() => getOptions(token), token);
            token.ThrowIfCancellationRequested();
            if (options.IsError) return new(Error: options.Message);
            if (options.Data is not { } data || string.IsNullOrWhiteSpace(data.CeremonyId) ||
                data.CeremonyId.Length > PasskeyLimits.MaximumCeremonyIdLength || !IsJsonObject(data.OptionsJson))
                return new(Error: "Invalid passkey options. Please try again.");

            var result = await js.InvokeAsync<Result?>("krafterPasskeys.prompt", token, owner, register, data.OptionsJson);
            token.ThrowIfCancellationRequested();
            if (result?.Error is { } error && !string.IsNullOrWhiteSpace(error)) return new(Error: error);
            if (result?.CredentialJson is not { Length: > 0 and <= PasskeyLimits.MaximumCredentialJsonLength } json ||
                !IsJsonObject(json))
                return new(Error: "The device did not return a valid passkey. Please try again.");
            return new(data.CeremonyId, json);
        }
        catch (OperationCanceledException)
        {
            return new(Error: "The passkey request was canceled.");
        }
        catch (Exception ex) when (ex is JSException or JsonException)
        {
            return new(Error: "Unable to open the passkey prompt. Reload the page and try again.");
        }
    }

    private static bool IsJsonObject(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        using var document = JsonDocument.Parse(value);
        return document.RootElement.ValueKind == JsonValueKind.Object;
    }

    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel();
        try { await js.InvokeVoidAsync("krafterPasskeys.cancel", owner); }
        catch (Exception ex) when (ex is JSException or OperationCanceledException) { }
        finally { lifetime.Dispose(); }
    }
}
