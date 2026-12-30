using Microsoft.Extensions.Options;
using SecureTenant.Core.Interfaces;
using SecureTenant.Core.Options;

namespace SecureTenant.Auth.Middleware;

/// <summary>
/// Middleware that validates the tenant from the incoming request.
/// Bypass paths and header name are configured via <see cref="SecureTenantOptions"/>.
/// </summary>
public class TenantValidationMiddleware
{
    private readonly RequestDelegate _next;
    private readonly IList<string> _bypassPaths;

    public TenantValidationMiddleware(RequestDelegate next, IOptions<SecureTenantOptions> options)
    {
        _next = next;
        _bypassPaths = options.Value.TenantResolution.BypassPaths;
    }

    public async Task InvokeAsync(HttpContext context, ITenantService tenantService)
    {
        // Skip validation for configured bypass paths
        if (_bypassPaths.Any(bypassPath => Matches(context.Request.Path, bypassPath)))
        {
            await _next(context);
            return;
        }

        var tenantId = tenantService.GetCurrentTenantId();

        // If a tenant ID is provided, validate it
        if (!string.IsNullOrEmpty(tenantId))
        {
            var isValid = await tenantService.ValidateTenantAsync(tenantId);
            if (!isValid)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new
                {
                    error = "unauthorized_tenant",
                    error_description = "The tenant is not recognized or inactive."
                });
                return;
            }
        }

        await _next(context);
    }

    // "/" means the root page only. As a prefix it would match, and so bypass, every path.
    private static bool Matches(PathString path, string bypassPath) =>
        bypassPath == "/"
            ? path == "/"
            : path.StartsWithSegments(bypassPath.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Extension methods for registering <see cref="TenantValidationMiddleware"/>.
/// </summary>
public static class TenantValidationMiddlewareExtensions
{
    /// <summary>
    /// Adds the SecureTenant tenant-validation middleware to the request pipeline.
    /// Call this after <c>UseRouting()</c> and before <c>UseAuthentication()</c>.
    /// </summary>
    public static IApplicationBuilder UseTenantValidation(this IApplicationBuilder builder)
    {
        return builder.UseMiddleware<TenantValidationMiddleware>();
    }
}
