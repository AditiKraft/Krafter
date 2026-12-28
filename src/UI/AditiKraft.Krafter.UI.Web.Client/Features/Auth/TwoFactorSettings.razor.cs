using System.Text;
using AditiKraft.Krafter.Contracts.Contracts.Auth;
using AditiKraft.Krafter.UI.Web.Client.Common.Components.Dialogs;
using AditiKraft.Krafter.UI.Web.Client.Common.Models;
using AditiKraft.Krafter.UI.Web.Client.Infrastructure.Auth;

namespace AditiKraft.Krafter.UI.Web.Client.Features.Auth;

public partial class TwoFactorSettings(
    ITwoFactorApi api,
    IAuthenticationService authentication,
    AccountSecurityNavigationGuard securityNavigationGuard,
    DialogService dialogs,
    IJSRuntime js) : ComponentBase, IDisposable
{
    private enum SettingsAction
    {
        LoadStatus,
        SendEnrollmentEmail,
        BeginSetup,
        ConfirmSetup,
        RegenerateCodes,
        Disable,
        CancelSetup
    }

    private readonly TwoFactorManagementRequest proof = new();
    private readonly TwoFactorRequest confirmation = new();
    private TwoFactorStatusResponse? status;
    private TwoFactorSetupResponse? setup;
    private DateTimeOffset enrollmentEmailExpiresAt;
    private SettingsAction? pendingAction;
    private string? error;
    private string? navigationWarning;
    private IDisposable? navigationGuardRegistration;

    private IReadOnlyList<string>? recoveryCodes;
    private bool recoveryCodesSaved;
    private bool downloadingCodes;
    private bool downloadRequested;
    private bool signingOut;
    private bool signInRequired;

    private bool IsBusy => pendingAction is not null;
    private string QrImage =>
        "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(setup!.QrCodeSvg));

    private bool GuardNavigation => NavigationBlockingMessage is not null;
    private string? NavigationBlockingMessage => pendingAction switch
    {
        SettingsAction.BeginSetup or SettingsAction.ConfirmSetup or SettingsAction.RegenerateCodes =>
            "Please wait for the account security request to finish before leaving this page.",
        _ when recoveryCodes is not null && !recoveryCodesSaved =>
            "Save your recovery codes and confirm that you have saved them before leaving this page.",
        _ => null
    };

    protected override async Task OnInitializedAsync()
    {
        navigationGuardRegistration = securityNavigationGuard.Register(() => NavigationBlockingMessage);
        LocalAppState.CurrentPageTitle = "Two-factor authentication";
        // Secret-bearing setup and recovery responses never participate in SSR persistence.
        if (OperatingSystem.IsBrowser())
        {
            await LoadStatusAsync();
        }
    }

    private async Task RunAsync(SettingsAction action, Func<Task> execute)
    {
        bool needsProof = action is SettingsAction.BeginSetup
            or SettingsAction.RegenerateCodes or SettingsAction.Disable;
        if (IsBusy || (needsProof && !HasManagementProof()))
        {
            return;
        }

        if (action == SettingsAction.ConfirmSetup && string.IsNullOrWhiteSpace(confirmation.Code))
        {
            error = "Enter your six-digit authenticator code.";
            return;
        }

        // Guard the confirmation dialog too. Leaving cannot undo a committed recovery code replacement.
        pendingAction = action;
        error = null;
        navigationWarning = null;
        try
        {
            await execute();
        }
        finally
        {
            if (needsProof)
            {
                proof.Password = string.Empty;
                proof.Code = string.Empty;
            }
            if (action == SettingsAction.ConfirmSetup)
            {
                confirmation.Code = string.Empty;
            }
            pendingAction = null;
            navigationWarning = null;
        }
    }

    private bool HasManagementProof()
    {
        if (status is null)
        {
            return false;
        }

        error = status switch
        {
            { IsEnabled: true } when string.IsNullOrWhiteSpace(proof.Code) =>
                "Enter your authenticator or recovery code.",
            { IsEnabled: false, HasPassword: true } when string.IsNullOrWhiteSpace(proof.Password) =>
                "Enter your current password.",
            { IsEnabled: false, HasPassword: false }
                when proof.EnrollmentEmailId is null || string.IsNullOrWhiteSpace(proof.Code) =>
                "Request a verification code and enter the code from your email.",
            _ => null
        };
        return error is null;
    }

    private async Task LoadStatusAsync()
    {
        status = null;
        error = null;
        // Remove the previous setup key from the page while the status request is pending.
        StateHasChanged();
        Response<TwoFactorStatusResponse> result = await AuthApiErrors.CallAsync(() => api.StatusAsync());
        if (result.IsError)
        {
            error = result.Message;
        }
        else
        {
            status = result.Data;
        }
    }

    private Task RetryStatusAsync() => status is null && error is not null
        ? RunAsync(SettingsAction.LoadStatus, LoadStatusAsync)
        : Task.CompletedTask;

    private Task SendEnrollmentEmailAsync() => RunAsync(SettingsAction.SendEnrollmentEmail, async () =>
    {
        var result = await AuthApiErrors.CallAsync(() => api.RequestEnrollmentEmailAsync());
        if (result.IsError)
        {
            error = result.Message;
            if (result.StatusCode != 429)
            {
                proof.EnrollmentEmailId = null;
                proof.Code = string.Empty;
            }
            return;
        }

        proof.EnrollmentEmailId = result.Data!.Id;
        enrollmentEmailExpiresAt = result.Data.ExpiresAt;
        proof.Code = string.Empty;
    });

    private Task BeginSetupAsync() => RunAsync(SettingsAction.BeginSetup, async () =>
    {
        var result = await AuthApiErrors.CallAsync(() => api.SetupAsync(proof));
        if (result.IsError)
        {
            error = result.Message;
            return;
        }

        proof.EnrollmentEmailId = null;
        setup = result.Data!;
        confirmation.ChallengeId = setup.EnrollmentId;
    });

    private Task ConfirmSetupAsync(TwoFactorRequest _) => RunAsync(SettingsAction.ConfirmSetup, async () =>
    {
        var result = await AuthApiErrors.CallAsync(() => api.ConfirmAsync(confirmation));
        if (result.IsError && result.StatusCode == 401)
        {
            await EndSetupAsync();
            error ??= result.Message ?? "Setup expired. Begin setup again.";
        }
        else
        {
            HandleRecoveryCodes(result);
        }
    });

    private Task RegenerateCodesAsync() => RunAsync(SettingsAction.RegenerateCodes, async () =>
    {
        if (await dialogs.Confirm("This invalidates every previous recovery code and session. Continue?",
                "Replace recovery codes", ConfirmationOptions.Destructive("Replace codes")) == true)
        {
            HandleRecoveryCodes(await AuthApiErrors.CallAsync(() => api.RegenerateAsync(proof)));
        }
    });

    private void HandleRecoveryCodes(Response<RecoveryCodesResponse> result)
    {
        if (result.IsError)
        {
            error = result.Message;
            return;
        }

        setup = null;
        confirmation.ChallengeId = string.Empty;
        recoveryCodes = result.Data!.Codes;
        recoveryCodesSaved = false;
        downloadRequested = false;
    }

    private Task DisableAsync() => RunAsync(SettingsAction.Disable, async () =>
    {
        if (await dialogs.Confirm("Disable two-factor authentication and revoke your previous sessions?",
                "Disable two-factor authentication", ConfirmationOptions.Destructive("Disable")) != true)
        {
            return;
        }

        Response result = await AuthApiErrors.CallAsync(() => api.DisableAsync(proof));
        if (result.IsError)
        {
            error = result.Message;
            return;
        }

        signInRequired = true;
        await SignInAgainAsync();
    });

    private Task CancelSetupAsync()
    {
        if (setup is null)
        {
            return Task.CompletedTask;
        }

        var request = new CancelTwoFactorEnrollmentRequest { EnrollmentId = setup.EnrollmentId };
        return RunAsync(SettingsAction.CancelSetup, async () =>
        {
            Response result = await AuthApiErrors.CallAsync(() => api.CancelAsync(request));
            if (result.IsError)
            {
                error = result.Message ?? "Unable to cancel setup. Please try again.";
                return;
            }

            await EndSetupAsync();
        });
    }

    private async Task EndSetupAsync()
    {
        setup = null;
        confirmation.Code = string.Empty;
        confirmation.ChallengeId = string.Empty;
        proof.UseRecoveryCode = false;
        // A recovery code used to start replacement stays consumed after cancellation or expiry.
        await LoadStatusAsync();
    }

    private void PreventRecoveryCodeLoss(LocationChangingContext context)
    {
        if (NavigationBlockingMessage is not { } message)
        {
            return;
        }

        context.PreventNavigation();
        navigationWarning = message;
    }

    private void AcknowledgeSavedCodes(bool saved)
    {
        if (recoveryCodes is null || downloadingCodes || signingOut)
        {
            return;
        }

        recoveryCodesSaved = saved;
        navigationWarning = null;
    }

    private async Task DownloadCodesAsync()
    {
        if (recoveryCodes is null || downloadingCodes || signingOut)
        {
            return;
        }

        downloadingCodes = true;
        error = null;
        try
        {
            await js.InvokeVoidAsync("krafterDownloadRecoveryCodes", string.Join(Environment.NewLine, recoveryCodes));
            // Starting a browser download does not prove the user saved the file.
            downloadRequested = true;
        }
        catch (JSException)
        {
            error = "Unable to start the download. Copy the recovery codes above to a safe place, " +
                "then confirm that you saved them.";
        }
        finally
        {
            downloadingCodes = false;
        }
    }

    private async Task SignInAgainAsync()
    {
        if (signingOut || downloadingCodes || GuardNavigation)
        {
            return;
        }

        signingOut = true;
        error = null;
        try
        {
            if (await authentication.LogoutAsync("MFA settings changed"))
            {
                recoveryCodes = null;
                setup = null;
            }
            else
            {
                error = authentication.ErrorMessage;
            }
        }
        finally
        {
            signingOut = false;
        }
    }

    public void Dispose() => navigationGuardRegistration?.Dispose();
}
