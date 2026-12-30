using Microsoft.EntityFrameworkCore;
using SecureTenant.Core.Interfaces;
using SecureTenant.Infrastructure.Data;

namespace SecureTenant.Infrastructure.Services;

/// <summary>
/// Service for managing tenant context and validation with database access.
/// </summary>
public class TenantService : ITenantService
{
    private readonly ITenantProvider _tenantProvider;
    private readonly ApplicationDbContext _dbContext;

    public TenantService(ITenantProvider tenantProvider, ApplicationDbContext dbContext)
    {
        _tenantProvider = tenantProvider;
        _dbContext = dbContext;
    }

    // Validation has to look at the same tenant that the query filters use.
    public string? GetCurrentTenantId() => _tenantProvider.GetCurrentTenantId();

    public async Task<bool> ValidateTenantAsync(string tenantId)
    {
        if (string.IsNullOrEmpty(tenantId))
            return false;

        // Check if tenant exists and is active in the database
        // We need to query without tenant filter, so use IgnoreQueryFilters
        var tenant = await _dbContext.Tenants
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(t => t.Id == tenantId && t.IsActive);

        return tenant != null;
    }
}
