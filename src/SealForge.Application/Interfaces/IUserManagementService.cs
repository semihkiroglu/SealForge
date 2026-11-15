using SealForge.Domain.Entities;

namespace SealForge.Application.Interfaces;

public sealed record UserManagementResult(bool Succeeded, bool Changed, string? Error)
{
    /// <summary>
    /// The user created by a successful create operation, when applicable.
    /// Existing enable/role operations leave this property null.
    /// </summary>
    public User? User { get; init; }

    /// <summary>Compatibility alias for callers that use the created-user terminology.</summary>
    public User? CreatedUser => User;

    public static UserManagementResult Success(bool changed) => new(true, changed, null);

    public static UserManagementResult Created(User user) =>
        new(true, true, null) { User = user };

    public static UserManagementResult Failure(string error) => new(false, false, error);
}

public interface IUserManagementService
{
    Task<UserManagementResult> SetEnabledAsync(
        Guid targetUserId,
        bool enabled,
        CancellationToken cancellationToken = default);

    Task<UserManagementResult> SetAdminRoleAsync(
        Guid targetUserId,
        bool isAdmin,
        CancellationToken cancellationToken = default);

    Task<UserManagementResult> CreateUserAsync(
        string displayName,
        string username,
        string? initialPassword,
        bool isAdmin,
        string? realmName,
        string? distinguishedName = null,
        CancellationToken cancellationToken = default);
}
