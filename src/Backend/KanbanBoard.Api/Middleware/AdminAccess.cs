using KanbanBoard.Api.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;

namespace KanbanBoard.Api.Middleware;

/// <summary>
/// Admin cookie check (1.29.0): a cookie issued before the admin password was
/// changed or removed no longer unlocks anything.
/// </summary>
public static class AdminSessionValidator
{
    public const string PasswordVersionClaim = "qatrack:apwv";

    public static async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        var options = context.HttpContext.RequestServices.GetRequiredService<IOptionsMonitor<AccessControlOptions>>().CurrentValue;
        var issuedFor = context.Principal?.FindFirst(PasswordVersionClaim)?.Value;
        if (!options.IsAdminConfigured ||
            !string.Equals(issuedFor, SharedPasswordHasher.Fingerprint(options.AdminPasswordHash), StringComparison.Ordinal))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(AccessControlDefaults.AdminScheme);
        }
    }
}

/// <summary>
/// Requires the Settings screen to be unlocked with the admin password
/// (<see cref="AccessControlOptions.AdminPasswordHash"/>). The board's own
/// password (when set) is still required too, by <see cref="AccessControlMiddleware"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class RequireAdminAttribute : Attribute, IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var http = context.HttpContext;
        var options = http.RequestServices.GetRequiredService<IOptionsMonitor<AccessControlOptions>>().CurrentValue;
        if (!options.IsAdminConfigured)
        {
            context.Result = Problem(StatusCodes.Status403Forbidden, "No admin password",
                "Settings are locked until an admin password is set on the server: sudo qatrack-admin set-admin-password");
            return;
        }

        var result = await http.AuthenticateAsync(AccessControlDefaults.AdminScheme);
        if (!result.Succeeded)
        {
            context.Result = Problem(StatusCodes.Status401Unauthorized, "Admin password required",
                "Enter the admin password to change settings.");
        }
    }

    private static ObjectResult Problem(int status, string title, string detail) =>
        new(new ProblemDetails { Status = status, Title = title, Detail = detail })
        {
            StatusCode = status,
            ContentTypes = { "application/problem+json" },
        };
}
