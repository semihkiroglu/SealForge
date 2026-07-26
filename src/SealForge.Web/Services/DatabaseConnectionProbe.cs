using Microsoft.EntityFrameworkCore;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Web.Services;

/// <summary>
/// Provides a cancellable PostgreSQL availability probe for the restore flow.
/// </summary>
public interface IDatabaseConnectionProbe
{
    Task<bool> CanConnectAsync(SealForgeDbContext db, CancellationToken cancellationToken);
}

/// <summary>
/// Uses the configured Entity Framework Core provider and connection string to
/// check whether the database can be reached.
/// </summary>
public sealed class EfCoreDatabaseConnectionProbe : IDatabaseConnectionProbe
{
    public Task<bool> CanConnectAsync(SealForgeDbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Database.CanConnectAsync(cancellationToken);
    }
}
