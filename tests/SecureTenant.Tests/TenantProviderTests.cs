using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using SecureTenant.Core.Options;
using SecureTenant.Infrastructure.Providers;

namespace SecureTenant.Tests;

public class TenantProviderTests
{
    [Theory]
    [InlineData("tenant1.example.com", "tenant1")]
    [InlineData("example.com", null)]
    [InlineData("localhost", null)]
    [InlineData("127.0.0.1", null)]
    public void Tenant_IsResolvedFromTheSubdomain(string host, string? expected)
    {
        var context = new DefaultHttpContext();
        context.Request.Host = new HostString(host);

        var provider = new TenantProvider(
            new HttpContextAccessor { HttpContext = context }, Options.Create(new SecureTenantOptions()));

        Assert.Equal(expected, provider.GetCurrentTenantId());
    }
}
