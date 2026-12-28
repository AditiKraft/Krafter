using System.Security.Cryptography;
using System.Text;
using AditiKraft.Krafter.Contracts.Contracts.Auth;
using AditiKraft.Krafter.UI.Web.Client.Common.Components.Dialogs;
using AditiKraft.Krafter.UI.Web.Client.Common.Models;
using AditiKraft.Krafter.UI.Web.Client.Features.Auth.Common;
using AditiKraft.Krafter.UI.Web.Client.Infrastructure.Auth;

namespace AditiKraft.Krafter.UI.Web.Client.Features.Auth;

public partial class PasskeySettings(IPasskeyApi api, ITwoFactorApi twoFactor, NavigationManager navigation,
    AccountSecurityNavigationGuard navigationGuard, DialogService dialogs, IJSRuntime js) : ComponentBase, IAsyncDisposable
{
    private List<UserPasskeyDto>? passkeys;
    private TwoFactorStatusResponse? status;
    private TwoFactorManagementRequest proof = new();
    private BrowserPasskeyPrompt? prompt;
    private DateTimeOffset emailExpires;
    private string newName = string.Empty;
    private string editedName = string.Empty;
    private string? editingId;
    private string? error;
    private string? signInMessage;
    private bool busy;
    private bool disposed;
    private bool changingCredentials;
    private bool leavingForLogin;
    private IDisposable? guardRegistration;

    private bool CanStartAction => !busy && !disposed && signInMessage is null;
    private bool HasProof => status switch
    {
        null => false,
        { IsEnabled: true } => !string.IsNullOrWhiteSpace(proof.Code),
        { HasPassword: true } => !string.IsNullOrWhiteSpace(proof.Password),
        _ => !string.IsNullOrEmpty(proof.EnrollmentEmailId) && !string.IsNullOrWhiteSpace(proof.Code)
    };
    private string? GuardMessage => changingCredentials
        ? "Please wait while your passkey settings are saved."
        : signInMessage is not null ? "Select Sign in again to continue." : null;

    protected override async Task OnInitializedAsync()
    {
        guardRegistration = navigationGuard.Register(() => GuardMessage);
        LocalAppState.CurrentPageTitle = "Passkeys";
        if (OperatingSystem.IsBrowser()) await LoadAsync();
    }

    private Task LoadAsync() => WhileIdleAsync(async () =>
    {
        var result = await AuthApiErrors.CallAsync(() => twoFactor.StatusAsync());
        if (result.IsError) { error = result.Message; return; }
        status = result.Data;
        await LoadKeysAsync();
    });

    private async Task LoadKeysAsync()
    {
        passkeys = null;
        var result = await AuthApiErrors.CallAsync(() => api.ListAsync());
        if (result.IsError) { error = result.Message; return; }
        if (result.Data is null || result.Data.Any(key => key is null || string.IsNullOrWhiteSpace(key.CredentialId)) ||
            result.Data.Select(key => key.CredentialId).Distinct(StringComparer.Ordinal).Count() != result.Data.Count)
        {
            error = "Unable to read your passkey list. Please try again.";
            return;
        }
        passkeys = result.Data;
    }

    private static string KeyDetails(UserPasskeyDto key)
    {
        // Names and timestamps can coincide. Display a short, stable fingerprint instead of the credential ID.
        byte[] fingerprint = SHA256.HashData(Encoding.UTF8.GetBytes(key.CredentialId));
        return $"Added {key.CreatedAt.ToLocalTime():G} · ID {Convert.ToHexString(fingerprint.AsSpan(0, 5))}";
    }

    private Task SendCodeAsync() => WhileIdleAsync(async () =>
    {
        proof.Code = string.Empty;
        var result = await AuthApiErrors.CallAsync(() => twoFactor.RequestEnrollmentEmailAsync());
        if (result.IsError)
        {
            error = result.Message;
            if (result.StatusCode != 429) proof.EnrollmentEmailId = null;
            return;
        }
        proof.EnrollmentEmailId = result.Data!.Id;
        emailExpires = result.Data.ExpiresAt;
    });

    private Task WithProofAsync(Func<TwoFactorManagementRequest, Task> action) => WhileIdleAsync(async () =>
    {
        if (!HasProof)
        {
            return;
        }

        // Detach the submitted proof before displaying a dialog or waiting for the device.
        var submitted = proof;
        proof = new() { EnrollmentEmailId = submitted.EnrollmentEmailId, UseRecoveryCode = submitted.UseRecoveryCode };
        try
        {
            StateHasChanged();
            await action(submitted);
        }
        finally
        {
            ClearProof(submitted);
        }
    });

    private static void ClearProof(TwoFactorManagementRequest submitted)
    {
        submitted.Code = string.Empty;
        submitted.Password = string.Empty;
    }

    private Task AddAsync() => WithProofAsync(async submitted =>
    {
        string name = newName.Trim();
        if (name.Length == 0)
        {
            error = "Enter a name for the passkey.";
            return;
        }

        prompt ??= new BrowserPasskeyPrompt(js);
        var credential = await prompt.RunAsync(register: true, ct => GetRegistrationOptionsAsync(submitted, ct));
        if (disposed)
        {
            return;
        }
        if (credential.Error is not null)
        {
            error = credential.Error;
            return;
        }

        var request = new PasskeyRegistrationRequest
        {
            CeremonyId = credential.CeremonyId!,
            CredentialJson = credential.CredentialJson!,
            Name = name
        };
        await SaveCredentialChangeAsync(() => api.RegisterAsync(request), $"Passkey “{name}” was added.");
    });

    private async Task<Response<PasskeyOptionsResponse>> GetRegistrationOptionsAsync(
        TwoFactorManagementRequest submitted, CancellationToken cancellationToken)
    {
        var options = await api.RegistrationOptionsAsync(submitted, cancellationToken: cancellationToken);
        // The device prompt can stay open long after the server has verified the proof.
        ClearProof(submitted);
        if (options is null)
        {
            return Response<PasskeyOptionsResponse>.CustomError("Invalid passkey options. Please try again.", 502);
        }
        if (!options.IsError)
        {
            proof.EnrollmentEmailId = null;
        }
        return options;
    }

    private void StartRename(UserPasskeyDto key)
    {
        if (!CanStartAction)
        {
            return;
        }
        editingId = key.CredentialId;
        editedName = key.Name;
        error = null;
    }

    private Task SaveNameAsync() => WhileIdleAsync(async () =>
    {
        if (editingId is null || string.IsNullOrWhiteSpace(editedName)) return;
        var result = await AuthApiErrors.CallAsync(() => api.RenameAsync(new RenamePasskeyRequest
        {
            CredentialId = editingId,
            Name = editedName.Trim()
        }));
        if (result.IsError) { error = result.Message; return; }
        editingId = null;
        await LoadKeysAsync();
    });

    private Task DeleteAsync(UserPasskeyDto key) => WithProofAsync(async submitted =>
    {
        ConfirmOptions options = ConfirmationOptions.Destructive("Delete");
        RenderFragment message = builder => builder.AddContent(0,
            $"Delete “{key.Name}” ({KeyDetails(key)}) and sign out on all devices? You will need another sign-in method.");
        if (await dialogs.Confirm(message, "Delete passkey", options) != true || disposed)
        {
            return;
        }

        var request = new DeletePasskeyRequest { CredentialId = key.CredentialId, Proof = submitted };
        await SaveCredentialChangeAsync(() => api.DeleteAsync(request), $"Passkey “{key.Name}” was deleted.");
    });

    private async Task SaveCredentialChangeAsync(Func<Task<Response>> save, string successMessage)
    {
        // The prompt and confirmation are cancelable. Block navigation once a change can revoke sessions.
        changingCredentials = true;
        StateHasChanged();
        Response result = await AuthApiErrors.CallAsync(save);
        if (result.IsError)
        {
            error = result.Message;
            return;
        }
        signInMessage = successMessage;
    }

    private void ProtectAccountChange(LocationChangingContext context)
    {
        if (GuardMessage is null) return;
        if (leavingForLogin && navigation.ToAbsoluteUri(context.TargetLocation) == navigation.ToAbsoluteUri("/login")) return;
        context.PreventNavigation();
    }

    private async Task SignInAgainAsync()
    {
        if (signInMessage is null || busy || disposed || leavingForLogin) return;
        // A different tab may have signed in since revocation. Revalidate the current cookies
        // on a fresh document without clearing that newer session.
        leavingForLogin = true;
        StateHasChanged();
        await Task.Yield();
        if (!disposed) navigation.NavigateTo("/login", forceLoad: true);
    }

    private async Task WhileIdleAsync(Func<Task> action)
    {
        if (!CanStartAction)
        {
            return;
        }

        busy = true;
        error = null;
        try
        {
            await action();
        }
        catch (Exception)
        {
            error = "Unable to complete the passkey request. Please try again.";
        }
        finally
        {
            busy = false;
            changingCredentials = false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        disposed = true;
        guardRegistration?.Dispose();
        proof = new();
        if (prompt is not null) await prompt.DisposeAsync();
    }
}
