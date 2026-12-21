using System.Security.Claims;
using FurpaMerkezApi.Application.Security;
using Microsoft.AspNetCore.Authorization;

namespace FurpaMerkezApi.WebApi.Security;

public sealed class PermissionAuthorizationHandler : AuthorizationHandler<PermissionRequirement>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        PermissionRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated != true)
        {
            return Task.CompletedTask;
        }

        if (HasAdministratorRole(context.User))
        {
            context.Succeed(requirement);
            return Task.CompletedTask;
        }

        if (HasPermissionClaim(context.User, requirement.PermissionCode))
        {
            context.Succeed(requirement);
        }
        return Task.CompletedTask;
    }

    private static bool HasAdministratorRole(ClaimsPrincipal user) =>
        user.Claims.Any(claim =>
            string.Equals(claim.Type, ClaimTypes.Role, StringComparison.OrdinalIgnoreCase) &&
            AuthorizationConstants.IsAdministratorRole(claim.Value));

    private static bool HasPermissionClaim(ClaimsPrincipal user, string permissionCode) =>
        user.Claims.Any(claim =>
            string.Equals(claim.Type, AuthorizationConstants.PermissionClaimType, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(claim.Value, permissionCode, StringComparison.OrdinalIgnoreCase));

}
