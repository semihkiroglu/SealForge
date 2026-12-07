using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace SealForge.Tests;

/// <summary>
/// Upgrade coverage for REALMS001: legacy technical names and visibility flags
/// become one explicit provider type and one visible Name without changing IDs
/// or identity links.
/// </summary>
public sealed class RealmMigrationPostgreSqlTests : IAsyncLifetime
{
    private const string PreviousMigration = "20261118120000_USER001_AddUserSoftDelete";

    private readonly PostgreSqlContainer _container = PostgreSqlFixture.CreateContainer();
    private string _connectionString = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        _connectionString = _container.GetConnectionString();
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    [Fact]
    public async Task Upgrade_PreservesIdsLabelsLdapDataAndIdentityLinks()
    {
        var options = PostgreSqlFixture.CreateOptions(_connectionString);
        var localId = Guid.NewGuid();
        var ldapId = Guid.NewGuid();
        var hiddenId = Guid.NewGuid();
        var disabledId = Guid.NewGuid();
        var identityId = Guid.NewGuid();
        const string ldapFilter = "(uid={0})";

        await using (var db = new SealForgeDbContext(options))
            await db.GetService<IMigrator>().MigrateAsync(PreviousMigration);

        await using (var db = new SealForgeDbContext(options))
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO auth_realms
                    ("Id", "Name", "DisplayName", "IsBuiltIn", "Enabled", "ShowOnLogin", "CreatedAt",
                     "LdapServer", "LdapPort", "LdapBaseDn", "LdapBindDn", "LdapBindSecret", "LdapFilter")
                VALUES
                    ({localId}, 'local', 'On-box sign-in', TRUE, FALSE, FALSE, now(), NULL, NULL, NULL, NULL, NULL, NULL),
                    ({ldapId}, 'corp-eu', 'Corporate EU', FALSE, TRUE, TRUE, now(),
                     'ldap.example.test', 636, 'dc=example,dc=test', 'cn=svc,dc=example,dc=test',
                     'fixture-envelope', {ldapFilter}),
                    ({hiddenId}, 'corp-hidden', 'Hidden LDAP', FALSE, TRUE, FALSE, now(), NULL, NULL, NULL, NULL, NULL, NULL),
                    ({disabledId}, 'corp-disabled', 'Disabled LDAP', FALSE, FALSE, TRUE, now(), NULL, NULL, NULL, NULL, NULL, NULL)
                """);

            var user = new User("Migration User");
            db.Users.Add(user);
            await db.SaveChangesAsync();

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO user_identities
                    ("Id", "AuthRealmId", "UserId", "Username", "Enabled", "CreatedAt", "DistinguishedName")
                VALUES
                    ({identityId}, {ldapId}, {user.Id}, 'migration-user', TRUE, now(),
                     'cn=Migration User,dc=example,dc=test')
                """);
        }

        await using (var db = new SealForgeDbContext(options))
            await db.Database.MigrateAsync();

        await using (var db = new SealForgeDbContext(options))
        {
            var realms = await db.AuthRealms.AsNoTracking().ToDictionaryAsync(realm => realm.Id);
            Assert.Equal(4, realms.Count);

            var local = realms[localId];
            Assert.Equal("On-box sign-in", local.Name);
            Assert.Equal(AuthRealmProviderType.Local, local.ProviderType);
            Assert.True(local.Enabled);

            var ldap = realms[ldapId];
            Assert.Equal("Corporate EU", ldap.Name);
            Assert.Equal(AuthRealmProviderType.Ldap, ldap.ProviderType);
            Assert.True(ldap.Enabled);
            Assert.Equal("ldap.example.test", ldap.LdapServer);
            Assert.Equal(636, ldap.LdapPort);
            Assert.Equal(LdapTransportMode.Ldaps, ldap.LdapTransportMode);
            Assert.Equal("dc=example,dc=test", ldap.LdapBaseDn);
            Assert.Equal("cn=svc,dc=example,dc=test", ldap.LdapBindIdentity);
            Assert.Equal("fixture-envelope", ldap.LdapBindSecret);
            Assert.Equal("(uid={0})", ldap.LdapFilter);
            Assert.Null(ldap.DeletedAt);

            Assert.False(realms[hiddenId].Enabled);
            Assert.False(realms[disabledId].Enabled);

            var identity = await db.UserIdentities.AsNoTracking().SingleAsync(item => item.Id == identityId);
            Assert.Equal(ldapId, identity.AuthRealmId);

            var legacyColumns = await db.Database.SqlQueryRaw<int>("""
                SELECT COUNT(*)::int AS "Value"
                FROM information_schema.columns
                WHERE table_name = 'auth_realms'
                  AND column_name IN ('IsBuiltIn', 'ShowOnLogin')
                """).SingleAsync();
            Assert.Equal(0, legacyColumns);

            db.AuthRealms.Add(new AuthRealm("CORPORATE EU", AuthRealmProviderType.Ldap));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            db.ChangeTracker.Clear();

            db.AuthRealms.Add(new AuthRealm("Second Local", AuthRealmProviderType.Local));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
    }
}
