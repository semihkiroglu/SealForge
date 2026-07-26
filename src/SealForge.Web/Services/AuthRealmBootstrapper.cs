using Microsoft.EntityFrameworkCore;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Web.Services;

/// <summary>
/// Ensures the V1 built-in local realm exists and remains available.
/// This is a startup invariant, not a selectable global authentication mode.
/// </summary>
public static class AuthRealmBootstrapper
{
    public static async Task<AuthRealm> EnsureLocalRealmAsync(
        SealForgeDbContext db,
        CancellationToken cancellationToken = default)
    {
        // Realm names are identifiers but legacy data may contain a different
        // casing. Resolve the reserved name case-insensitively so startup does
        // not create a second local realm or leave the existing one unusable.
        var localRealm = await db.AuthRealms
            .FirstOrDefaultAsync(
                r => r.Name.ToLower() == AuthRealm.LocalRealmName,
                cancellationToken);

        if (localRealm == null)
        {
            localRealm = new AuthRealm(
                AuthRealm.LocalRealmName,
                "Local",
                isBuiltIn: true);
            db.AuthRealms.Add(localRealm);
            await db.SaveChangesAsync(cancellationToken);
            return localRealm;
        }

        if (!localRealm.IsBuiltIn)
        {
            throw new InvalidOperationException(
                "The reserved 'local' authentication realm must be built-in.");
        }

        localRealm.EnsureBuiltInAvailable();
        await db.SaveChangesAsync(cancellationToken);
        return localRealm;
    }
}
