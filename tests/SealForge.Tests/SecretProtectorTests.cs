using SealForge.Infrastructure.Security;

namespace SealForge.Tests;

public class SecretProtectorTests
{
    [Fact]
    public void MissingKey_WithFailOnMissingKey_ThrowsImmediately()
    {
        var missingPath = Path.Combine(Path.GetTempPath(), $"sealforge-missing-key-{Guid.NewGuid():N}");

        var exception = Assert.Throws<InvalidOperationException>(() =>
            new FileBasedSecretProtector(missingPath, failOnMissingKey: true));

        Assert.Contains("required in production", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingKey_WithoutFailOnMissingKey_UsesDevelopmentFallback()
    {
        var missingPath = Path.Combine(Path.GetTempPath(), $"sealforge-missing-key-{Guid.NewGuid():N}");
        var protector = new FileBasedSecretProtector(missingPath);

        var protectedValue = protector.Protect("test-secret");

        Assert.Equal("test-secret", protector.Unprotect(protectedValue));
    }
}