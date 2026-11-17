using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using SealForge.Domain.Entities;
using SealForge.Domain.ValueObjects;
using SealForge.Infrastructure.Persistence.Configurations;
using SealForge.Infrastructure.Security;

namespace SealForge.Infrastructure.Persistence;

/// <summary>
/// EF Core DbContext for SealForge V1.0.0.
/// Does not contain any property named "Pin" in the persisted model.
/// </summary>
public class SealForgeDbContext : DbContext
{
    public DbSet<SigningJob> SigningJobs => Set<SigningJob>();
    public DbSet<JobEvent> JobEvents => Set<JobEvent>();
    public DbSet<KeyAccessState> KeyAccessStates => Set<KeyAccessState>();
    public DbSet<AuthRealm> AuthRealms => Set<AuthRealm>();
    public DbSet<User> Users => Set<User>();
    public DbSet<UserIdentity> UserIdentities => Set<UserIdentity>();
    public DbSet<ApiClient> ApiClients => Set<ApiClient>();
    public DbSet<SigningAssignment> SigningAssignments => Set<SigningAssignment>();
    public DbSet<RegisteredToken> RegisteredTokens => Set<RegisteredToken>();
    public DbSet<TokenCertificate> TokenCertificates => Set<TokenCertificate>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<AccessEvent> AccessEvents => Set<AccessEvent>();
    public DbSet<MfaState> MfaStates => Set<MfaState>();
    public DbSet<RuntimeConfiguration> RuntimeConfigurations => Set<RuntimeConfiguration>();
    public DbSet<RecoveryCode> RecoveryCodes => Set<RecoveryCode>();
    public DbSet<PasswordResetCode> PasswordResetCodes => Set<PasswordResetCode>();

    public SealForgeDbContext(DbContextOptions<SealForgeDbContext> options) : base(options)
    {
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(EntityConfigurationsMarker).Assembly);

        // Apply protected-at-rest value converter for LdapBindSecret.
        // The application service provider carries ISecretProtector when the
        // context is activated through DI; direct construction without one falls
        // back to a no-op conversion (development mode).
        ISecretProtector? protector = null;
        try
        {
            var efServices = ((IInfrastructure<IServiceProvider>)this).Instance;
            var contextOptions = efServices.GetService(typeof(IDbContextOptions)) as IDbContextOptions;
            var applicationServices = contextOptions
                ?.FindExtension<CoreOptionsExtension>()?.ApplicationServiceProvider;
            protector = (applicationServices ?? efServices)
                .GetService(typeof(ISecretProtector)) as ISecretProtector;
        }
        catch
        {
            // Ignore resolution failures — will use default (no encryption)
        }

        if (protector != null)
        {
            var converter = SecretProtectorConverters.CreateProtectedStringConverter(protector);
            modelBuilder.Entity<AuthRealm>()
                .Property(e => e.LdapBindSecret)
                .HasConversion(converter);
        }
    }
}

/// <summary>
/// Marker class for assembly-scanning entity configurations.
/// </summary>
internal class EntityConfigurationsMarker { }
