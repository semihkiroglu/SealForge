using System.Text.Json;
using SealForge.Application.Dtos;
using SealForge.Application.Interfaces;

namespace SealForge.Tests;

/// <summary>Replaces obsolete raw-secret DTO tests with the supported encrypted/lease surface.</summary>
public sealed class PinSecretSurfaceContractTests
{
    [Fact]
    public void Application_HasNoLegacyRawSecretProvider()
        => Assert.Null(typeof(ISecretFileLeaseProvider).Assembly.GetType("SealForge.Application.Interfaces.ISecretProvider"));

    [Fact]
    public void Application_HasNoRawSecretResultDto()
        => Assert.Null(typeof(ISecretFileLeaseProvider).Assembly.GetType("SealForge.Application.Interfaces.SecretResult"));

    [Fact]
    public void EncryptedPinEnvelope_ContainsOnlyEncryptedMaterialAndKeyMetadata()
    {
        var names = typeof(EncryptedPinBlob).GetProperties().Select(p => p.Name).OrderBy(n => n).ToArray();
        Assert.Equal(new[] { "Ciphertext", "KeyId", "Nonce", "Version", "WrappedKey" }, names);
        var json = JsonSerializer.Serialize(new EncryptedPinBlob("key-id", "wrapped-key", "nonce", "ciphertext"));
        Assert.DoesNotContain("\"pin\"", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"secret\"", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Lease_ExposesPathsAndDisposableLifetime_NotASecretValue()
    {
        var names = typeof(SecretFileLease).GetProperties().Select(p => p.Name).OrderBy(n => n).ToArray();
        Assert.Equal(new[] { "FilePath", "Path" }, names);
        Assert.True(typeof(IAsyncDisposable).IsAssignableFrom(typeof(SecretFileLease)));
    }
}
