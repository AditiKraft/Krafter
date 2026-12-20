using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using AditiKraft.Krafter.Contracts.Common.Models;
using AditiKraft.Krafter.Contracts.Contracts.Auth;
using AditiKraft.Krafter.UI.Web.Client.Features.Auth;
using AditiKraft.Krafter.UI.Web.Client.Infrastructure.Auth;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Radzen;
using Radzen.Blazor;

namespace AditiKraft.Krafter.Tests.Auth;

public sealed class PasskeySettingsTests
{
    [Theory]
    [InlineData("null")]
    [InlineData("no-data")]
    [InlineData("no-ceremony")]
    [InlineData("invalid-json")]
    [InlineData("exception")]
    public async Task InvalidRegistrationOptionsClearProofAndKeepThePageRetryable(string failure)
    {
        await using var page = new SettingsPage();
        page.Api.Options = () => failure switch
        {
            "null" => null!,
            "no-data" => new Response<PasskeyOptionsResponse>(),
            "no-ceremony" => Response<PasskeyOptionsResponse>.Success(new("", "{}")),
            "invalid-json" => Response<PasskeyOptionsResponse>.Success(new("ceremony", "invalid-json")),
            _ => throw new InvalidOperationException("private-proof-failure")
        };
        await page.RenderAsync(async () =>
        {
            await page.EnterProofAsync();
            await page.ClickAsync("Add passkey");
            Assert.Equal(0, page.Browser.Prompts);
            Assert.Equal(0, page.Api.Registrations);
            Assert.Empty(page.Api.Submitted!.Password);
            Assert.Contains("role=\"alert\"", page.Root.ToHtmlString());
            Assert.DoesNotContain("private-proof-failure", page.Root.ToHtmlString());
            Assert.True(page.Button("Add passkey").Disabled);
            await page.EnterProofAsync();
            Assert.False(page.Button("Add passkey").Disabled);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingDevicePromptHasAlreadyClearedPasswordOrCodeAndCancellationDoesNotRegister(bool mfa)
    {
        await using var page = new SettingsPage();
        page.Api.Mfa = mfa;
        var prompt = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        page.Browser.Prompt = prompt.Task;
        await page.RenderAsync(async () =>
        {
            await page.EnterProofAsync();
            Task add = page.ClickAsync("Add passkey");
            try
            {
                Assert.Equal(1, page.Browser.Prompts);
                Assert.Equal(mfa ? "test-code" : "test-password", page.Api.ReceivedProof);
                Assert.Empty(page.Api.Submitted!.Password);
                Assert.Empty(page.Api.Submitted.Code);
                Assert.DoesNotContain(page.Api.ReceivedProof, page.Root.ToHtmlString());
            }
            finally
            {
                prompt.TrySetResult("""{"error":"The passkey request was canceled."}""");
                await add.WaitAsync(TimeSpan.FromSeconds(5));
            }
            Assert.Contains("The passkey request was canceled.", page.Root.ToHtmlString());
            Assert.Equal(0, page.Api.Registrations);
            Assert.Null(page.Guard.BlockingMessage);
        });
    }

    [Fact]
    public async Task EmptyListFailureMessageHasARetryThatLoadsTheKeys()
    {
        await using var page = new SettingsPage();
        page.Api.ListError = true;
        await page.RenderAsync(async () =>
        {
            Assert.Contains("Unable to complete authentication. Please try again.", page.Root.ToHtmlString());
            Assert.DoesNotContain("Loading passkeys", page.Root.ToHtmlString());
            page.Api.ListError = false;
            await page.ClickAsync("Try again");
            Assert.Contains("Desk key", page.Root.ToHtmlString());
            Assert.DoesNotContain("role=\"alert\"", page.Root.ToHtmlString());
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangedPasskeysRequireTheExplicitSignInReloadWithoutClearingAnotherSession(bool delete)
    {
        await using var page = new SettingsPage();
        await page.RenderAsync(async () =>
        {
            await page.EnterProofAsync();
            if (delete)
            {
                string[] labels = Regex.Matches(page.Root.ToHtmlString(), @"ID [A-F0-9]{10}").Select(m => m.Value).ToArray();
                Assert.Equal(2, labels.Length);
                Assert.NotEqual(labels[0], labels[1]);
                Task removal = page.ClickAsync("Delete");
                await Task.Yield();
                string confirmation = page.Dialog.ToHtmlString();
                page.Dialogs.Close(true);
                await removal.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Contains("Desk key", confirmation);
                Assert.Contains(labels[1], confirmation);
                Assert.DoesNotContain(labels[0], confirmation);
                Assert.Equal("second", page.Api.Deleted);
            }
            else
            {
                await page.ClickAsync("Add passkey");
                Assert.Equal(1, page.Api.Registrations);
            }

            Assert.Contains("Sign in again to continue.", page.Root.ToHtmlString());
            Assert.NotNull(page.Guard.BlockingMessage);
            NavigationLock navigationLock = page.All.OfType<NavigationLock>().Single();
            Assert.True(navigationLock.ConfirmExternalNavigation);
            await ((IHandleAfterRender)navigationLock).OnAfterRenderAsync();
            Assert.False(await page.Navigation.CanNavigateAsync());
            Assert.False(await page.Navigation.CanNavigateAsync("/login"));
            Assert.Null(page.Navigation.Target);
            await page.ClickAsync("Sign in again");
            Assert.Equal("/login", page.Navigation.Target);
            Assert.True(page.Navigation.ForceLoad);
            Assert.True(await page.Navigation.CanNavigateAsync(page.Navigation.Target!));
            Assert.True(await page.Navigation.CanNavigateAsync("https://app.example/login"));
            Assert.False(await page.Navigation.CanNavigateAsync("https://other.example/login"));
            Assert.False(await page.Navigation.CanNavigateAsync());
            Assert.False(navigationLock.ConfirmExternalNavigation);
        });
    }

    private sealed class SettingsPage : IAsyncDisposable, IComponentActivator
    {
        private readonly ServiceProvider services;
        private readonly HtmlRenderer renderer;
        public TestNavigation Navigation { get; } = new();
        public AccountSecurityNavigationGuard Guard { get; } = new();
        public PasskeyApi Api { get; } = new();
        public JavaScript Browser { get; } = new();
        public DialogService Dialogs => services.GetRequiredService<DialogService>();
        public List<IComponent> All { get; } = [];
        public HtmlRootComponent Root { get; private set; }
        public HtmlRootComponent Dialog { get; private set; }

        public SettingsPage()
        {
            var registrations = new ServiceCollection();
            registrations.AddLogging();
            registrations.AddRadzenComponents();
            registrations.AddSingleton<NavigationManager>(Navigation);
            registrations.AddSingleton<IJSRuntime>(Browser);
            registrations.AddSingleton(Guard);
            registrations.AddSingleton<IPasskeyApi>(Api);
            registrations.AddSingleton<ITwoFactorApi>(Api);
            registrations.AddSingleton<IComponentActivator>(this);
            services = registrations.BuildServiceProvider();
            renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        }

        public IComponent CreateInstance(Type type)
        {
            var component = (IComponent)ActivatorUtilities.CreateInstance(services, type);
            // Static rendering skips the browser-only initial load. Exercise the real retry handler.
            if (component is PasskeySettings)
                type.GetField("error", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(component, "Retry");
            All.Add(component);
            return component;
        }

        public Task RenderAsync(Func<Task> test) => renderer.Dispatcher.InvokeAsync(async () =>
        {
            Dialog = await renderer.RenderComponentAsync<RadzenDialog>();
            Root = await renderer.RenderComponentAsync<PasskeySettings>();
            await ClickAsync("Try again");
            await test();
        });

        public RadzenButton Button(string text) => All.OfType<RadzenButton>().Last(button => button.Text == text);
        public Task ClickAsync(string text) => Button(text).Click.InvokeAsync(new MouseEventArgs());
        private RadzenTextBox Input(string name) => All.OfType<RadzenTextBox>().Last(input => input.Name == name);
        public async Task EnterProofAsync()
        {
            await Input("NewKeyName").ValueChanged.InvokeAsync("Phone");
            if (Api.Mfa) await Input("PasskeyProofCode").ValueChanged.InvokeAsync("test-code");
            else await All.OfType<RadzenPassword>().Last().ValueChanged.InvokeAsync("test-password");
        }

        public async ValueTask DisposeAsync()
        {
            await renderer.DisposeAsync();
            await services.DisposeAsync();
        }
    }

    private sealed class TestNavigation : NavigationManager
    {
        public string? Target { get; private set; }
        public bool ForceLoad { get; private set; }
        public TestNavigation() => Initialize("https://app.example/", "https://app.example/account/passkeys");
        protected override void NavigateToCore(string uri, bool forceLoad) { Target = uri; ForceLoad = forceLoad; }
        protected override void SetNavigationLockState(bool value) { }
        public ValueTask<bool> CanNavigateAsync(string target = "https://app.example/users") =>
            NotifyLocationChangingAsync(target, null, false);
    }

    private sealed class JavaScript : IJSRuntime
    {
        public int Prompts { get; private set; }
        public Task<string> Prompt { get; set; } = Task.FromResult("""{"credentialJson":"{}"}""");
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) =>
            InvokeAsync<T>(identifier, CancellationToken.None, args);
        public async ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken token, object?[]? args)
        {
            if (identifier == "krafterPasskeys.supported") return (T)(object)true;
            if (identifier != "krafterPasskeys.prompt") return default!;
            Prompts++;
            return JsonSerializer.Deserialize<T>(await Prompt.WaitAsync(token), JsonSerializerOptions.Web)!;
        }
    }

    private sealed class PasskeyApi : IPasskeyApi, ITwoFactorApi
    {
        public bool Mfa { get; set; }
        public bool ListError { get; set; }
        public string ReceivedProof { get; private set; } = "";
        public TwoFactorManagementRequest? Submitted { get; private set; }
        public string? Deleted { get; private set; }
        public int Registrations { get; private set; }
        public Func<Response<PasskeyOptionsResponse>> Options { get; set; } =
            () => Response<PasskeyOptionsResponse>.Success(new("test-ceremony", "{}"));

        public Task<Response<TwoFactorStatusResponse>> StatusAsync(CancellationToken cancellationToken) =>
            Task.FromResult(Response<TwoFactorStatusResponse>.Success(new(Mfa, 2, true)));
        public Task<Response<List<UserPasskeyDto>>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult(ListError ? Response<List<UserPasskeyDto>>.CustomError(" ", 503) :
                Response<List<UserPasskeyDto>>.Success([
                    new("first", "Desk key", DateTimeOffset.UnixEpoch),
                    new("second", "Desk key", DateTimeOffset.UnixEpoch)]));
        public Task<Response<PasskeyOptionsResponse>> RegistrationOptionsAsync(TwoFactorManagementRequest proof,
            string? browserProof, CancellationToken cancellationToken)
        {
            Submitted = proof;
            ReceivedProof = Mfa ? proof.Code : proof.Password;
            return Task.FromResult(Options());
        }
        public Task<Response> RegisterAsync(PasskeyRegistrationRequest request, string? browserProof, CancellationToken cancellationToken)
        {
            Registrations++;
            return Task.FromResult(Response.Success());
        }
        public Task<Response> DeleteAsync(DeletePasskeyRequest request, CancellationToken cancellationToken)
        {
            Deleted = request.CredentialId;
            return Task.FromResult(Response.Success());
        }
        public Task<Response> RenameAsync(RenamePasskeyRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task<Response<TwoFactorChallengeResponse>> RequestEnrollmentEmailAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<Response<TwoFactorSetupResponse>> SetupAsync(TwoFactorManagementRequest proof, CancellationToken ct) => throw new NotSupportedException();
        public Task<Response> CancelAsync(CancelTwoFactorEnrollmentRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task<Response<RecoveryCodesResponse>> ConfirmAsync(TwoFactorRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task<Response> DisableAsync(TwoFactorManagementRequest proof, CancellationToken ct) => throw new NotSupportedException();
        public Task<Response<RecoveryCodesResponse>> RegenerateAsync(TwoFactorManagementRequest proof, CancellationToken ct) => throw new NotSupportedException();
    }
}
