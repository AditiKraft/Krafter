using System.Net;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using AditiKraft.Krafter.Backend.Common.Auth;
using AditiKraft.Krafter.Backend.Common.Tenants;
using AditiKraft.Krafter.Backend.Features.Tenants.Common;
using AditiKraft.Krafter.Backend.Features.Users;
using AditiKraft.Krafter.Backend.Features.Users.Common;
using AditiKraft.Krafter.Backend.Infrastructure.Jobs;
using AditiKraft.Krafter.Backend.Infrastructure.Notifications;
using AditiKraft.Krafter.Contracts.Contracts.Roles;
using AditiKraft.Krafter.Contracts.Contracts.Tenants;
using AditiKraft.Krafter.Contracts.Contracts.Users;
using AditiKraft.Krafter.Tests.Auth;
using AditiKraft.Krafter.Tests.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AditiKraft.Krafter.Tests.Notifications;

public sealed class EmailTemplateEncodingTests
{
    private const string FirstName = "<a href='https://attacker.example'>Verify</a>";
    private const string LastName = "O'Neil & Sons <img src=x>";
    private const string TenantName = "<a href='https://e.test'>Team</a>";

    [Fact]
    public async Task AccountEmailTreatsValidMarkupNamesAsTextAndSendsASingleUseSetupLink()
    {
        await using var context = new IdentityTestContext();
        await context.AddRoleAsync(RoleConstants.Basic);
        context.Tenant.Tenant.Name = TenantName;
        var request = new CreateUserRequest
        {
            FirstName = FirstName, LastName = LastName,
            Email = "recipient@example.test", UserName = "recipient@example.test"
        };
        Assert.True(new CreateUserRequestValidator().Validate(request).IsValid);
        Assert.True(new CreateOrUpdateTenantRequestValidator().Validate(new CreateOrUpdateTenantRequest
        {
            Identifier = "blue", Name = TenantName, AdminEmail = request.Email,
            IsActive = true, ValidUpto = DateTime.UtcNow.AddDays(1)
        }).IsValid);

        var result = await context.Mutations.CreateAsync(request, CancellationToken.None);

        Assert.False(result.IsError);
        SendEmailRequestInput message = Assert.Single(context.Jobs.Emails);
        Assert.Equal(request.Email, message.Email);
        AssertEncodedNames(message.HtmlMessage);
        await AssertInvitationAsync(context.Users, await context.Db.Users.SingleAsync(), context.Tenant.Tenant.TenantLink, message);
    }

    [Fact]
    public async Task ForgotPasswordEmailEncodesStoredNamesAndRetainsAUsableResetLink()
    {
        using var harness = new MfaHarness();
        using MfaScope scope = harness.Scope();
        var user = await scope.AddUserAsync();
        user.FirstName = FirstName;
        user.LastName = LastName;
        Assert.True((await scope.Users.UpdateAsync(user)).Succeeded);
        ITenantGetterService tenant = scope.Services.GetRequiredService<ITenantGetterService>();
        tenant.Tenant.Name = TenantName;
        var jobs = new RecordingJobs();
        var handler = new ForgotPassword.Handler(scope.Users, tenant, jobs, NullLogger<ForgotPassword>.Instance);

        Assert.False((await handler.ForgotPasswordAsync(new() { Email = user.Email! })).IsError);

        SendEmailRequestInput message = Assert.Single(jobs.Emails);
        AssertEncodedNames(message.HtmlMessage);
        var link = new Uri(ReadOnlyAnchor(message.HtmlMessage));
        Assert.Equal(new Uri(tenant.Tenant.TenantLink).Host, link.Host);
        Assert.Equal("/account/reset-password", link.AbsolutePath);
        string proof = QueryHelpers.ParseQuery(link.Query)["Token"].ToString();
        Assert.False(string.IsNullOrWhiteSpace(proof));
        var reset = await new ResetPassword.Handler(scope.Users, scope.Db).ResetPasswordAsync(new()
        { Email = user.Email, Token = proof, Password = "ChangedPassword1!" });
        Assert.False(reset.IsError);
    }

    [Fact]
    public async Task ChangedPasswordEmailEncodesStoredNamesWithoutAddingAttackerMarkup()
    {
        using var harness = new MfaHarness();
        using MfaScope scope = harness.Scope();
        var user = await scope.AddUserAsync();
        user.FirstName = FirstName;
        user.LastName = LastName;
        Assert.True((await scope.Users.UpdateAsync(user)).Succeeded);
        var current = (CurrentUser)scope.Services.GetRequiredService<ICurrentUser>();
        current.SetCurrentUserId(user.Id);
        ITenantGetterService tenant = scope.Services.GetRequiredService<ITenantGetterService>();
        tenant.Tenant.Name = TenantName;
        var jobs = new RecordingJobs();

        var result = await new ChangePassword.Handler(scope.Users, scope.Db, current, tenant, jobs).ChangePasswordAsync(new()
        { Password = MfaHarness.Password, NewPassword = "ChangedPassword1!", ConfirmNewPassword = "ChangedPassword1!" });

        Assert.False(result.IsError);
        SendEmailRequestInput message = Assert.Single(jobs.Emails);
        AssertEncodedNames(message.HtmlMessage);
        Assert.Empty(Regex.Matches(message.HtmlMessage, "<a\\b", RegexOptions.IgnoreCase).Cast<Match>());
        Assert.Contains("<p>Your password has been successfully changed.", message.HtmlMessage);
    }

    [Fact]
    public async Task WelcomeEmailEncodesIdentityTextAndSendsASingleUseSetupLink()
    {
        var services = new ServiceCollection();
        DomainTestServices.Register(services, "mail-tenant");
        // Apostrophes are valid in mail addresses when the configured username policy permits them.
        services.Configure<IdentityOptions>(options => options.User.AllowedUserNameCharacters += "'");
        await using ServiceProvider provider = services.BuildServiceProvider();
        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        ITenantGetterService tenant = scope.ServiceProvider.GetRequiredService<ITenantGetterService>();
        tenant.Tenant.AdminEmail = "o'brien@example.test";

        await scope.ServiceProvider.GetRequiredService<DataSeedService>().SeedAsync();

        SendEmailRequestInput message = Assert.Single(provider.GetRequiredService<DomainJobs>().Emails);
        Assert.Equal(tenant.Tenant.AdminEmail, message.Email);
        Assert.Contains(HtmlEncoder.Default.Encode(tenant.Tenant.AdminEmail), message.HtmlMessage);
        Assert.DoesNotContain(tenant.Tenant.AdminEmail, message.HtmlMessage);
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        await AssertInvitationAsync(users, (await users.FindByEmailAsync(tenant.Tenant.AdminEmail))!, tenant.Tenant.TenantLink, message);
    }

    private static void AssertEncodedNames(string html)
    {
        foreach (string value in new[] { FirstName, LastName, TenantName })
        {
            Assert.Contains(HtmlEncoder.Default.Encode(value), html);
            Assert.DoesNotContain(value, html);
        }
        Assert.DoesNotContain("<img", html, StringComparison.OrdinalIgnoreCase);
    }

    private static string ReadOnlyAnchor(string html)
    {
        Assert.Single(Regex.Matches(html, "<a\\b", RegexOptions.IgnoreCase).Cast<Match>());
        Match anchor = Assert.Single(Regex.Matches(html, "<a href='([^']+)'>([^<]*)</a>").Cast<Match>());
        return WebUtility.HtmlDecode(anchor.Groups[1].Value);
    }

    private static async Task AssertInvitationAsync(UserManager<ApplicationUser> users, ApplicationUser user,
        string tenantLink, SendEmailRequestInput message)
    {
        Assert.DoesNotContain("Password:", message.HtmlMessage, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Your password is", message.HtmlMessage);
        var link = new Uri(ReadOnlyAnchor(message.HtmlMessage));
        Assert.Equal(tenantLink + "/account/reset-password", link.GetLeftPart(UriPartial.Path));
        string token = QueryHelpers.ParseQuery(link.Query)["Token"].ToString();
        Assert.True((await users.ResetPasswordAsync(user, token, "FirstPassword1!")).Succeeded);
        Assert.False((await users.ResetPasswordAsync(user, token, "DifferentPassword1!")).Succeeded);
    }

    private sealed class RecordingJobs : IJobService
    {
        public List<SendEmailRequestInput> Emails { get; } = [];
        public Task EnqueueAsync<T>(T requestInput, string methodName, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Emails.Add(Assert.IsType<SendEmailRequestInput>(requestInput));
            return Task.CompletedTask;
        }
    }
}
