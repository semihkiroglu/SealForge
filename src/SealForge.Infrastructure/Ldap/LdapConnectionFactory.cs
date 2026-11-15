using System.DirectoryServices.Protocols;
using System.Net;
using System.Net.Sockets;
using SealForge.Domain.Entities;

namespace SealForge.Infrastructure.Ldap;

/// <summary>
/// Builds unbound connections for a configured LDAP realm.
/// </summary>
internal static class LdapConnectionFactory
{
    private static readonly TimeSpan ConnectionTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Bounds a directory call. The connection timeout alone does not cover a
    /// blackholed server: the OS keeps retrying the TCP connect for minutes.
    /// </summary>
    public static CancellationTokenSource CreateTimeoutSource(CancellationToken cancellationToken)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        source.CancelAfter(ConnectionTimeout);
        return source;
    }

    /// <summary>
    /// Creates a connection with a bounded network timeout. A credential selects
    /// a basic bind; without one the connection is anonymous.
    /// </summary>
    public static LdapConnection Create(AuthRealm realm, NetworkCredential? credential = null)
    {
        ArgumentNullException.ThrowIfNull(realm);

        if (!realm.IsLdap ||
            string.IsNullOrWhiteSpace(realm.LdapServer) ||
            realm.LdapPort is null ||
            string.IsNullOrWhiteSpace(realm.LdapBaseDn))
        {
            throw new ArgumentException(
                "A configured LDAP realm with server, port and base DN is required.",
                nameof(realm));
        }

        var connection = new LdapConnection(
            new LdapDirectoryIdentifier(realm.LdapServer, realm.LdapPort.Value))
        {
            AuthType = credential is null ? AuthType.Anonymous : AuthType.Basic,
            AutoBind = false,
            Timeout = ConnectionTimeout
        };

        connection.SessionOptions.ProtocolVersion = 3;
        // shortcut: LDAPS is selected by port 636 only; no StartTLS negotiation,
        // no referral chasing. Upgrade when directories require either.
        connection.SessionOptions.SecureSocketLayer = realm.LdapPort == 636;

        if (credential is not null)
            connection.Credential = credential;

        return connection;
    }
}

/// <summary>
/// Classifies directory errors without leaking credentials or server detail.
/// </summary>
internal static class LdapError
{
    public static bool IsUnavailable(Exception exception) =>
        exception is SocketException or TimeoutException or IOException ||
        exception is LdapException { ErrorCode: 81 or 85 or 91 };

    public static bool IsInvalidCredentials(Exception exception) =>
        exception is LdapException { ErrorCode: 49 };
}
