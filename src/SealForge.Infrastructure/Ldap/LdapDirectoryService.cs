using System.DirectoryServices.Protocols;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;

namespace SealForge.Infrastructure.Ldap;

/// <summary>
/// Admin-only LDAP operations: connectivity tests and username-to-DN lookups.
/// Lookups always use the realm's service bind; an anonymous search would not
/// reliably see the directory.
/// </summary>
public sealed class LdapDirectoryService : ILdapDirectoryService
{
    private readonly ILogger<LdapDirectoryService> _logger;

    public LdapDirectoryService(ILogger<LdapDirectoryService> logger) => _logger = logger;

    public async Task<LdapConnectionTestResult> TestConnectionAsync(
        AuthRealm realm,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(realm);

        try
        {
            using var timeout = LdapConnectionFactory.CreateTimeoutSource(cancellationToken);
            return await Task.Run(() => TestConnectionCore(realm), timeout.Token)
                .WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Unreachable(realm, "The LDAP server did not respond in time.");
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            if (LdapError.IsUnavailable(exception))
                return Unreachable(realm, "The LDAP server could not be reached.");

            var message = LdapError.IsInvalidCredentials(exception)
                ? "The LDAP service bind credentials were rejected."
                : "The LDAP connection test failed.";
            _logger.LogWarning(
                "LDAP connection test failed for realm {Realm}: {Message}", realm.Name, message);
            return new LdapConnectionTestResult(false, message);
        }
    }

    public async Task<LdapDirectoryResult> ResolveDistinguishedNameAsync(
        AuthRealm realm,
        string username,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(realm);

        if (string.IsNullOrWhiteSpace(username))
            return new LdapDirectoryResult(false, "Username is required.", null);

        if (!LdapAuthenticator.HasServiceBind(realm))
        {
            return new LdapDirectoryResult(
                false,
                "A bind DN and bind secret are required to look up directory users.",
                null);
        }

        try
        {
            using var timeout = LdapConnectionFactory.CreateTimeoutSource(cancellationToken);
            return await Task.Run(
                    () => ResolveCore(realm, username.Trim()),
                    timeout.Token)
                .WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return UnreachableLookup(realm, "The LDAP server did not respond in time.");
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            if (LdapError.IsUnavailable(exception))
                return UnreachableLookup(realm, "The LDAP server could not be reached.");

            var reason = LdapError.IsInvalidCredentials(exception)
                ? "The LDAP service bind credentials were rejected."
                : "The LDAP directory lookup failed.";
            _logger.LogWarning(
                "LDAP directory lookup failed for {Username} in realm {Realm}: {Reason}",
                username, realm.Name, reason);
            return new LdapDirectoryResult(false, reason, null);
        }
    }

    private static LdapConnectionTestResult TestConnectionCore(AuthRealm realm)
    {
        using var connection = LdapConnectionFactory.Create(realm, CreateServiceCredential(realm));
        connection.Bind();

        var request = new SearchRequest(
            realm.LdapBaseDn,
            "(objectClass=*)",
            SearchScope.Base,
            "1.1")
        {
            SizeLimit = 1
        };
        var response = (SearchResponse)connection.SendRequest(request);

        return new LdapConnectionTestResult(
            true,
            $"Connection succeeded; the base DN returned {response.Entries.Count} entries.");
    }

    private static LdapDirectoryResult ResolveCore(AuthRealm realm, string username)
    {
        using var connection = LdapConnectionFactory.Create(realm, CreateServiceCredential(realm));
        connection.Bind();

        var entry = LdapAuthenticator.FindSingleEntry(connection, realm, username);
        return entry is null
            ? new LdapDirectoryResult(
                false,
                "The LDAP search did not return exactly one matching directory account.",
                null)
            : new LdapDirectoryResult(true, null, entry.DistinguishedName);
    }

    private static NetworkCredential? CreateServiceCredential(AuthRealm realm) =>
        LdapAuthenticator.HasServiceBind(realm)
            ? new NetworkCredential(realm.LdapBindDn, realm.LdapBindSecret)
            : null;

    private static bool IsExpected(Exception exception) =>
        exception is LdapException or SocketException or TimeoutException or IOException
            or DirectoryOperationException or ArgumentException;

    private LdapConnectionTestResult Unreachable(AuthRealm realm, string message)
    {
        _logger.LogWarning(
            "LDAP connection test failed for realm {Realm}: {Message}", realm.Name, message);
        return new LdapConnectionTestResult(false, message);
    }

    private LdapDirectoryResult UnreachableLookup(AuthRealm realm, string reason)
    {
        _logger.LogWarning(
            "LDAP directory lookup unavailable for realm {Realm}: {Reason}", realm.Name, reason);
        return new LdapDirectoryResult(false, reason, null);
    }
}
