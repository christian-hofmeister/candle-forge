using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace CandleForge.Api.Authentication;

public static class AuthenticationEndpoints
{
    public static WebApplication UseAdminAuthentication(this WebApplication app)
    {
        app.UseForwardedHeaders();
        app.UseAuthentication();
        app.UseAuthorization();
        app.Use(async (context, next) =>
        {
            // OIDC protocol callbacks are handled by authentication middleware before this point.
            if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method) &&
                !HttpMethods.IsOptions(context.Request.Method) && !HttpMethods.IsTrace(context.Request.Method))
            {
                try
                {
                    await context.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(context);
                }
                catch (AntiforgeryValidationException)
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    await context.Response.WriteAsJsonAsync(new { error = "A valid CSRF token is required." });
                    return;
                }
            }
            await next(context);
        });
        return app;
    }

    public static void MapAuthenticationEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/auth").WithTags("Authentication");
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            var options = context.HttpContext.RequestServices.GetRequiredService<IOptions<AdminAuthenticationOptions>>().Value;
            if (options.Enabled && !context.HttpContext.Request.IsHttps)
                return Results.Problem("Authentication endpoints require HTTPS.", statusCode: StatusCodes.Status400BadRequest);
            return await next(context);
        });

        group.MapGet("/session", (HttpContext context, IOptionsMonitor<AdminAuthenticationOptions> options) =>
        {
            var subject = AdministratorAccess.Subject(context.User);
            return TypedResults.Ok(new SessionResponse(subject is not null,
                AdministratorAccess.IsAdministrator(context.User, options.CurrentValue), subject,
                subject is not null ? AdministratorAccess.Issuer : null,
                subject is not null ? context.User.Identity?.Name : null));
        }).AllowAnonymous().WithName("GetSession").WithSummary("Inspect the current session and administrator access");

        group.MapGet("/login", (IOptions<AdminAuthenticationOptions> options) =>
        {
            if (!options.Value.Enabled)
                return Results.Problem("Microsoft authentication is not configured.", statusCode: StatusCodes.Status503ServiceUnavailable);
            return Results.Challenge(new AuthenticationProperties { RedirectUri = options.Value.PublicOrigin.TrimEnd('/') + "/" },
                [ApiAuthentication.MicrosoftScheme]);
        }).AllowAnonymous().WithName("Login").WithSummary("Start Microsoft sign-in in a browser")
            .Produces(StatusCodes.Status302Found).ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/csrf", (HttpContext context, IAntiforgery antiforgery) =>
        {
            var tokens = antiforgery.GetAndStoreTokens(context);
            return TypedResults.Ok(new CsrfResponse(tokens.RequestToken!, ApiAuthentication.CsrfHeader, tokens.FormFieldName));
        }).RequireAuthorization(ApiAuthentication.SignedInPolicy)
            .WithName("GetCsrfToken").WithSummary("Obtain a session-bound token for state-changing requests")
            .Produces(StatusCodes.Status401Unauthorized);

        group.MapPost("/logout", (IOptions<AdminAuthenticationOptions> options) =>
            Results.SignOut(new AuthenticationProperties { RedirectUri = options.Value.PublicOrigin.TrimEnd('/') + "/" },
                [ApiAuthentication.CookieScheme, ApiAuthentication.MicrosoftScheme]))
            .RequireAuthorization(ApiAuthentication.SignedInPolicy)
            .WithName("Logout").WithSummary("End the local session and initiate Microsoft sign-out")
            .WithDescription("Requires the session cookie and a matching X-CSRF-TOKEN header or antiforgery form field. Submit a normal form POST to navigate through Microsoft logout without a cross-origin fetch redirect.")
            .Produces(StatusCodes.Status302Found).Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized);
    }
}

public sealed record SessionResponse(bool IsAuthenticated, bool IsAdmin, string? Subject, string? Issuer, string? DisplayName);
public sealed record CsrfResponse(string RequestToken, string HeaderName, string FormFieldName);
