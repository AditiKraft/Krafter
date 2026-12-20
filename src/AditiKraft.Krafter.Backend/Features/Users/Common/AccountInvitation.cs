using System.Text.Encodings.Web;
using AditiKraft.Krafter.Backend.Infrastructure.Notifications;
using AditiKraft.Krafter.Contracts.Common.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;

namespace AditiKraft.Krafter.Backend.Features.Users.Common;

internal static class AccountInvitation
{
    public static async Task<SendEmailRequestInput> CreateAsync(UserManager<ApplicationUser> users,
        ApplicationUser user, CurrentTenantDetails tenant)
    {
        string token = await users.GeneratePasswordResetTokenAsync(user);
        string link = QueryHelpers.AddQueryString($"{tenant.TenantLink}/account/reset-password", "Token", token);
        HtmlEncoder html = HtmlEncoder.Default;
        return new SendEmailRequestInput
        {
            Email = user.Email!,
            Subject = "Set up your account",
            HtmlMessage = $"Hello {html.Encode(user.FirstName ?? string.Empty)} {html.Encode(user.LastName ?? string.Empty)},<br/><br/>" +
                          $"Your account for {html.Encode(tenant.Name ?? string.Empty)} is ready.<br/>" +
                          $"Your sign-in email is {html.Encode(user.Email!)}.<br/><br/>" +
                          $"<a href='{html.Encode(link)}'>Set your password</a> to sign in.<br/>" +
                          "This link expires in one hour. If it expires, use Forgot password to request a new link."
        };
    }
}
