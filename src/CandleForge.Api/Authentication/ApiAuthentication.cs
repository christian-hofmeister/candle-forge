using System.Net;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.OpenApi;

namespace CandleForge.Api.Authentication;

public static class ApiAuthentication
{
    public const string CookieScheme = "Session";
    public const string MicrosoftScheme = "Microsoft";
    public const string SignedInPolicy = "SignedIn";
    public const string CsrfHeader = "X-CSRF-TOKEN";

    public static IServiceCollection AddAdminAuthentication(this IServiceCollection services,
        IConfiguration configuration, IWebHostEnvironment environment)
    {
        var section = configuration.GetSection(AdminAuthenticationOptions.SectionName);
        var settings = section.Get<AdminAuthenticationOptions>() ?? new();
        services.AddOptions<AdminAuthenticationOptions>().Bind(section)
            .Validate(options => !options.Enabled || Guid.TryParse(options.ClientId, out _),
                "AdminAuthentication:ClientId must be an application GUID when authentication is enabled.")
            .Validate(options => !options.Enabled || !string.IsNullOrWhiteSpace(options.ClientSecret),
                "AdminAuthentication:ClientSecret is required when authentication is enabled.")
            .Validate(options => !options.Enabled || AdminAuthenticationOptions.IsValidOrigin(options.PublicOrigin),
                "AdminAuthentication:PublicOrigin must be an HTTPS origin without a path, query or fragment.")
            .Validate(options => !options.Enabled || AdminAuthenticationOptions.IsExternalKeyDirectory(
                options.DataProtectionKeysPath, environment.ContentRootPath),
                "AdminAuthentication:DataProtectionKeysPath must be an existing absolute directory outside the application directory.")
            .Validate(options => options.AdminSubjects is not null &&
                options.AdminSubjects.All(subject => !string.IsNullOrWhiteSpace(subject)),
                "AdminAuthentication:AdminSubjects must contain only nonempty subject identifiers.")
            .ValidateOnStart();

        var protection = services.AddDataProtection().SetApplicationName($"CandleForge.Api.{environment.EnvironmentName}");
        if (settings.Enabled && Path.IsPathFullyQualified(settings.DataProtectionKeysPath))
            protection.PersistKeysToFileSystem(new DirectoryInfo(settings.DataProtectionKeysPath));

        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = 1;
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
            // Nginx runs on this host. Never trust arbitrary forwarded headers.
            options.KnownProxies.Add(IPAddress.Loopback);
            options.KnownProxies.Add(IPAddress.IPv6Loopback);
        });

        var cookiePrefix = $"__Host-CandleForge.{environment.EnvironmentName}";
        services.AddOpenApi(options =>
        {
            options.AddDocumentTransformer((document, context, cancellationToken) =>
            {
                document.Components ??= new OpenApiComponents();
                document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
                document.Components.SecuritySchemes[CookieScheme] = new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.ApiKey,
                    In = ParameterLocation.Cookie,
                    Name = $"{cookiePrefix}.Session",
                    Description = "Server-managed HttpOnly session cookie obtained through Microsoft login. State-changing requests also require a CSRF token."
                };
                return Task.CompletedTask;
            });
            options.AddOperationTransformer((operation, context, cancellationToken) =>
            {
                if (!context.Description.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any())
                {
                    operation.Security = [new OpenApiSecurityRequirement
                    {
                        [new OpenApiSecuritySchemeReference(CookieScheme, context.Document)] = []
                    }];
                    operation.Responses ??= new OpenApiResponses();
                    operation.Responses.TryAdd("401", new OpenApiResponse { Description = "Sign-in required." });
                    var signedInOnly = context.Description.ActionDescriptor.EndpointMetadata.OfType<IAuthorizeData>()
                        .Any(metadata => metadata.Policy == SignedInPolicy);
                    if (!signedInOnly)
                        operation.Responses.TryAdd("403", new OpenApiResponse { Description = "Administrator approval required." });
                }
                return Task.CompletedTask;
            });
        });
        services.AddAntiforgery(options =>
        {
            options.HeaderName = CsrfHeader;
            options.Cookie.Name = $"{cookiePrefix}.Csrf";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.Path = "/";
        });

        var authentication = services.AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = CookieScheme;
            options.DefaultChallengeScheme = CookieScheme;
            options.DefaultSignInScheme = CookieScheme;
        }).AddCookie(CookieScheme, options =>
        {
            options.Cookie.Name = $"{cookiePrefix}.Session";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.Cookie.Path = "/";
            options.ExpireTimeSpan = TimeSpan.FromHours(8);
            options.SlidingExpiration = false;
            options.Events.OnRedirectToLogin = context =>
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            };
            options.Events.OnRedirectToAccessDenied = context =>
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            };
            options.Events.OnValidatePrincipal = context =>
            {
                var options = context.HttpContext.RequestServices.GetRequiredService<IOptionsMonitor<AdminAuthenticationOptions>>().CurrentValue;
                if (!options.Enabled || context.Principal is null || AdministratorAccess.Subject(context.Principal) is null)
                    context.RejectPrincipal();
                return Task.CompletedTask;
            };
        });

        if (settings.Enabled)
        {
            authentication.AddOpenIdConnect(MicrosoftScheme, options =>
            {
                options.Authority = "https://login.microsoftonline.com/consumers/v2.0";
                options.ClientId = settings.ClientId;
                options.ClientSecret = settings.ClientSecret;
                options.SignInScheme = CookieScheme;
                options.ResponseType = OpenIdConnectResponseType.Code;
                options.UsePkce = true;
                options.MapInboundClaims = false;
                // Preserve the validated issuer in the session for issuer/subject authorization.
                options.ClaimActions.Remove("iss");
                options.SaveTokens = false;
                options.UseTokenLifetime = false;
                options.GetClaimsFromUserInfoEndpoint = false;
                options.Scope.Clear();
                options.Scope.Add("openid");
                options.Scope.Add("profile");
                options.CallbackPath = "/api/signin-oidc";
                options.SignedOutCallbackPath = "/api/signout-callback-oidc";
                options.RemoteSignOutPath = "/api/signout-oidc";
                options.NonceCookie.Name = $"{cookiePrefix}.Nonce.";
                options.CorrelationCookie.Name = $"{cookiePrefix}.Correlation.";
                options.NonceCookie.Path = "/";
                options.CorrelationCookie.Path = "/";
                options.NonceCookie.SecurePolicy = CookieSecurePolicy.Always;
                options.CorrelationCookie.SecurePolicy = CookieSecurePolicy.Always;
                options.NonceCookie.HttpOnly = true;
                options.CorrelationCookie.HttpOnly = true;
                options.NonceCookie.SameSite = SameSiteMode.None;
                options.CorrelationCookie.SameSite = SameSiteMode.None;
                options.TokenValidationParameters.ValidateIssuer = true;
                options.TokenValidationParameters.ValidIssuer = AdministratorAccess.Issuer;
                options.TokenValidationParameters.NameClaimType = "name";
                options.Events.OnRedirectToIdentityProvider = context =>
                {
                    // A fixed origin avoids trusting a client-supplied Host header for callbacks.
                    context.ProtocolMessage.RedirectUri = settings.PublicOrigin.TrimEnd('/') + options.CallbackPath;
                    return Task.CompletedTask;
                };
                options.Events.OnRedirectToIdentityProviderForSignOut = context =>
                {
                    context.ProtocolMessage.PostLogoutRedirectUri = settings.PublicOrigin.TrimEnd('/') + options.SignedOutCallbackPath;
                    return Task.CompletedTask;
                };
                options.Events.OnTokenValidated = context =>
                {
                    if (context.Principal is null || AdministratorAccess.Subject(context.Principal) is null ||
                        context.Principal.FindFirst("tid")?.Value != AdministratorAccess.ConsumerTenant)
                        context.Fail("The Microsoft account identity is not supported.");
                    return Task.CompletedTask;
                };
                options.Events.OnRemoteFailure = context =>
                {
                    context.HandleResponse();
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return context.Response.WriteAsJsonAsync(new { error = "Microsoft authentication failed. Please try signing in again." });
                };
            });
        }

        services.AddAuthorization(options =>
        {
            options.FallbackPolicy = new AuthorizationPolicyBuilder(CookieScheme)
                .RequireAuthenticatedUser()
                .AddRequirements(new AdministratorRequirement())
                .Build();
            options.DefaultPolicy = options.FallbackPolicy;
            options.AddPolicy(SignedInPolicy, policy => policy.AddAuthenticationSchemes(CookieScheme)
                .RequireAuthenticatedUser());
        });
        services.AddSingleton<IAuthorizationHandler, AdministratorAuthorizationHandler>();
        return services;
    }
}
