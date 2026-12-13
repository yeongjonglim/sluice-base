using Microsoft.EntityFrameworkCore;
using SluiceBase.Api.Auth;
using SluiceBase.Api.Data;
using SluiceBase.Core.Users;
using static SluiceBase.Api.Endpoints.CatalogEndpoints;

namespace SluiceBase.Api.Services;

internal interface ICatalogService
{
    Task<CatalogServersResponse> ListAccessibleAsync(User user, CancellationToken ct);
}

internal sealed class CatalogService(AppDbContext db, IAccessResolver resolver) : ICatalogService
{
    public async Task<CatalogServersResponse> ListAccessibleAsync(User user, CancellationToken ct)
    {
        // Only databases the user holds a per-database role on: server:manage administers the
        // server registry but grants no query or update access, so it doesn't widen the catalog.
        var permissionsByDatabase = await resolver.DatabasePermissionsAsync(user.Id, ct);
        var allowedIds = permissionsByDatabase.Keys.ToList();

        var databases = await db.Databases.AsNoTracking()
            .Where(d => d.DeletedAt == null && !d.IsDisabled && allowedIds.Contains(d.Id))
            .Include(d => d.Server)
            .ToListAsync(ct);

        var servers = databases
            .Where(d => d.Server != null && d.Server.DeletedAt == null && !d.Server.IsDisabled)
            .GroupBy(d => d.Server!)
            .OrderBy(g => g.Key.Name)
            .Select(g => new CatalogServerItem(g.Key.Id, g.Key.Name,
                [.. g.Select(d => new CatalogDatabaseItem(
                        d.Id,
                        d.DisplayName,
                        d.CanWrite,
                        [.. permissionsByDatabase[d.Id].Order(StringComparer.Ordinal)]))
                    .OrderBy(d => d.DisplayName)]))
            .ToList();

        return new CatalogServersResponse(servers);
    }
}
