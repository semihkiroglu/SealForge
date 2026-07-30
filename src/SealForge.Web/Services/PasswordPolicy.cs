namespace SealForge.Web.Services;

/// <summary>
/// Shared password validation rules for local account password operations.
/// </summary>
public static class PasswordPolicy
{
    public const int MinimumLength = 12;

    public static string? ValidateNewPassword(string? password)
    {
        if (string.IsNullOrWhiteSpace(password))
        {
            return "New password is required.";
        }

        return password.Length < MinimumLength
            ? $"Password must be at least {MinimumLength} characters."
            : null;
    }
}
