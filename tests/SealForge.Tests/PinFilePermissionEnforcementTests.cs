#pragma warning disable CA1416

using SealForge.Worker.Jsign;

namespace SealForge.Tests;

public sealed class PinFilePermissionEnforcementTests : IDisposable
{
    private const string PinFileName = "token_pin";
    private readonly string _testRoot;

    public PinFilePermissionEnforcementTests()
    {
        _testRoot = Path.Combine(
            Path.GetTempPath(),
            $"sealforge-pin-permissions-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_testRoot);
    }

    [UnixFact]
    public async Task GetSecretAsync_Mode0600_ReturnsSecretAndPreservesMode()
    {
        var (directory, filePath) = await CreatePinFileAsync(
            "mode-0600",
            UnixFileMode.UserRead | UnixFileMode.UserWrite,
            "pin-0600");

        var result = await new PlainFileSecretProvider(directory)
            .GetSecretAsync(PinFileName);

        Assert.True(result.Success);
        Assert.Equal("pin-0600", result.Secret);
        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite,
            File.GetUnixFileMode(filePath));
    }

    [UnixFact]
    public async Task GetSecretAsync_Mode0400_ReturnsSecretAndPreservesMode()
    {
        var (directory, filePath) = await CreatePinFileAsync(
            "mode-0400",
            UnixFileMode.UserRead,
            "pin-0400");

        var result = await new PlainFileSecretProvider(directory)
            .GetSecretAsync(PinFileName);

        Assert.True(result.Success);
        Assert.Equal("pin-0400", result.Secret);
        Assert.Equal(UnixFileMode.UserRead, File.GetUnixFileMode(filePath));
    }

    [UnixFact]
    public async Task GetSecretAsync_GroupWritableFile_ReturnsFailure()
    {
        var (directory, _) = await CreatePinFileAsync(
            "group-write",
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupWrite);

        var result = await new PlainFileSecretProvider(directory)
            .GetSecretAsync(PinFileName);

        Assert.False(result.Success);
        Assert.Null(result.Secret);
        Assert.Contains("group", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [UnixFact]
    public async Task GetSecretAsync_OtherWritableFile_ReturnsFailure()
    {
        var (directory, _) = await CreatePinFileAsync(
            "other-write",
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherWrite);

        var result = await new PlainFileSecretProvider(directory)
            .GetSecretAsync(PinFileName);

        Assert.False(result.Success);
        Assert.Null(result.Secret);
        Assert.Contains("other", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [UnixFact]
    public async Task GetSecretAsync_FileWithoutOwnerRead_ReturnsFailure()
    {
        var (directory, _) = await CreatePinFileAsync(
            "owner-no-read",
            UnixFileMode.UserWrite);

        var result = await new PlainFileSecretProvider(directory)
            .GetSecretAsync(PinFileName);

        Assert.False(result.Success);
        Assert.Null(result.Secret);
        Assert.Contains("owner read", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [UnixFact]
    public async Task GetSecretAsync_GroupExecutableFile_ReturnsFailure()
    {
        var (directory, _) = await CreatePinFileAsync(
            "group-execute",
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupExecute);

        var result = await new PlainFileSecretProvider(directory)
            .GetSecretAsync(PinFileName);

        Assert.False(result.Success);
        Assert.Null(result.Secret);
        Assert.Contains("group", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [UnixFact]
    public async Task GetSecretAsync_OtherExecutableFile_ReturnsFailure()
    {
        var (directory, _) = await CreatePinFileAsync(
            "other-execute",
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherExecute);

        var result = await new PlainFileSecretProvider(directory)
            .GetSecretAsync(PinFileName);

        Assert.False(result.Success);
        Assert.Null(result.Secret);
        Assert.Contains("other", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [UnixFact]
    public async Task GetSecretAsync_OwnerExecutableFile_ReturnsFailure()
    {
        var (directory, _) = await CreatePinFileAsync(
            "owner-execute",
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var result = await new PlainFileSecretProvider(directory)
            .GetSecretAsync(PinFileName);

        Assert.False(result.Success);
        Assert.Null(result.Secret);
        Assert.Contains("execute", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [UnixFact]
    public async Task GetSecretAsync_SetUserIdFile_ReturnsFailure()
    {
        var (directory, _) = await CreatePinFileAsync(
            "set-user-id",
            UnixFileMode.UserRead | UnixFileMode.SetUser);

        var result = await new PlainFileSecretProvider(directory)
            .GetSecretAsync(PinFileName);

        Assert.False(result.Success);
        Assert.Null(result.Secret);
        Assert.Contains("special", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [UnixFact]
    public async Task GetSecretAsync_FileOwnedByDifferentUser_ReturnsFailure()
    {
        var (directory, _) = await CreatePinFileAsync(
            "wrong-owner",
            UnixFileMode.UserRead | UnixFileMode.UserWrite,
            "must-not-be-read");
        var provider = new PlainFileSecretProvider(
            directory,
            new StubUnixFileOwnership(ownerUserId: 2000, effectiveUserId: 1000));

        var result = await provider.GetSecretAsync(PinFileName);

        Assert.False(result.Success);
        Assert.Null(result.Secret);
        Assert.Contains("owner", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("must-not-be-read", result.Message, StringComparison.Ordinal);
    }

    [UnixFact]
    public async Task GetSecretAsync_OwnershipCannotBeVerified_ReturnsFailure()
    {
        var (directory, _) = await CreatePinFileAsync(
            "owner-unavailable",
            UnixFileMode.UserRead | UnixFileMode.UserWrite,
            "must-not-be-read");
        var provider = new PlainFileSecretProvider(
            directory,
            new ThrowingUnixFileOwnership());

        var result = await provider.GetSecretAsync(PinFileName);

        Assert.False(result.Success);
        Assert.Null(result.Secret);
        Assert.Contains("ownership", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("must-not-be-read", result.Message, StringComparison.Ordinal);
    }

    [UnixFact]
    public async Task ProvidersWithSameSecretName_ReadOnlyTheirOwnDirectory()
    {
        var (firstDirectory, _) = await CreatePinFileAsync(
            "provider-a",
            UnixFileMode.UserRead | UnixFileMode.UserWrite,
            "pin-a");
        var (secondDirectory, _) = await CreatePinFileAsync(
            "provider-b",
            UnixFileMode.UserRead | UnixFileMode.UserWrite,
            "pin-b");

        var firstResult = await new PlainFileSecretProvider(firstDirectory)
            .GetSecretAsync(PinFileName);
        var secondResult = await new PlainFileSecretProvider(secondDirectory)
            .GetSecretAsync(PinFileName);

        Assert.Equal("pin-a", firstResult.Secret);
        Assert.Equal("pin-b", secondResult.Secret);
        Assert.NotEqual(firstResult.Secret, secondResult.Secret);
    }

    public void Dispose()
    {
        if (Directory.Exists(_testRoot))
        {
            Directory.Delete(_testRoot, recursive: true);
        }
    }

    private async Task<(string Directory, string FilePath)> CreatePinFileAsync(
        string caseName,
        UnixFileMode mode,
        string value = "test-pin")
    {
        var directory = Path.Combine(_testRoot, caseName);
        Directory.CreateDirectory(directory);

        // Ensure the directory is owner-only to pass parent-directory validation
        File.SetUnixFileMode(directory,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var filePath = Path.Combine(directory, PinFileName);
        await File.WriteAllTextAsync(filePath, value);
        File.SetUnixFileMode(filePath, mode);

        return (directory, filePath);
    }

    private sealed class ThrowingUnixFileOwnership : IUnixFileOwnership
    {
        public uint GetEffectiveUserId()
        {
            return 1000;
        }

        public uint GetFileOwnerUserId(string filePath)
        {
            throw new IOException("ownership metadata unavailable");
        }
    }

    private sealed class StubUnixFileOwnership(
        uint ownerUserId,
        uint effectiveUserId) : IUnixFileOwnership
    {
        public uint GetEffectiveUserId()
        {
            return effectiveUserId;
        }

        public uint GetFileOwnerUserId(string filePath)
        {
            return ownerUserId;
        }
    }
}
