using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;

namespace SealForge.Application.Policies;

/// <summary>
/// LDAP login policy with no auto-provisioning.
/// User must already exist and be enabled before LDAP login can succeed.
/// Local and LDAP users are not automatically merged by username.
/// LDAP login requires a DistinguishedName (LDAP identity evidence) and
/// rejects local identities (those with a password hash).
/// </summary>
public class LdapLoginPolicy : ILdapLoginPolicy
{
    public LdapLoginResult CanLogin(User? user, UserIdentity? identity)
    {
        if (user == null || identity == null)
            return LdapLoginResult.DeniedResult("User not found");

        if (!user.Enabled)
            return LdapLoginResult.DeniedResult("User account is disabled");

        if (!identity.Enabled)
            return LdapLoginResult.DeniedResult("Identity is disabled");

        // LDAP login requires LDAP identity evidence — a non-empty DistinguishedName.
        // Local identities (those with a PasswordHash) must be rejected.
        if (identity.PasswordHash != null)
            return LdapLoginResult.DeniedResult("Local identity cannot be used for LDAP login");

        if (string.IsNullOrWhiteSpace(identity.DistinguishedName))
            return LdapLoginResult.DeniedResult("LDAP identity requires a DistinguishedName");

        return LdapLoginResult.AllowedResult();
    }
}
