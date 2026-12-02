using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Tokens;

namespace PoRedoMedia.Api.Features.Auth;

public static partial class AuthServiceExtensions
{
    [GeneratedRegex(@"^https://login\.microsoftonline\.com/[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}/v2\.0$", RegexOptions.IgnoreCase)]
    private static partial Regex EntraIssuerPattern();
    /// <summary>The sign-in cookie's name, unique to this app so other localhost apps cannot overwrite it.</summary>
    public const string AuthCookieName = ".PoRedoMedia.Auth";

    /// <summary>
    /// Registers authentication and deny-by-default authorization. Three modes, chosen at startup:
    /// header-driven fake auth (tests, never Production), cookie only when no Entra client id is
    /// configured, and Microsoft Entra OIDC behind the cookie otherwise.
    /// </summary>
    public static IServiceCollection AddPoRedoMediaAuth(
        this IServiceCollection services, IConfiguration configuration, IWebHostEnvironment environment)
    {
        // Fail closed: an endpoint is authenticated unless it says .AllowAnonymous().
        services.AddAuthorization(options => options.FallbackPolicy =
            new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
        services.AddCascadingAuthenticationState();

        if (configuration.GetValue<bool>(ConfigKeys.AuthEnableFakeAuth) && environment.IsDevOrTest())
        {
            services.AddAuthentication(FakeAuthHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, FakeAuthHandler>(FakeAuthHandler.SchemeName, _ => { });
            return services;
        }

        var clientId = configuration[ConfigKeys.AzureAdClientId];
        var hasOidc = !string.IsNullOrWhiteSpace(clientId);

        // Production must never silently degrade to cookie-only: that drops the identity provider.
        if (!hasOidc && environment.IsProduction())
        {
            throw new InvalidOperationException(
                $"{ConfigKeys.AzureAdClientId} is required in Production. It resolves from the " +
                "PoRedoMedia--AzureAd--ClientId Key Vault secret.");
        }

        // The cookie is the default challenge too, so a signed-out page hit lands on /login rather
        // than jumping straight to Microsoft. /challenge-microsoft invokes OIDC explicitly.
        const string selectorScheme = "PoRedoMedia.Auth";
        var auth = services.AddAuthentication(options =>
            {
                options.DefaultScheme = selectorScheme;
                options.DefaultChallengeScheme = CookieAuthenticationDefaults.AuthenticationScheme;
            })
            .AddPolicyScheme(selectorScheme, "Cookie or Bearer", options =>
            {
                options.ForwardDefaultSelector = ctx =>
                    hasOidc
                    && (ctx.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                        || (ctx.Request.Path.StartsWithSegments("/hubs", StringComparison.OrdinalIgnoreCase)
                            && !string.IsNullOrEmpty(ctx.Request.Query["access_token"])))
                        ? JwtBearerDefaults.AuthenticationScheme
                        : CookieAuthenticationDefaults.AuthenticationScheme;
            })
            .AddCookie(options =>
            {
                options.LoginPath = "/login";
                options.AccessDeniedPath = "/login";
                // Own name, not the default ".AspNetCore.Cookies": browsers share cookies across
                // ports, so every other ASP.NET app on localhost overwrote this one and signed the
                // user out mid-session (sent back to /login on "Make movie").
                options.Cookie.Name = AuthCookieName;
                options.Cookie.HttpOnly = true;
                // Lax, not Strict: Microsoft sends the browser back from its own site, and a Strict
                // cookie set on that return is withheld from the redirect into the app, so the
                // user arrived signed out. Writes are still protected by the antiforgery token.
                options.Cookie.SameSite = SameSiteMode.Lax;
                // Dev and Test run over plain HTTP, where a Secure cookie is silently discarded.
                options.Cookie.SecurePolicy = environment.IsDevOrTest()
                    ? CookieSecurePolicy.SameAsRequest
                    : CookieSecurePolicy.Always;
                // API callers get a 401, not a redirect to a login page they cannot render.
                options.Events.OnRedirectToLogin = ctx =>
                {
                    if (ctx.Request.Path.StartsWithSegments("/api") || ctx.Request.Path.StartsWithSegments("/hubs"))
                        ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    else
                        ctx.Response.Redirect(ctx.RedirectUri);
                    return Task.CompletedTask;
                };
            });

        if (!hasOidc)
            return services;

        var tenantId = configuration[ConfigKeys.AzureAdTenantId] ?? "common";
        var allowedEmails = AllowedEmails(configuration);
        // Fail closed in Production unless an allow-list is set or open sign-in is explicitly opted into.
        if (environment.IsProduction()
            && allowedEmails.Length == 0
            && !configuration.GetValue<bool>("Auth:AllowAnyMicrosoftAccount"))
        {
            throw new InvalidOperationException(
                $"{ConfigKeys.AuthAllowedEmails} is required in Production (or set Auth:AllowAnyMicrosoftAccount=true to allow any Microsoft account).");
        }
        var allowedTenants = configuration[ConfigKeys.AzureAdAllowedTenantIds]?
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        auth.AddOpenIdConnect(options =>
        {
            options.Authority = $"https://login.microsoftonline.com/{tenantId}/v2.0";
            options.ClientId = clientId;
            options.ClientSecret = configuration[ConfigKeys.AzureAdClientSecret];
            options.ResponseType = "code";
            // The browser never holds a token; only the claims-only cookie leaves the server.
            options.SaveTokens = false;
            options.CallbackPath = configuration[ConfigKeys.AzureAdCallbackPath] ?? "/signin-oidc";
            options.SignedOutCallbackPath = configuration[ConfigKeys.AzureAdSignedOutCallbackPath] ?? "/signout-oidc";
            options.Scope.Add("openid");
            options.Scope.Add("profile");
            options.Scope.Add("email");
            options.GetClaimsFromUserInfoEndpoint = true;
            options.TokenValidationParameters.NameClaimType = "name";

            // Without a list, any Microsoft account can sign in and spend the daily AI allowance.
            options.Events.OnTicketReceived = context =>
            {
                if (!IsAllowed(allowedEmails, context.Principal))
                    context.Fail("This account is not on the allowed list.");
                return Task.CompletedTask;
            };
            // A refused or abandoned sign-in lands on the login page with a reason, not an error page.
            options.Events.OnRemoteFailure = context =>
            {
                context.Response.Redirect("/login?denied=true");
                context.HandleResponse();
                return Task.CompletedTask;
            };

            ConfigureEntraIssuerValidation(options.TokenValidationParameters, allowedTenants);
        });

        auth.AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, options =>
        {
            options.Authority = $"https://login.microsoftonline.com/{tenantId}/v2.0";
            options.TokenValidationParameters = new TokenValidationParameters
            {
                NameClaimType = "name",
                ValidateAudience = true,
                ValidAudiences = [clientId!, $"api://{clientId}"],
                ValidateIssuer = true,
            };
            ConfigureEntraIssuerValidation(options.TokenValidationParameters, allowedTenants);
            options.Events = new JwtBearerEvents
            {
                OnMessageReceived = ctx =>
                {
                    var token = ctx.Request.Query["access_token"];
                    if (!string.IsNullOrEmpty(token) && ctx.HttpContext.Request.Path.StartsWithSegments("/hubs", StringComparison.OrdinalIgnoreCase))
                        ctx.Token = token;
                    return Task.CompletedTask;
                },
                OnTokenValidated = ctx =>
                {
                    if (!IsAllowed(allowedEmails, ctx.Principal))
                        ctx.Fail("This account is not on the allowed list.");
                    return Task.CompletedTask;
                }
            };
        });

        return services;
    }

    internal static string[] AllowedEmails(IConfiguration configuration) =>
        configuration[ConfigKeys.AuthAllowedEmails]?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

    /// <summary>True when no list is configured, or one of the account's addresses is on it.</summary>
    internal static bool IsAllowed(IReadOnlyCollection<string> allowedEmails, ClaimsPrincipal? user) =>
        allowedEmails.Count == 0
        || (user?.Claims ?? [])
            .Where(c => c.Type is ClaimTypes.Email or "email" or "preferred_username")
            .Any(c => allowedEmails.Contains(c.Value, StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// Restricts to listed tenants when configured; otherwise accepts only well-formed Entra v2
    /// issuers carrying a GUID tenant segment. Shared by both OIDC and JWT Bearer validation.
    /// </summary>
    internal static void ConfigureEntraIssuerValidation(TokenValidationParameters parameters, string[]? allowedTenants)
    {
        if (allowedTenants?.Length > 0)
        {
            parameters.ValidIssuers = [.. allowedTenants.Select(t => $"https://login.microsoftonline.com/{t}/v2.0")];
            parameters.IssuerValidator = null;
        }
        else
        {
            parameters.ValidIssuers = null;
            parameters.IssuerValidator = (issuer, _, _) => ValidateEntraIssuer(issuer);
        }
    }

    internal static string ValidateEntraIssuer(string? issuer) =>
        issuer is not null && EntraIssuerPattern().IsMatch(issuer)
            ? issuer
            : throw new SecurityTokenInvalidIssuerException($"Untrusted issuer: {issuer}");
}
