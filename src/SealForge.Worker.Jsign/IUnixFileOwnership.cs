namespace SealForge.Worker.Jsign;

/// <summary>
/// Provides Unix user identity metadata used to validate secret-file ownership.
/// </summary>
public interface IUnixFileOwnership
{
    uint GetEffectiveUserId();

    uint GetFileOwnerUserId(string filePath);
}
