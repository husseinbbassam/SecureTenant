using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using SecureTenant.Auth.Middleware;
using SecureTenant.Core.Entities;
using SecureTenant.Core.Options;
using SecureTenant.Infrastructure.Data;
using SecureTenant.Infrastructure.Extensions;
using static OpenIddict.Abstractions.OpenIddictConstants;

var builder = WebApplication.CreateBuilder(args);

// Bind SecureTenant options from configuration (appsettings.json "SecureTenant" section)
builder.Services.Configure<SecureTenantOptions>(
    builder.Configuration.GetSection(SecureTenantOptions.SectionName));

// Read options early so they can be passed to OpenIddict configuration below
var secureTenantOptions = builder.Configuration
    .GetSection(SecureTenantOptions.SectionName)
    .Get<SecureTenantOptions>() ?? new SecureTenantOptions();

// Register SecureTenant infrastructure (tenant provider, tenant service, EF Core)
builder.Services.AddSecureTenantInfrastructure(options =>
{
    options.UseSqlite(builder.Configuration.GetConnectionString("DefaultConnection"));

    // Configure OpenIddict to use EF Core
    options.UseOpenIddict();
});

// Configure ASP.NET Core Identity
builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
{
    // Password settings
    options.Password.RequireDigit = true;
    options.Password.RequireLowercase = true;
    options.Password.RequireUppercase = true;
    options.Password.RequireNonAlphanumeric = true;
    options.Password.RequiredLength = 8;

    // Lockout settings
    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
    options.Lockout.MaxFailedAccessAttempts = 5;
    options.Lockout.AllowedForNewUsers = true;

    // User settings
    options.User.RequireUniqueEmail = true;
    options.SignIn.RequireConfirmedEmail = false;
})
.AddEntityFrameworkStores<ApplicationDbContext>()
.AddDefaultTokenProviders();

// Configure OpenIddict
builder.Services.AddOpenIddict()
    // Register the OpenIddict core components
    .AddCore(options =>
    {
        options.UseEntityFrameworkCore()
               .UseDbContext<ApplicationDbContext>();
    })

    // Register the OpenIddict server components
    .AddServer(options =>
    {
        // Enable the authorization, token, userinfo, and introspection endpoints
        options.SetAuthorizationEndpointUris("/connect/authorize")
               .SetTokenEndpointUris("/connect/token")
               .SetUserInfoEndpointUris("/connect/userinfo")
               .SetIntrospectionEndpointUris("/connect/introspect");

        // Enable the authorization code flow with PKCE
        options.AllowAuthorizationCodeFlow()
               .RequireProofKeyForCodeExchange();

        // Enable the client credentials flow
        options.AllowClientCredentialsFlow();

        // Enable the refresh token flow with sliding expiration
        options.AllowRefreshTokenFlow();

        // Configure token lifetimes from options
        options.SetRefreshTokenLifetime(secureTenantOptions.Tokens.RefreshTokenLifetime)
               .SetAccessTokenLifetime(secureTenantOptions.Tokens.AccessTokenLifetime);

        // Register claims
        options.RegisterClaims(Claims.Name, Claims.Email, Claims.Role, "tenant_id", "user_hierarchy", "membership_level");

        // Register scopes
        options.RegisterScopes(
            Scopes.OpenId,
            Scopes.Profile,
            Scopes.Email,
            Scopes.Roles,
            "api"
        );

        // Configure encryption and signing credentials
        if (builder.Environment.IsDevelopment())
        {
            options.AddDevelopmentEncryptionCertificate()
                   .AddDevelopmentSigningCertificate();
        }
        else if (builder.Environment.IsEnvironment("Testing"))
        {
            options.AddEphemeralEncryptionKey()
                   .AddEphemeralSigningKey();
        }
        else
        {
            options.AddEncryptionCertificate(GetRequiredSetting("SecureTenant:EncryptionCertificateThumbprint"))
                   .AddSigningCertificate(GetRequiredSetting("SecureTenant:SigningCertificateThumbprint"));
        }

        // APIs validate access tokens with the public signing key, so the tokens are signed but not encrypted
        options.DisableAccessTokenEncryption();

        // Register the ASP.NET Core host and configure the ASP.NET Core-specific options
        var aspNetCore = options.UseAspNetCore()
               .EnableAuthorizationEndpointPassthrough()
               .EnableTokenEndpointPassthrough()
               .EnableUserInfoEndpointPassthrough()
               .EnableStatusCodePagesIntegration();

        if (builder.Environment.IsDevelopment())
        {
            aspNetCore.DisableTransportSecurityRequirement(); // Allow plain HTTP
        }
    })

    // Register the OpenIddict validation components
    .AddValidation(options =>
    {
        options.UseLocalServer();
        options.UseAspNetCore();
    });

// Add authentication
builder.Services.AddAuthentication();

// Add authorization
builder.Services.AddAuthorization();

// Add Razor Pages for UI
builder.Services.AddRazorPages();

// Add controllers
builder.Services.AddControllers();

// Add CORS for development (configure more restrictively for production)
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        // TODO: In production, replace with specific allowed origins
        policy.AllowAnyOrigin()
              .AllowAnyMethod()
              .AllowAnyHeader();
    });
});

var app = builder.Build();

// Configure the HTTP request pipeline
if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
}

app.UseHttpsRedirection();
app.UseStaticFiles();

app.UseRouting();
app.UseCors();

// Add tenant validation middleware
app.UseTenantValidation();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapRazorPages();

app.MapGet("/", () => "SecureTenant Authorization Server is running!");

// Seed database and test data
using (var scope = app.Services.CreateScope())
{
    var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    await context.Database.EnsureCreatedAsync();
}

app.Run();

string GetRequiredSetting(string key) => builder.Configuration[key]
    ?? throw new InvalidOperationException($"Set '{key}' to run outside the Development environment.");

// Make Program class accessible for testing
public partial class Program { }
