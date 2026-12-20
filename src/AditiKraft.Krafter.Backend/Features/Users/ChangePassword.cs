using System.Text.Encodings.Web;
using AditiKraft.Krafter.Backend.Common.Auth;
using AditiKraft.Krafter.Backend.Common.Tenants;
using AditiKraft.Krafter.Backend.Features.Users.Common;
using AditiKraft.Krafter.Backend.Infrastructure.Jobs;
using AditiKraft.Krafter.Backend.Infrastructure.Notifications;
using AditiKraft.Krafter.Backend.Infrastructure.Persistence;
using AditiKraft.Krafter.Backend.Web;
using AditiKraft.Krafter.Contracts.Common;
using AditiKraft.Krafter.Contracts.Common.Models;
using AditiKraft.Krafter.Contracts.Contracts.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace AditiKraft.Krafter.Backend.Features.Users;

public sealed class ChangePassword
{
    internal sealed class Handler(
        UserManager<ApplicationUser> userManager,
        ApplicationDbContext db,
        ICurrentUser currentUser,
        ITenantGetterService tenantGetterService,
        IJobService jobService,
        ILogger<ChangePassword>? logger = null) : IScopedHandler
    {
        public async Task<Response> ChangePasswordAsync(ChangePasswordRequest request)
        {
            ApplicationUser? user = await userManager.FindByIdAsync(currentUser.GetUserId());
            if (user is null)
            {
                return new Response { IsError = true, Message = "User Not Found", StatusCode = 404 };
            }

            // Identity saves the password, security stamp and session version in one update.
            user.AuthenticationVersion++;
            IdentityResult result = await userManager.ChangePasswordAsync(user, request.Password, request.NewPassword);
            if (!result.Succeeded)
            {
                db.Entry(user).State = Microsoft.EntityFrameworkCore.EntityState.Detached;
                return new Response { IsError = true, Message = "Current password is incorrect", StatusCode = 400 };
            }

            string emailSubject = "Password Changed";
            HtmlEncoder html = HtmlEncoder.Default;
            string userName = html.Encode($"{user.FirstName} {user.LastName}");
            string emailBody = $@"
<html>
<head>
    <title>Password Changed</title>
</head>
<body>
    <p>Hello {userName},</p>
    <p>Your password has been successfully changed. If you did not initiate this change, please contact our support team immediately.</p>
    <p>Here are some tips to keep your account secure:</p>
    <ul>
        <li>Never share your password with anyone.</li>
    </ul>
    <p>Best regards,</p>
    <p>{html.Encode(tenantGetterService.Tenant.Name ?? string.Empty)} Team</p>
</body>
</html>";
            if (!string.IsNullOrWhiteSpace(user.Email))
            {
                try
                {
                    await jobService.EnqueueAsync(
                        new SendEmailRequestInput { Email = user.Email, Subject = emailSubject, HtmlMessage = emailBody },
                        nameof(Jobs.SendEmailJob),
                        CancellationToken.None);
                }
                catch (Exception exception)
                {
                    // Identity has committed the change. The client still needs to sign out.
                    // Queue errors can include the recipient or message payload.
                    logger?.LogWarning("Password change notification could not be queued. Failure type: {FailureType}.",
                        exception.GetType().Name);
                }
            }

            return new Response();
        }
    }

    public sealed class Route : IRouteRegistrar
    {
        public void MapRoute(IEndpointRouteBuilder endpointRouteBuilder)
        {
            RouteGroupBuilder userGroup = endpointRouteBuilder.MapGroup(ApiRoutes.Users)
                .AddFluentValidationFilter();

            userGroup.MapPost($"/{RouteSegment.ChangePassword}", async (
                    [FromBody] ChangePasswordRequest request,
                    [FromServices] Handler handler) =>
                {
                    Response res = await handler.ChangePasswordAsync(request);
                    return Results.Json(res, statusCode: res.StatusCode);
                })
                .Produces<Response>()
                .RequireAuthorization();
        }
    }
}
