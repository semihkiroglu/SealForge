namespace SealForge.Worker.Jsign;

internal readonly record struct RegisteredTokenIdentity(Guid Id, string Manufacturer);

internal static class RegisteredTokenIdentityMatcher
{
    public static Guid? Find(
        IEnumerable<RegisteredTokenIdentity> candidates,
        string? manufacturer)
    {
        var matches = candidates
            .Where(candidate => string.Equals(
                candidate.Manufacturer,
                manufacturer,
                StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return matches.Length == 1 ? matches[0].Id : null;
    }
}
