extern alias ProtectedApi;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using SecureTenant.Core.Entities;
using SecureTenant.Infrastructure.Data;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace SecureTenant.Tests;

/// <summary>
/// Runs the authorization server and the sample API in memory and calls them over HTTP.
/// </summary>
public sealed class AuthServerTests(AuthServerTests.AuthServer server) : IClassFixture<AuthServerTests.AuthServer>
{
    private const string Secret = "test-secret";

    [Theory]
    [InlineData("/connect/userinfo")]
    [InlineData("/admin/tenants")]
    public async Task UnknownTenant_IsRejected(string path)
    {
        var response = await SendAsync(HttpMethod.Get, path, tenant: "unknown");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("unauthorized_tenant", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task InactiveTenant_IsRejected()
    {
        var response = await RequestTokenAsync("client-a", tenant: "TenantInactive");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/.well-known/openid-configuration")]
    public async Task BypassPaths_DoNotNeedAKnownTenant(string path)
    {
        var response = await SendAsync(HttpMethod.Get, path, tenant: "unknown");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("TenantA")]
    public async Task ClientToken_CarriesTheTenantOfTheClient(string? tenantHeader)
    {
        var token = await ReadTokenAsync(await RequestTokenAsync("client-a", tenantHeader));

        var payload = JsonDocument.Parse(WebEncoders.Base64UrlDecode(token.Split('.')[1]));
        Assert.Equal("TenantA", payload.RootElement.GetProperty("tenant_id").GetString());
    }

    [Theory]
    [InlineData("client-a")]
    [InlineData("client-without-tenant")]
    public async Task Client_CannotGetATokenForAnotherTenant(string clientId)
    {
        var response = await RequestTokenAsync(clientId, tenant: "TenantB");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(Errors.UnauthorizedClient, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ProtectedApi_AcceptsOnlyTokensFromTheAuthServer()
    {
        await using var api = new WebApplicationFactory<ProtectedApi::Program>().WithWebHostBuilder(host => host
            .UseEnvironment("Testing")
            .ConfigureTestServices(services => services.Configure<JwtBearerOptions>(
                JwtBearerDefaults.AuthenticationScheme, options =>
                {
                    options.Authority = "https://localhost/";
                    options.BackchannelHttpHandler = server.Server.CreateHandler();
                })));
        var client = api.CreateClient(new() { BaseAddress = new Uri("https://api.test") });

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/weatherforecast")).StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", await ReadTokenAsync(await RequestTokenAsync("client-a", scope: "")));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/weatherforecast")).StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", await ReadTokenAsync(await RequestTokenAsync("client-a")));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/weatherforecast")).StatusCode);
    }

    [Fact]
    public void Production_WithoutCertificates_DoesNotStart()
    {
        using var production = new WebApplicationFactory<Program>().WithWebHostBuilder(host => host
            .UseEnvironment("Production")
            .UseSetting("ConnectionStrings:DefaultConnection", server.ConnectionString));

        var error = Assert.Throws<InvalidOperationException>(() => production.CreateClient());
        Assert.Contains("CertificateThumbprint", error.Message);
    }

    private Task<HttpResponseMessage> RequestTokenAsync(string clientId, string? tenant = null, string scope = "api") =>
        SendAsync(HttpMethod.Post, "/connect/token", tenant, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = GrantTypes.ClientCredentials,
            ["client_id"] = clientId,
            ["client_secret"] = Secret,
            ["scope"] = scope
        }));

    private Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string path, string? tenant = null, HttpContent? content = null)
    {
        var client = server.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        var request = new HttpRequestMessage(method, path) { Content = content };
        if (tenant is not null)
        {
            request.Headers.Add("X-Tenant-Id", tenant);
        }

        return client.SendAsync(request);
    }

    private static async Task<string> ReadTokenAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("access_token").GetString()!;
    }

    public sealed class AuthServer : WebApplicationFactory<Program>, IAsyncLifetime
    {
        private readonly string _database = Path.Combine(Path.GetTempPath(), $"secure-tenant-{Guid.NewGuid():N}.db");

        public string ConnectionString => $"Data Source={_database}";

        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder
            .UseEnvironment("Testing")
            .UseSetting("ConnectionStrings:DefaultConnection", ConnectionString);

        public async Task InitializeAsync()
        {
            await using var scope = Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Tenants.AddRange(
                new Tenant { Id = "TenantA", Name = "Tenant A", Domain = "a.example.com" },
                new Tenant { Id = "TenantB", Name = "Tenant B", Domain = "b.example.com" },
                new Tenant { Id = "TenantInactive", Name = "Inactive", Domain = "c.example.com", IsActive = false });
            await db.SaveChangesAsync();

            var clients = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
            await clients.CreateAsync(NewClient("client-a", "TenantA"));
            await clients.CreateAsync(NewClient("client-without-tenant", null));
        }

        async Task IAsyncLifetime.DisposeAsync()
        {
            await DisposeAsync();
            SqliteConnection.ClearAllPools();
            File.Delete(_database);
        }

        private static OpenIddictApplicationDescriptor NewClient(string clientId, string? tenantId)
        {
            var client = new OpenIddictApplicationDescriptor
            {
                ClientId = clientId,
                ClientSecret = Secret,
                Permissions =
                {
                    Permissions.Endpoints.Token,
                    Permissions.GrantTypes.ClientCredentials,
                    Permissions.Prefixes.Scope + "api"
                }
            };
            if (tenantId is not null)
            {
                client.Properties["tenant_id"] = JsonSerializer.SerializeToElement(tenantId);
            }

            return client;
        }
    }
}
