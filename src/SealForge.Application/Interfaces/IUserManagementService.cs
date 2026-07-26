namespace SealForge.Application.Interfaces;

public sealed record UserManagementResult(bool Succeeded, bool Changed, string? Error)
{
    public static UserManagementResult Success(bool changed) => new(true, changed, null);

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
}
