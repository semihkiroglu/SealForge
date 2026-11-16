using System.Data;
using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Web.Services;

/// <summary>Form values for creating an LDAP-backed authentication realm.</summary>
public sealed record CreateLdapRealmRequest(
    string? Name,
    string? DisplayName,
    string? LdapServer,
    string? Port,
    string? BaseDn,
    string? BindDn,
    string? BindSecret,
    string? SearchFilter,
    bool Enabled = true,
    bool LoginEnabled = true);

/// <summary>
/// Result of an LDAP realm create attempt. Field errors are keyed by form field
/// name so the page can render them inline without duplicating validation rules.
/// </summary>
public sealed record LdapRealmCreationResult(
    bool Succeeded,
    AuthRealm? Realm,
    string? Error,
    IReadOnlyDictionary<string, string> FieldErrors)
{
    private static readonly IReadOnlyDictionary<string, string> NoFieldErrors =
        new Dictionary<string, string>();

    public static LdapRealmCreationResult Success(AuthRealm realm) =>
        new(true, realm, null, NoFieldErrors);

    public static LdapRealmCreationResult Failure(string error, string? field = null) =>
        new(false, null, error, field is null
            ? NoFieldErrors
            : new Dictionary<string, string> { [field] = error });
}

/// <summary>
/// Creates authentication realms. Creation is a high-risk admin action, so the
/// service re-checks fresh MFA itself instead of trusting the caller, validates
/// the reserved/local and unique-name rules, and audits without the bind secret.
/// </summary>
public sealed class AdminAuthRealmService
{
    private const string AuditCategory = "AuthRealmManagement";
    private const string AuthorizationError =
        "A fresh MFA-authenticated administrator session is required.";
    private const string DuplicateNameError = "A realm with this name already exists.";
    private const string SaveError = "The LDAP realm could not be saved. Please try again.";
    private const string ConflictError =
        "The realm was changed by another administrator. Please try again.";
    private const string UniqueViolationSqlState = "23505";
    private const string SerializationFailureSqlState = "40001";
    private const int MaxBindSecretBytes = 1200;

    private readonly SealForgeDbContext _db;
    private readonly IAdminActionAuthorizationService _authorizationService;
    private readonly IAuditService _auditService;
    private readonly ISessionAuthorizationGuard _sessionGuard;

    public AdminAuthRealmService(
        SealForgeDbContext db,
        IAdminActionAuthorizationService authorizationService,
        IAuditService auditService,
        ISessionAuthorizationGuard sessionGuard)
    {
        _db = db;
        _authorizationService = authorizationService;
        _auditService = auditService;
        _sessionGuard = sessionGuard;
    }

    public async Task<LdapRealmCreationResult> CreateLdapRealmAsync(
        CreateLdapRealmRequest request,
        CancellationToken cancellationToken = default)
    {
        var guardResult = await _sessionGuard.AuthorizeAsync(
            AuditCategory,
            requireAdmin: true,
            requireMfaFresh: true,
            cancellationToken);
        if (!guardResult.IsAuthorized)
            return LdapRealmCreationResult.Failure(guardResult.FailureReason ?? AuthorizationError);

        var authorization = await _authorizationService.GetCurrentAsync();
        if (!authorization.IsAdmin || !authorization.IsMfaAuthenticated || !authorization.IsMfaFresh)
            return LdapRealmCreationResult.Failure(AuthorizationError);

        var name = request.Name?.Trim() ?? string.Empty;
        var displayName = request.DisplayName?.Trim() ?? string.Empty;
        var server = request.LdapServer?.Trim() ?? string.Empty;
        var baseDn = request.BaseDn?.Trim() ?? string.Empty;
        var bindDn = request.BindDn?.Trim();
        var filter = request.SearchFilter?.Trim();
        var errors = new Dictionary<string, string>();

        if (name.Length == 0)
            errors["Name"] = "Realm name is required.";
        else if (name.Equals(AuthRealm.LocalRealmName, StringComparison.OrdinalIgnoreCase))
            errors["Name"] = "The 'local' realm name is reserved.";
        else if (name.Length > 100)
            errors["Name"] = "Realm name must be 100 characters or fewer.";

        if (displayName.Length == 0)
            errors["DisplayName"] = "Display name is required.";
        else if (displayName.Length > 255)
            errors["DisplayName"] = "Display name must be 255 characters or fewer.";

        if (server.Length == 0)
            errors["LdapServer"] = "LDAP server is required.";
        else if (server.Length > 255)
            errors["LdapServer"] = "LDAP server must be 255 characters or fewer.";

        if (!int.TryParse(request.Port?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) ||
            port is < 1 or > 65535)
            errors["Port"] = "Port must be between 1 and 65535.";

        if (baseDn.Length == 0)
            errors["BaseDn"] = "Base DN is required.";
        else if (baseDn.Length > 500)
            errors["BaseDn"] = "Base DN must be 500 characters or fewer.";

        if (bindDn is { Length: > 500 })
            errors["BindDn"] = "Bind DN must be 500 characters or fewer.";

        if (!string.IsNullOrEmpty(bindDn) && string.IsNullOrEmpty(request.BindSecret))
            errors["BindSecret"] = "Bind secret is required when a bind DN is configured.";
        else if (string.IsNullOrEmpty(bindDn) && !string.IsNullOrEmpty(request.BindSecret))
            errors["BindDn"] = "Bind DN is required when a bind secret is configured.";
        else if (request.BindSecret is { } bindSecret &&
                 Encoding.UTF8.GetByteCount(bindSecret) > MaxBindSecretBytes)
            errors["BindSecret"] = $"Bind secret must be {MaxBindSecretBytes} bytes or fewer.";

        if (filter is { Length: > 500 })
            errors["SearchFilter"] = "Search filter must be 500 characters or fewer.";

        if (errors.Count > 0)
            return new LdapRealmCreationResult(
                false,
                null,
                "Please correct the highlighted fields.",
                errors);

        var realm = new AuthRealm(name, displayName, isBuiltIn: false);
        realm.ConfigureLdap(server, port, baseDn, bindDn, request.BindSecret, filter);
        realm.SetEnabled(request.Enabled);
        realm.SetLoginEnabled(request.LoginEnabled);

        // The name check, insert and audit share one serializable transaction on
        // relational providers; InMemory has no transactions and skips this
        // without pretending otherwise.
        IDbContextTransaction? transaction = null;
        if (_db.Database.IsRelational())
            transaction = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);

        try
        {
            if (await NameExistsAsync(name, cancellationToken))
                return LdapRealmCreationResult.Failure(DuplicateNameError, "Name");

            _db.AuthRealms.Add(realm);
            await _db.SaveChangesAsync(cancellationToken);

            try
            {
                await _auditService.RecordAuditAsync(new AuditRecord(
                    AuditCategory,
                    AuditEventTypes.AuthRealmCreated,
                    AuditOutcomes.Success,
                    AuditActorTypes.AdminUser,
                    ActorUserId: Guid.TryParse(authorization.AdminUserId, out var adminUserId) ? adminUserId : null,
                    Metadata: new Dictionary<string, object?>
                    {
                        ["RealmId"] = realm.Id,
                        ["RealmName"] = realm.Name,
                        ["LdapServer"] = realm.LdapServer,
                        ["LdapPort"] = realm.LdapPort,
                        ["Enabled"] = realm.Enabled,
                        ["LoginEnabled"] = realm.LoginEnabled
                    }),
                    cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Disposing without a commit rolls the realm back, so a failure
                // is never reported over a realm that has no audit row.
                _db.Entry(realm).State = EntityState.Detached;
                return LdapRealmCreationResult.Failure(SaveError);
            }

            if (transaction is not null)
                await transaction.CommitAsync(cancellationToken);

            return LdapRealmCreationResult.Success(realm);
        }
        catch (DbUpdateException ex)
            when (FindPostgresException(ex) is { SqlState: UniqueViolationSqlState })
        {
            // The unique Name index lost a race the case-insensitive pre-check
            // could not see.
            _db.Entry(realm).State = EntityState.Detached;
            return LdapRealmCreationResult.Failure(DuplicateNameError, "Name");
        }
        catch (DbUpdateException ex)
            when (FindPostgresException(ex) is { SqlState: SerializationFailureSqlState })
        {
            _db.Entry(realm).State = EntityState.Detached;
            return LdapRealmCreationResult.Failure(ConflictError);
        }
        catch (DbUpdateException)
        {
            _db.Entry(realm).State = EntityState.Detached;
            return LdapRealmCreationResult.Failure(SaveError);
        }
        catch (PostgresException ex) when (ex.SqlState == SerializationFailureSqlState)
        {
            _db.Entry(realm).State = EntityState.Detached;
            return LdapRealmCreationResult.Failure(ConflictError);
        }
        finally
        {
            if (transaction is not null)
                await transaction.DisposeAsync();
        }
    }

    /// <summary>
    /// Enables or disables an LDAP realm, or shows/hides it on the login screen.
    /// Same high-risk contract as creation: fresh MFA is re-checked here, the
    /// built-in local realm is refused, and the change is audited.
    /// </summary>
    public async Task<LdapRealmCreationResult> SetRealmStateAsync(
        Guid realmId,
        bool enabled,
        bool loginEnabled,
        CancellationToken cancellationToken = default)
    {
        var guardResult = await _sessionGuard.AuthorizeAsync(
            AuditCategory,
            requireAdmin: true,
            requireMfaFresh: true,
            cancellationToken);
        if (!guardResult.IsAuthorized)
            return LdapRealmCreationResult.Failure(guardResult.FailureReason ?? AuthorizationError);

        var authorization = await _authorizationService.GetCurrentAsync();
        if (!authorization.IsAdmin || !authorization.IsMfaAuthenticated || !authorization.IsMfaFresh)
            return LdapRealmCreationResult.Failure(AuthorizationError);

        var realm = await _db.AuthRealms.SingleOrDefaultAsync(r => r.Id == realmId, cancellationToken);
        if (realm is null)
            return LdapRealmCreationResult.Failure("The authentication realm no longer exists.");

        if (realm.IsLocal)
            return LdapRealmCreationResult.Failure(
                "The built-in local realm must stay enabled and visible on the login screen.");

        var previousEnabled = realm.Enabled;
        var previousLoginEnabled = realm.LoginEnabled;

        try
        {
            realm.SetEnabled(enabled);
            realm.SetLoginEnabled(loginEnabled);
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            realm.SetEnabled(previousEnabled);
            realm.SetLoginEnabled(previousLoginEnabled);
            return LdapRealmCreationResult.Failure(SaveError);
        }

        await _auditService.RecordAuditAsync(new AuditRecord(
            AuditCategory,
            AuditEventTypes.AuthRealmStateChanged,
            AuditOutcomes.Success,
            AuditActorTypes.AdminUser,
            ActorUserId: Guid.TryParse(authorization.AdminUserId, out var adminUserId) ? adminUserId : null,
            Metadata: new Dictionary<string, object?>
            {
                ["RealmId"] = realm.Id,
                ["RealmName"] = realm.Name,
                ["PreviousEnabled"] = previousEnabled,
                ["Enabled"] = realm.Enabled,
                ["PreviousLoginEnabled"] = previousLoginEnabled,
                ["LoginEnabled"] = realm.LoginEnabled
            }), cancellationToken);

        return LdapRealmCreationResult.Success(realm);
    }

    private static PostgresException? FindPostgresException(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException postgres)
                return postgres;
        }

        return null;
    }

    private Task<bool> NameExistsAsync(string name, CancellationToken cancellationToken)
    {
        var normalizedName = name.ToLowerInvariant();
        return _db.AuthRealms.AnyAsync(
            realm => realm.Name.ToLower() == normalizedName,
            cancellationToken);
    }
}
