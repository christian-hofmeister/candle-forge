using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace CandleForge.Api.Authentication;

public sealed class AdministratorRequirement : IAuthorizationRequirement;

public sealed class AdministratorAuthorizationHandler(IOptionsMonitor<AdminAuthenticationOptions> options)
    : AuthorizationHandler<AdministratorRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, AdministratorRequirement requirement)
    {
        // Check the allowlist on each request; an existing cookie does not retain revoked admin access.
        if (AdministratorAccess.IsAdministrator(context.User, options.CurrentValue))
            context.Succeed(requirement);
        return Task.CompletedTask;
    }
}
