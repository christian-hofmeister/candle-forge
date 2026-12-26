using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CandleForge.Api;
using CandleForge.Api.Authentication;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace CandleForge.Tests;

public sealed class AuthenticationTests
{
    [Fact]
    public async Task DisabledAuthenticationKeepsPublicEndpointsAndDeniesProtectedRequests()
    {
        await using var host = await AuthenticationHost.Create(enabled: false);
        using var session = await host.Client.GetAsync("/api/auth/session");
        Assert.False((await ReadJson(session)).GetProperty("isAuthenticated").GetBoolean());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await host.Client.GetAsync("/api/auth/login")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync("/api/admin-probe")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/api/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/api/openapi/v1.json")).StatusCode);
    }

    [Fact]
    public async Task AnonymousRequestsReturn401InsteadOfRedirectingToMicrosoft()
    {
        await using var host = await AuthenticationHost.Create();
        using var response = await host.Client.GetAsync("/api/admin-probe");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync("/api/auth/csrf")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.PostAsync("/api/auth/logout", null)).StatusCode);
    }

    [Fact]
    public async Task LoginUsesCodePkceAndFixedOriginWithoutGraphPermissions()
    {
        await using var host = await AuthenticationHost.Create();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/login?returnUrl=https://evil.example");
        request.Headers.Host = "evil.example";
        using var response = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var query = QueryHelpers.ParseQuery(response.Headers.Location!.Query);
        Assert.Equal("code", query["response_type"].ToString());
        Assert.Equal("S256", query["code_challenge_method"].ToString());
        Assert.False(string.IsNullOrEmpty(query["code_challenge"]));
        Assert.Equal("https://staging.example/api/signin-oidc", query["redirect_uri"].ToString());
        Assert.Equal("openid profile", query["scope"].ToString());
        Assert.DoesNotContain("client_secret", response.Headers.Location.ToString());
        Assert.All(response.Headers.GetValues("Set-Cookie"), cookie =>
        {
            Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public async Task OpenApiDistinguishesPublicAndCookieProtectedOperations()
    {
        await using var host = await AuthenticationHost.Create();
        using var document = JsonDocument.Parse(await host.Client.GetStringAsync("/api/openapi/v1.json"));
        var root = document.RootElement;
        var scheme = root.GetProperty("components").GetProperty("securitySchemes").GetProperty(ApiAuthentication.CookieScheme);
        Assert.Equal("cookie", scheme.GetProperty("in").GetString());
        Assert.Equal(host.SessionCookieName, scheme.GetProperty("name").GetString());
        var paths = root.GetProperty("paths");
        Assert.False(paths.GetProperty("/api/health").GetProperty("get").TryGetProperty("security", out _));
        Assert.False(paths.GetProperty("/api/auth/session").GetProperty("get").TryGetProperty("security", out _));
        var admin = paths.GetProperty("/api/admin-probe").GetProperty("get");
        Assert.True(admin.GetProperty("security")[0].TryGetProperty(ApiAuthentication.CookieScheme, out _));
        Assert.True(admin.GetProperty("responses").TryGetProperty("401", out _));
        Assert.True(admin.GetProperty("responses").TryGetProperty("403", out _));
        var csrf = paths.GetProperty("/api/auth/csrf").GetProperty("get");
        Assert.True(csrf.GetProperty("security")[0].TryGetProperty(ApiAuthentication.CookieScheme, out _));
    }

    [Theory]
    [InlineData(false, HttpStatusCode.Forbidden)]
    [InlineData(true, HttpStatusCode.OK)]
    public async Task ValidMicrosoftLoginRequiresExplicitAdminApproval(bool approved, HttpStatusCode expected)
    {
        await using var host = await AuthenticationHost.Create(adminSubjects: approved ? ["owner-subject"] : []);
        var cookie = await host.Login();
        using var session = await host.Send(HttpMethod.Get, "/api/auth/session", cookie);
        var json = await ReadJson(session);
        Assert.True(json.GetProperty("isAuthenticated").GetBoolean());
        Assert.Equal(approved, json.GetProperty("isAdmin").GetBoolean());
        Assert.Equal("owner-subject", json.GetProperty("subject").GetString());
        Assert.Equal(AdministratorAccess.Issuer, json.GetProperty("issuer").GetString());
        Assert.Contains("no-store", session.Headers.CacheControl!.ToString());
        Assert.Equal(expected, (await host.Send(HttpMethod.Get, "/api/admin-probe", cookie)).StatusCode);
        Assert.NotNull(host.Provider.CodeVerifier);
        Assert.Equal(host.LoginCodeChallenge, Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(host.Provider.CodeVerifier!))));
    }

    [Theory]
    [InlineData("issuer")]
    [InlineData("audience")]
    [InlineData("signature")]
    [InlineData("expired")]
    [InlineData("nonce")]
    [InlineData("tenant")]
    public async Task InvalidProviderTokensCannotCreateSessions(string failure)
    {
        await using var host = await AuthenticationHost.Create(adminSubjects: ["owner-subject"]);
        host.Provider.Failure = failure;
        using var response = await host.CompleteLogin();
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.DoesNotContain(response.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies : [],
            cookie => cookie.StartsWith(host.SessionCookieName + "=", StringComparison.Ordinal));
        Assert.DoesNotContain("test-client-secret", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CallbackWithoutCorrelationIsRejected()
    {
        await using var host = await AuthenticationHost.Create();
        using var response = await host.Client.GetAsync("/api/signin-oidc?code=anything&state=anything");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("ClientId", "invalid")]
    [InlineData("ClientSecret", "")]
    [InlineData("PublicOrigin", "http://staging.example")]
    [InlineData("PublicOrigin", "https://staging.example/unexpected-path")]
    [InlineData("DataProtectionKeysPath", "relative-keys")]
    public async Task EnabledAuthenticationRejectsIncompleteConfigurationAtStartup(string key, string value)
    {
        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => AuthenticationHost.Create(
            configure: configuration => configuration[$"AdminAuthentication:{key}"] = value));
        Assert.Contains($"AdminAuthentication:{key}", exception.Message);
        Assert.DoesNotContain("test-client-secret", exception.Message);
    }

    [Fact]
    public async Task UnsafeRequestsAndLogoutRequireSessionBoundCsrfToken()
    {
        await using var host = await AuthenticationHost.Create(adminSubjects: ["owner-subject"]);
        var cookie = await host.Login();
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Send(HttpMethod.Post, "/api/admin-probe", cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Send(HttpMethod.Post, "/api/auth/logout", cookie)).StatusCode);
        using var csrfResponse = await host.Send(HttpMethod.Get, "/api/auth/csrf", cookie);
        var csrf = await ReadJson(csrfResponse);
        var csrfCookie = AuthenticationHost.CookieHeader(csrfResponse);
        var token = csrf.GetProperty("requestToken").GetString()!;
        Assert.Equal(ApiAuthentication.CsrfHeader, csrf.GetProperty("headerName").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Send(HttpMethod.Post, "/api/admin-probe", cookie + "; " + csrfCookie, "wrong")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Send(HttpMethod.Post, "/api/admin-probe", cookie + "; " + csrfCookie, token)).StatusCode);

        using var form = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                [csrf.GetProperty("formFieldName").GetString()!] = token
            })
        };
        form.Headers.Add("Cookie", cookie + "; " + csrfCookie);
        using var formLogout = await host.Client.SendAsync(form);
        Assert.Equal(HttpStatusCode.Redirect, formLogout.StatusCode);

        using var logout = await host.Send(HttpMethod.Post, "/api/auth/logout", cookie + "; " + csrfCookie, token);
        Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
        Assert.Contains(logout.Headers.GetValues("Set-Cookie"), value => value.StartsWith(host.SessionCookieName + "=;", StringComparison.Ordinal));
        var query = QueryHelpers.ParseQuery(logout.Headers.Location!.Query);
        Assert.Equal("https://staging.example/api/signout-callback-oidc", query["post_logout_redirect_uri"].ToString());
    }

    [Fact]
    public async Task CookiesSurviveRestartButCannotCrossEnvironmentsOrChangedApproval()
    {
        var directory = Directory.CreateTempSubdirectory("candleforge-auth-shared-");
        try
        {
            string cookie;
            await using (var first = await AuthenticationHost.Create(adminSubjects: ["owner-subject"], keyDirectory: directory.FullName))
                cookie = await first.Login();

            await using (var restarted = await AuthenticationHost.Create(adminSubjects: ["owner-subject"], keyDirectory: directory.FullName))
                Assert.Equal(HttpStatusCode.OK, (await restarted.Send(HttpMethod.Get, "/api/admin-probe", cookie)).StatusCode);

            await using (var revoked = await AuthenticationHost.Create(keyDirectory: directory.FullName))
                Assert.Equal(HttpStatusCode.Forbidden, (await revoked.Send(HttpMethod.Get, "/api/admin-probe", cookie)).StatusCode);

            await using (var production = await AuthenticationHost.Create(adminSubjects: ["owner-subject"], keyDirectory: directory.FullName, environment: "Production"))
            {
                // Even if copied under the production cookie name, the ticket has a different protection purpose.
                var renamed = cookie.Replace(".Staging.", ".Production.", StringComparison.Ordinal);
                Assert.Equal(HttpStatusCode.Unauthorized, (await production.Send(HttpMethod.Get, "/api/admin-probe", renamed)).StatusCode);
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task CsrfTokenCannotBeReusedWithAnotherUserSession()
    {
        await using var host = await AuthenticationHost.Create(adminSubjects: ["owner-subject", "second-subject"]);
        var firstCookie = await host.Login();
        using var csrfResponse = await host.Send(HttpMethod.Get, "/api/auth/csrf", firstCookie);
        var csrf = await ReadJson(csrfResponse);
        var antiforgeryCookie = AuthenticationHost.CookieHeader(csrfResponse);
        host.Provider.Subject = "second-subject";
        var secondCookie = await host.Login();
        using var response = await host.Send(HttpMethod.Post, "/api/admin-probe", secondCookie + "; " + antiforgeryCookie,
            csrf.GetProperty("requestToken").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ExpiredOrTamperedSessionCookiesAreRejected()
    {
        await using var host = await AuthenticationHost.Create(adminSubjects: ["owner-subject"]);
        var cookie = await host.Login();
        var expiredCookie = host.ExpireCookie(cookie);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Send(HttpMethod.Get, "/api/admin-probe", expiredCookie)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Send(HttpMethod.Get, "/api/admin-probe", cookie + "invalid")).StatusCode);
    }

    [Fact]
    public async Task TrustedLoopbackProxyCanSupplyHttpsButRemoteClientCannot()
    {
        await using var host = await AuthenticationHost.Create();
        host.Client.BaseAddress = new Uri("http://staging.example");
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.GetAsync("/api/auth/login")).StatusCode);
        var trusted = await host.SendForwardedLogin(IPAddress.Loopback);
        Assert.Equal(StatusCodes.Status302Found, trusted.Response.StatusCode);
        Assert.Equal("https://staging.example/api/signin-oidc", QueryHelpers.ParseQuery(new Uri(trusted.Response.Headers.Location.ToString()).Query)["redirect_uri"].ToString());
        var untrusted = await host.SendForwardedLogin(IPAddress.Parse("192.0.2.10"));
        Assert.Equal(StatusCodes.Status400BadRequest, untrusted.Response.StatusCode);
    }

    private static async Task<JsonElement> ReadJson(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    private sealed class AuthenticationHost : IAsyncDisposable
    {
        private readonly WebApplication app;
        private readonly DirectoryInfo? ownedDirectory;
        public HttpClient Client { get; }
        public FakeMicrosoft Provider { get; }
        public string SessionCookieName { get; }
        public string? LoginCodeChallenge { get; private set; }

        private AuthenticationHost(WebApplication app, DirectoryInfo? ownedDirectory, FakeMicrosoft provider, string environment)
        {
            this.app = app;
            this.ownedDirectory = ownedDirectory;
            Provider = provider;
            Client = app.GetTestClient();
            Client.BaseAddress = new Uri("https://staging.example");
            SessionCookieName = $"__Host-CandleForge.{environment}.Session";
        }

        public static async Task<AuthenticationHost> Create(bool enabled = true, string[]? adminSubjects = null,
            string? keyDirectory = null, string environment = "Staging", Action<Dictionary<string, string?>>? configure = null)
        {
            var owned = keyDirectory is null ? Directory.CreateTempSubdirectory("candleforge-auth-") : null;
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
            builder.WebHost.UseTestServer();
            var settings = new Dictionary<string, string?>
            {
                ["AdminAuthentication:Enabled"] = enabled.ToString(),
                ["AdminAuthentication:ClientId"] = FakeMicrosoft.ClientId,
                ["AdminAuthentication:ClientSecret"] = "test-client-secret",
                ["AdminAuthentication:PublicOrigin"] = "https://staging.example",
                ["AdminAuthentication:DataProtectionKeysPath"] = keyDirectory ?? owned!.FullName
            };
            for (var index = 0; index < (adminSubjects?.Length ?? 0); index++)
                settings[$"AdminAuthentication:AdminSubjects:{index}"] = adminSubjects![index];
            configure?.Invoke(settings);
            builder.Configuration.AddInMemoryCollection(settings);
            builder.Services.AddApiContracts();
            builder.Services.AddAdminAuthentication(builder.Configuration, builder.Environment);
            var provider = new FakeMicrosoft();
            builder.Services.PostConfigure<OpenIdConnectOptions>(ApiAuthentication.MicrosoftScheme, options =>
            {
                options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(provider.Configuration);
                options.Backchannel = new HttpClient(provider);
            });
            var app = builder.Build();
            app.UseAdminAuthentication();
            app.MapAuthenticationEndpoints();
            app.MapGet("/api/admin-probe", () => TypedResults.Ok("admin"));
            app.MapPost("/api/admin-probe", () => TypedResults.Ok("changed"));
            app.MapGet("/api/health", () => TypedResults.Ok("healthy")).AllowAnonymous();
            app.MapOpenApi("/api/openapi/{documentName}.json").AllowAnonymous();
            try { await app.StartAsync(); }
            catch
            {
                await app.DisposeAsync();
                provider.Dispose();
                owned?.Delete(recursive: true);
                throw;
            }
            return new AuthenticationHost(app, owned, provider, environment);
        }

        public async Task<HttpResponseMessage> CompleteLogin()
        {
            using var login = await Client.GetAsync("/api/auth/login");
            var query = QueryHelpers.ParseQuery(login.Headers.Location!.Query);
            Provider.Nonce = query["nonce"].ToString();
            LoginCodeChallenge = query["code_challenge"].ToString();
            var state = query["state"].ToString();
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/signin-oidc")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["code"] = "test-code", ["state"] = state })
            };
            request.Headers.Add("Cookie", CookieHeader(login));
            return await Client.SendAsync(request);
        }

        public async Task<string> Login()
        {
            using var response = await CompleteLogin();
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal("https://staging.example/", response.Headers.Location!.ToString());
            var session = response.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith(SessionCookieName + "=", StringComparison.Ordinal));
            Assert.Contains("httponly", session, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("secure", session, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("samesite=lax", session, StringComparison.OrdinalIgnoreCase);
            // The session contains claims, never downstream access/refresh/ID tokens.
            var options = app.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(ApiAuthentication.CookieScheme);
            var ticket = options.TicketDataFormat.Unprotect(session.Split(';')[0][(SessionCookieName.Length + 1)..]);
            Assert.NotNull(ticket);
            Assert.True(ticket.Properties.ExpiresUtc > DateTimeOffset.UtcNow, $"Session expired at {ticket.Properties.ExpiresUtc:O}");
            Assert.NotNull(AdministratorAccess.Subject(ticket.Principal));
            Assert.Empty(ticket.Properties.GetTokens());
            return session.Split(';')[0];
        }

        public Task<HttpResponseMessage> Send(HttpMethod method, string path, string cookie, string? csrf = null)
        {
            var request = new HttpRequestMessage(method, path);
            request.Headers.Add("Cookie", cookie);
            if (csrf is not null) request.Headers.Add(ApiAuthentication.CsrfHeader, csrf);
            return Client.SendAsync(request);
        }

        public string ExpireCookie(string cookie)
        {
            var options = app.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(ApiAuthentication.CookieScheme);
            var ticket = options.TicketDataFormat.Unprotect(cookie[(SessionCookieName.Length + 1)..])!;
            ticket.Properties.ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(-1);
            return SessionCookieName + "=" + options.TicketDataFormat.Protect(ticket);
        }

        public Task<HttpContext> SendForwardedLogin(IPAddress remote) => app.GetTestServer().SendAsync(context =>
        {
            context.Connection.RemoteIpAddress = remote;
            context.Request.Scheme = "http";
            context.Request.Host = new HostString("staging.example");
            context.Request.Path = "/api/auth/login";
            context.Request.Headers["X-Forwarded-Proto"] = "https";
            context.Request.Headers["X-Forwarded-For"] = "198.51.100.10";
        });

        public static string CookieHeader(HttpResponseMessage response) => string.Join("; ", response.Headers.GetValues("Set-Cookie").Select(cookie => cookie.Split(';')[0]));

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.DisposeAsync();
            Provider.Dispose();
            ownedDirectory?.Delete(recursive: true);
        }
    }

    private sealed class FakeMicrosoft : HttpMessageHandler
    {
        public const string ClientId = "a2222222-2222-4222-8222-222222222222";
        private readonly RSA signingRsa = RSA.Create(2048);
        private readonly RSA otherRsa = RSA.Create(2048);
        public OpenIdConnectConfiguration Configuration { get; }
        public string Nonce { get; set; } = "";
        public string Subject { get; set; } = "owner-subject";
        public string? CodeVerifier { get; private set; }
        public string? Failure { get; set; }

        public FakeMicrosoft()
        {
            Configuration = new OpenIdConnectConfiguration
            {
                Issuer = AdministratorAccess.Issuer,
                AuthorizationEndpoint = "https://login.microsoftonline.com/consumers/oauth2/v2.0/authorize",
                TokenEndpoint = "https://provider.example/token",
                EndSessionEndpoint = "https://provider.example/logout"
            };
            Configuration.SigningKeys.Add(new RsaSecurityKey(signingRsa) { KeyId = "test-signing-key" });
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(Configuration.TokenEndpoint, request.RequestUri!.ToString());
            var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken));
            Assert.Equal("authorization_code", form["grant_type"].ToString());
            Assert.Equal("test-code", form["code"].ToString());
            CodeVerifier = form["code_verifier"].ToString();
            var key = new RsaSecurityKey(Failure == "signature" ? otherRsa : signingRsa) { KeyId = "test-signing-key" };
            var now = DateTime.UtcNow;
            var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = Failure == "issuer" ? "https://wrong.example" : AdministratorAccess.Issuer,
                Audience = Failure == "audience" ? "wrong-client" : ClientId,
                Subject = new ClaimsIdentity([
                    new Claim("sub", Subject),
                    new Claim("name", "Test Owner"),
                    new Claim("tid", Failure == "tenant" ? "wrong-tenant" : AdministratorAccess.ConsumerTenant),
                    new Claim("nonce", Failure == "nonce" ? "wrong-nonce" : Nonce)]),
                IssuedAt = now.AddHours(-2),
                NotBefore = now.AddHours(-2),
                Expires = Failure == "expired" ? now.AddHours(-1) : now.AddMinutes(10),
                SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256)
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { access_token = "unused-test-access-token", token_type = "Bearer", expires_in = 600, id_token = token }), Encoding.UTF8, "application/json")
            };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { signingRsa.Dispose(); otherRsa.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
