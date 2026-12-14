using AditiKraft.Krafter.Contracts.Contracts.Auth;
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
    private IDisposable? guardRegistration;
    private bool HasProof => status switch
    {
        null => false,
        { IsEnabled: true } => !string.IsNullOrWhiteSpace(proof.Code),
        { HasPassword: true } => !string.IsNullOrEmpty(proof.Password),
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
        var result = await AuthApiErrors.CallAsync(() => api.ListAsync());
        passkeys = result.Data;
        if (result.IsError) error = result.Message;
    }

    private Task SendCodeAsync() => WhileIdleAsync(async () =>
    {
        var result = await AuthApiErrors.CallAsync(() => twoFactor.RequestEnrollmentEmailAsync());
        if (result.IsError)
        {
            error = result.Message;
            if (result.StatusCode != 429) proof.EnrollmentEmailId = null;
            return;
        }
        proof.EnrollmentEmailId = result.Data!.Id;
        proof.Code = string.Empty;
        emailExpires = result.Data.ExpiresAt;
    });

    private Task AddAsync() => WhileIdleAsync(async () =>
    {
        if (!HasProof) return;
        string name = newName.Trim();
        if (name.Length == 0) { error = "Enter a name for the passkey."; return; }

        prompt ??= new BrowserPasskeyPrompt(js);
        var credential = await prompt.RunAsync(register: true, async ct =>
        {
            var registration = await api.RegistrationOptionsAsync(proof, cancellationToken: ct);
            if (!registration.IsError) proof.EnrollmentEmailId = null;
            return registration;
        });
        proof.Code = proof.Password = string.Empty;
        if (disposed) return;
        if (credential.Error is not null) { error = credential.Error; return; }

        changingCredentials = true;
        StateHasChanged();
        var result = await AuthApiErrors.CallAsync(() => api.RegisterAsync(new PasskeyRegistrationRequest
        {
            CeremonyId = credential.CeremonyId!, CredentialJson = credential.CredentialJson!, Name = name
        }));
        if (result.IsError) error = result.Message;
        else signInMessage = $"Passkey “{name}” was added.";
    });

    private void StartRename(UserPasskeyDto key)
    {
        if (busy) return;
        editingId = key.CredentialId;
        editedName = key.Name;
        error = null;
    }

    private Task SaveNameAsync() => WhileIdleAsync(async () =>
    {
        if (editingId is null || string.IsNullOrWhiteSpace(editedName)) return;
        var result = await AuthApiErrors.CallAsync(() => api.RenameAsync(new RenamePasskeyRequest
        {
            CredentialId = editingId, Name = editedName.Trim()
        }));
        if (result.IsError) { error = result.Message; return; }
        editingId = null;
        await LoadKeysAsync();
    });

    private Task DeleteAsync(UserPasskeyDto key) => WhileIdleAsync(async () =>
    {
        if (!HasProof) return;
        var options = new ConfirmOptions { OkButtonText = "Delete", CancelButtonText = "Cancel" };
        if (await dialogs.Confirm("Delete this passkey and sign out on all devices? You will need another sign-in method.", "Delete passkey", options) != true || disposed) return;
        changingCredentials = true;
        StateHasChanged();
        var result = await AuthApiErrors.CallAsync(() => api.DeleteAsync(new DeletePasskeyRequest
        {
            CredentialId = key.CredentialId, Proof = proof
        }));
        proof.Password = proof.Code = string.Empty;
        if (result.IsError) error = result.Message;
        else signInMessage = $"Passkey “{key.Name}” was deleted.";
    });

    private void ProtectAccountChange(LocationChangingContext context)
    {
        if (changingCredentials) context.PreventNavigation();
    }

    private async Task WhileIdleAsync(Func<Task> action)
    {
        if (busy || disposed) return;
        busy = true;
        error = null;
        try { await action(); }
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
