namespace SealForge.Application.Interfaces;

/// <summary>
/// Produces a PostgreSQL logical backup without invoking a shell process.
/// Implementations must leave the destination stream open for the caller.
/// </summary>
public interface IPostgreSqlLogicalBackupWriter
{
    Task WriteAsync(Stream destination, CancellationToken cancellationToken = default);
}
