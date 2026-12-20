using AditiKraft.Krafter.Backend.Web;
using AditiKraft.Krafter.Backend.Features.Roles.Common;
using AditiKraft.Krafter.Backend.Infrastructure.Persistence;
using AditiKraft.Krafter.Backend.Web.Authorization;
using AditiKraft.Krafter.Contracts.Common;
using AditiKraft.Krafter.Contracts.Common.Auth;
using AditiKraft.Krafter.Contracts.Common.Auth.Permissions;
using AditiKraft.Krafter.Contracts.Common.Models;
using AditiKraft.Krafter.Contracts.Contracts.Roles;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AditiKraft.Krafter.Backend.Features.Roles;

public sealed class DeleteRole
{
    internal sealed class Handler(
        RoleManager<ApplicationRole> roleManager,
        ApplicationDbContext db) : IScopedHandler
    {
        public async Task<Response> DeleteAsync(string id)
        {
            ApplicationRole? role = await roleManager.FindByIdAsync(id);

            if (role is null)
            {
                return Response.NotFound("Role Not Found");
            }

            if (RoleConstants.IsDefault(role.Name!))
            {
                return Response.Forbidden($"Not allowed to delete {role.Name} Role.");
            }

            role.IsDeleted = true;
            // An edit loaded before deletion must fail Identity's full-row concurrency check.
            role.ConcurrencyStamp = Guid.NewGuid().ToString();
            db.Roles.Update(role);

            List<ApplicationRoleClaim> krafterRoleClaims = await db.RoleClaims
                .Where(c => c.RoleId == id &&
                            c.ClaimType == AppClaimTypes.Permission)
                .ToListAsync();
            foreach (ApplicationRoleClaim krafterRoleClaim in krafterRoleClaims)
            {
                krafterRoleClaim.IsDeleted = true;
            }

            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                db.ChangeTracker.Clear();
                return Response.Conflict("The role changed. Reload it and try again.");
            }
            return new Response();
        }
    }

    public sealed class Route : IRouteRegistrar
    {
        public void MapRoute(IEndpointRouteBuilder endpointRouteBuilder)
        {
            RouteGroupBuilder roleGroup = endpointRouteBuilder.MapGroup(ApiRoutes.Roles)
                .AddFluentValidationFilter();

            roleGroup.MapDelete($"/{RouteSegment.ById}", async
                ([FromRoute] string id,
                    [FromServices] Handler handler) =>
                {
                    Response res = await handler.DeleteAsync(id);
                    return Results.Json(res, statusCode: res.StatusCode);
                })
                .Produces<Response>()
                .MustHavePermission(PermissionAction.Delete, PermissionResource.Roles);
        }
    }
}



