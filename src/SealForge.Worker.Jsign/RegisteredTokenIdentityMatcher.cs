namespace SealForge.Worker.Jsign;

internal readonly record struct RegisteredTokenIdentity(
    Guid Id,
    string Manufacturer,
    string ModulePath);

internal static class RegisteredTokenIdentityMatcher
{
    public static Guid? Find(
        IEnumerable<RegisteredTokenIdentity> candidates,
        string? manufacturer,
        string? modulePath)
    {
        var matches = candidates
            .Where(candidate =>
                string.Equals(candidate.Manufacturer, manufacturer, StringComparison.OrdinalIgnoreCase) &&
                SameModulePath(candidate.ModulePath, modulePath))
            .ToArray();
        return matches.Length == 1 ? matches[0].Id : null;
    }

    internal static bool SameModulePath(string left, string? right)
    {
        if (string.IsNullOrWhiteSpace(right))
            return false;

        if (Pkcs11ModuleCatalog.TryResolveTrustedModulePath(left, out var leftPhysical) &&
            Pkcs11ModuleCatalog.TryResolveTrustedModulePath(right, out var rightPhysical))
            return string.Equals(leftPhysical, rightPhysical, StringComparison.Ordinal);

        try
        {
            return string.Equals(
                Path.GetFullPath(left.Trim()),
                Path.GetFullPath(right.Trim()),
                StringComparison.Ordinal);
        }
        catch (Exception)
        {
            return false;
        }
    }
}
