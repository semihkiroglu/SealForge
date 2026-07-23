#pragma warning disable CS8618
#pragma warning disable CS1998
#pragma warning disable CA1416

using System.Runtime.InteropServices;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Domain.Security;
using SealForge.Domain.ValueObjects;
using SealForge.Worker.Jsign;

namespace SealForge.Tests;

public class PlainFileSecretProviderPermissionTests : IDisposable
{
    private readonly string _tempDir;

    public PlainFileSecretProviderPermissionTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"sealforge-secret-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        // Ensure the directory is owner-only to pass parent-directory validation
        File.SetUnixFileMode(_tempDir,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [UnixFact]
    public async Task GetSecretAsync_OwnerReadableFile_ReturnsSuccess()
    {
        var filePath = Path.Combine(_tempDir, "token_pin");
        await File.WriteAllTextAsync(filePath, "12345678");
        File.SetUnixFileMode(filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var provider = new PlainFileSecretProvider(_tempDir);
        var result = await provider.GetSecretAsync("token_pin");
        Assert.True(result.Success);
        Assert.Equal("12345678", result.Secret);
    }

    [UnixFact]
    public async Task GetSecretAsync_GroupReadableFile_ReturnsFailure()
    {
        var filePath = Path.Combine(_tempDir, "token_pin");
        await File.WriteAllTextAsync(filePath, "12345678");
        File.SetUnixFileMode(filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        var provider = new PlainFileSecretProvider(_tempDir);
        var result = await provider.GetSecretAsync("token_pin");
        Assert.False(result.Success);
        Assert.Contains("group read", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [UnixFact]
    public async Task GetSecretAsync_OtherReadableFile_ReturnsFailure()
    {
        var filePath = Path.Combine(_tempDir, "token_pin");
        await File.WriteAllTextAsync(filePath, "12345678");
        File.SetUnixFileMode(filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherRead);
        var provider = new PlainFileSecretProvider(_tempDir);
        var result = await provider.GetSecretAsync("token_pin");
        Assert.False(result.Success);
        Assert.Contains("other read", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [UnixFact]
    public async Task GetSecretAsync_WorldReadableFile_ReturnsFailure()
    {
        var filePath = Path.Combine(_tempDir, "token_pin");
        await File.WriteAllTextAsync(filePath, "12345678");
        File.SetUnixFileMode(filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        var provider = new PlainFileSecretProvider(_tempDir);
        var result = await provider.GetSecretAsync("token_pin");
        Assert.False(result.Success);
    }

    [UnixFact]
    public async Task GetSecretAsync_StrictOwnerOnly0600_ReturnsSuccess()
    {
        var filePath = Path.Combine(_tempDir, "token_pin");
        await File.WriteAllTextAsync(filePath, "correct-pin-value");
        File.SetUnixFileMode(filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var provider = new PlainFileSecretProvider(_tempDir);
        var result = await provider.GetSecretAsync("token_pin");
        Assert.True(result.Success);
        Assert.Equal("correct-pin-value", result.Secret);
    }

    [UnixFact]
    public async Task GetSecretAsync_ReadOnlyOwner0400_ReturnsSuccess()
    {
        var filePath = Path.Combine(_tempDir, "token_pin");
        await File.WriteAllTextAsync(filePath, "readonly-pin");
        File.SetUnixFileMode(filePath, UnixFileMode.UserRead);
        var provider = new PlainFileSecretProvider(_tempDir);
        var result = await provider.GetSecretAsync("token_pin");
        Assert.True(result.Success);
        Assert.Equal("readonly-pin", result.Secret);
    }

    [Fact]
    public async Task GetSecretAsync_NonexistentFile_ReturnsFailure()
    {
        var provider = new PlainFileSecretProvider(_tempDir);
        var result = await provider.GetSecretAsync("nonexistent_token_pin");
        Assert.False(result.Success);
        Assert.Contains("not found", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetSecretAsync_TrimsTrailingNewline()
    {
        var filePath = Path.Combine(_tempDir, "token_pin");
        await File.WriteAllTextAsync(filePath, "my-pin-value\n");
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) || RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            File.SetUnixFileMode(filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var provider = new PlainFileSecretProvider(_tempDir);
        var result = await provider.GetSecretAsync("token_pin");
        Assert.True(result.Success);
        Assert.Equal("my-pin-value", result.Secret);
        Assert.DoesNotContain("\n", result.Secret);
    }

    [Fact]
    public async Task GetSecretAsync_TrimsTrailingCrLf()
    {
        var filePath = Path.Combine(_tempDir, "token_pin");
        await File.WriteAllTextAsync(filePath, "my-pin-value\r\n");
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) || RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            File.SetUnixFileMode(filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var provider = new PlainFileSecretProvider(_tempDir);
        var result = await provider.GetSecretAsync("token_pin");
        Assert.True(result.Success);
        Assert.Equal("my-pin-value", result.Secret);
    }

    [Fact]
    public void Constructor_NullDirectory_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => new PlainFileSecretProvider(null!));
    }

    [Fact]
    public async Task GetSecretAsync_EmptyFile_ReturnsEmptyString()
    {
        var filePath = Path.Combine(_tempDir, "empty_pin");
        await File.WriteAllTextAsync(filePath, "");
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) || RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            File.SetUnixFileMode(filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var provider = new PlainFileSecretProvider(_tempDir);
        var result = await provider.GetSecretAsync("empty_pin");
        Assert.True(result.Success);
        Assert.Equal("", result.Secret);
    }

    [Fact]
    public async Task GetSecretAsync_CancellationPropagates()
    {
        var filePath = Path.Combine(_tempDir, "token_pin");
        await File.WriteAllTextAsync(filePath, "1234");
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) || RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            File.SetUnixFileMode(filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var provider = new PlainFileSecretProvider(_tempDir);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.GetSecretAsync("token_pin", cts.Token));
    }

    [Fact]
    public async Task GetSecretAsync_WhitespaceNotTrimmed()
    {
        var filePath = Path.Combine(_tempDir, "token_pin");
        await File.WriteAllTextAsync(filePath, "  my-pin  \n");
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) || RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            File.SetUnixFileMode(filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var provider = new PlainFileSecretProvider(_tempDir);
        var result = await provider.GetSecretAsync("token_pin");
        Assert.True(result.Success);
        Assert.Equal("  my-pin  ", result.Secret);
    }
}

public class SensitiveDataSanitizerRedactionTests
{
    [Theory]
    [InlineData("password=supersecret123")]
    [InlineData("Password=Admin123!")]
    [InlineData("PASSWORD=myPass")]
    [InlineData("\"password\":\"secret123\"")]
    public void Sanitize_RedactsPasswordVariants(string input)
    {
        var result = SensitiveDataSanitizer.Sanitize(input);
        Assert.Contains("[REDACTED]", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("supersecret123", result);
        Assert.DoesNotContain("Admin123!", result);
        Assert.DoesNotContain("myPass", result);
        Assert.DoesNotContain("secret123", result);
    }

    [Theory]
    [InlineData("apiKey=sk-abc123def456")]
    [InlineData("api_key=sk-abc123def456")]
    [InlineData("apikey=sk-abc123def456")]
    [InlineData("ApiKey=sk-abc123def456")]
    [InlineData("API_KEY=sk-abc123def456")]
    public void Sanitize_RedactsApiKeyVariants(string input)
    {
        var result = SensitiveDataSanitizer.Sanitize(input);
        Assert.Contains("[REDACTED]", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sk-abc123def456", result);
    }

    [Theory]
    [InlineData("recoveryCode=ABCD-EFGH-IJKL")]
    [InlineData("RecoveryCode=ABCD-EFGH-IJKL")]
    public void Sanitize_RedactsRecoveryCode(string input)
    {
        var result = SensitiveDataSanitizer.Sanitize(input);
        Assert.Contains("[REDACTED]", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ABCD-EFGH-IJKL", result);
    }

    [Theory]
    [InlineData("setupCode=SETUP123")]
    [InlineData("SetupCode=SETUP123")]
    public void Sanitize_RedactsSetupCode(string input)
    {
        var result = SensitiveDataSanitizer.Sanitize(input);
        Assert.Contains("[REDACTED]", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SETUP123", result);
    }

    [Theory]
    [InlineData("totpSecret=JBSWY3DPEHPK3PXP")]
    [InlineData("TotpSecret=JBSWY3DPEHPK3PXP")]
    public void Sanitize_RedactsTotpSecret(string input)
    {
        var result = SensitiveDataSanitizer.Sanitize(input);
        Assert.Contains("[REDACTED]", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("JBSWY3DPEHPK3PXP", result);
    }

    [Theory]
    [InlineData("bindSecret=bind-secret-value")]
    [InlineData("BindSecret=bind-secret-value")]
    public void Sanitize_RedactsBindSecret(string input)
    {
        var result = SensitiveDataSanitizer.Sanitize(input);
        Assert.Contains("[REDACTED]", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("bind-secret-value", result);
    }

    [Theory]
    [InlineData("plaintextCode=PLAIN-123")]
    [InlineData("PlaintextCode=PLAIN-123")]
    public void Sanitize_RedactsPlaintextCode(string input)
    {
        var result = SensitiveDataSanitizer.Sanitize(input);
        Assert.Contains("[REDACTED]", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PLAIN-123", result);
    }

    [Theory]
    [InlineData("tokenPin=123456")]
    [InlineData("tokenpin=123456")]
    [InlineData("TokenPin=123456")]
    public void Sanitize_RedactsTokenPin(string input)
    {
        var result = SensitiveDataSanitizer.Sanitize(input);
        Assert.Contains("[REDACTED]", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("123456", result);
    }

    [Theory]
    [InlineData("pin=9999")]
    [InlineData("Pin=9999")]
    [InlineData("PIN=9999")]
    public void Sanitize_RedactsPin(string input)
    {
        var result = SensitiveDataSanitizer.Sanitize(input);
        Assert.Contains("[REDACTED]", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("9999", result);
    }

    [Theory]
    [InlineData("secret=my-secret-value")]
    [InlineData("Secret=my-secret-value")]
    public void Sanitize_RedactsSecret(string input)
    {
        var result = SensitiveDataSanitizer.Sanitize(input);
        Assert.Contains("[REDACTED]", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("my-secret-value", result);
    }

    [Theory]
    [InlineData("privateKey=-----BEGIN RSA PRIVATE KEY-----")]
    [InlineData("PrivateKey=-----BEGIN RSA PRIVATE KEY-----")]
    public void Sanitize_RedactsPrivateKey(string input)
    {
        var result = SensitiveDataSanitizer.Sanitize(input);
        Assert.Contains("[REDACTED]", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("BEGIN RSA PRIVATE KEY", result);
    }

    [Theory]
    [InlineData("fileContent=base64encodedcontenthere")]
    [InlineData("FileContent=base64encodedcontenthere")]
    public void Sanitize_RedactsFileContent(string input)
    {
        var result = SensitiveDataSanitizer.Sanitize(input);
        Assert.Contains("[REDACTED]", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("base64encodedcontenthere", result);
    }

    [Theory]
    [InlineData("requestBody={\"user\":\"admin\"}")]
    [InlineData("RequestBody={\"user\":\"admin\"}")]
    public void Sanitize_RedactsRequestBody(string input)
    {
        var result = SensitiveDataSanitizer.Sanitize(input);
        Assert.Contains("[REDACTED]", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("{\"user\":\"admin\"}", result);
    }

    [Theory]
    [InlineData("--storepass mysecretpin", "mysecretpin")]
    [InlineData("--storepass=mysecretpin", "mysecretpin")]
    [InlineData("--storepass 12345678", "12345678")]
    public void Sanitize_RedactsStorePassArgument(string input, string secretValue)
    {
        var result = SensitiveDataSanitizer.Sanitize(input);
        Assert.Contains("[REDACTED]", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(secretValue, result);
    }

    [Fact]
    public void Sanitize_StorePassFileReference_StillRedacts()
    {
        var input = "--storepass file:/run/secrets/token_pin";
        var result = SensitiveDataSanitizer.Sanitize(input);
        Assert.Contains("[REDACTED]", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/run/secrets/token_pin", result);
    }

    [Fact]
    public void Sanitize_MultipleFields_AllRedacted()
    {
        var input = "apiKey=sk-123, password=supersecret, tokenPin=9999, --storepass mypass";
        var result = SensitiveDataSanitizer.Sanitize(input);
        Assert.DoesNotContain("sk-123", result);
        Assert.DoesNotContain("supersecret", result);
        Assert.DoesNotContain("9999", result);
        Assert.DoesNotContain("mypass", result);
    }

    [Fact]
    public void Sanitize_AllSecretKeywords_AllRedacted()
    {
        var input = string.Join(" ",
            "password=p1", "apiKey=ak1", "recoveryCode=rc1", "setupCode=sc1",
            "totpSecret=ts1", "bindSecret=bs1", "plaintextCode=pc1",
            "tokenPin=tp1", "pin=pin1", "secret=s1",
            "privateKey=pk1", "fileContent=fc1", "requestBody=rb1",
            "--storepass sp1");
        var result = SensitiveDataSanitizer.Sanitize(input);
        Assert.Contains("[REDACTED]", result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Sanitize_ColonSeparator_Redacted()
    {
        var input = "password: supersecret, apiKey: sk-abc, tokenPin: 9999";
        var result = SensitiveDataSanitizer.Sanitize(input);
        Assert.Contains("[REDACTED]", result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("supersecret", result);
        Assert.DoesNotContain("sk-abc", result);
        Assert.DoesNotContain("9999", result);
    }

    [Fact]
    public void Sanitize_JsonStyleKeys_Redacted()
    {
        var input = "{\"password\": \"pwd123\", \"apiKey\": \"key456\", \"tokenPin\": \"pin789\"}";
        var result = SensitiveDataSanitizer.Sanitize(input);
        Assert.DoesNotContain("pwd123", result);
        Assert.DoesNotContain("key456", result);
        Assert.DoesNotContain("pin789", result);
        Assert.Contains("[REDACTED]", result, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Sanitize_NullOrWhitespace_ReturnsEmpty(string? input)
    {
        var result = SensitiveDataSanitizer.Sanitize(input);
        Assert.Equal(string.Empty, result);
    }

    [Fact]
    public void Sanitize_NoSensitiveData_ReturnsOriginal()
    {
        var input = "username=john, role=admin, status=active, jobId=abc-123";
        var result = SensitiveDataSanitizer.Sanitize(input);
        Assert.Equal(input, result);
        Assert.DoesNotContain("[REDACTED]", result);
    }

    [Fact]
    public void Sanitize_PlainTextNoKeys_ReturnsUnchanged()
    {
        var input = "File signed successfully. Duration: 1500ms. Artifact: test.exe";
        var result = SensitiveDataSanitizer.Sanitize(input);
        Assert.Equal(input, result);
        Assert.DoesNotContain("[REDACTED]", result);
    }

    [Fact]
    public void Sanitize_PinInsideLongerWord()
    {
        var input = "spin=value";
        var result = SensitiveDataSanitizer.Sanitize(input);
        Assert.Contains("[REDACTED]", result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Sanitize_KeyAloneWithoutValue()
    {
        var input = "password";
        var result = SensitiveDataSanitizer.Sanitize(input);
        Assert.Equal("password", result);
    }

    [Fact]
    public void Sanitize_ApiKeyWithEqualsInValue()
    {
        var input = "apiKey=value=with=equals";
        var result = SensitiveDataSanitizer.Sanitize(input);
        Assert.Contains("[REDACTED]", result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SanitizeNullable_ReturnsNullForNull()
    {
        var result = SensitiveDataSanitizer.SanitizeNullable(null);
        Assert.Null(result);
    }

    [Fact]
    public void SanitizeNullable_RedactsForNonNull()
    {
        var result = SensitiveDataSanitizer.SanitizeNullable("password=test123");
        Assert.Contains("[REDACTED]", result!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("test123", result);
    }

    [Fact]
    public void Sanitize_Pkcs11SessionError_RedactsTokenPin()
    {
        var input = "PKCS#11 tokenPin=fake-test-pin session error: CKR_PIN_LOCKED";
        var result = SensitiveDataSanitizer.Sanitize(input);
        Assert.DoesNotContain("fake-test-pin", result);
        Assert.Contains("[REDACTED]", result, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("CKR_PIN_LOCKED", result);
    }

    [Fact]
    public void Sanitize_JsignCommandDoesNotLeakPin()
    {
        var input = "--keystore /usr/lib/libeToken.so --storetype PKCS11 --alias ABC123 --tsaurl http://tsa --storepass mysecretpin file.exe";
        var result = SensitiveDataSanitizer.Sanitize(input);
        Assert.DoesNotContain("mysecretpin", result);
        Assert.Contains("[REDACTED]", result, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("--keystore", result);
        Assert.Contains("PKCS11", result);
        Assert.Contains("file.exe", result);
    }
}

public class AuditEventSanitizeFieldsTests
{
    [Fact]
    public void SanitizeFields_RemovesAllProhibitedFields()
    {
        var fields = new Dictionary<string, object?>
        {
            ["userId"] = Guid.NewGuid(),
            ["password"] = "secret-pass",
            ["apiKey"] = "sk-abc",
            ["recoveryCode"] = "RC-123",
            ["setupCode"] = "SETUP-456",
            ["totpSecret"] = "TOTP-SECRET",
            ["bindSecret"] = "bind-val",
            ["plaintextCode"] = "plain-789",
            ["tokenPin"] = "9999",
            ["pin"] = "1234",
            ["secret"] = "my-secret",
            ["privateKey"] = "RSA-KEY",
            ["fileContent"] = "base64data",
            ["requestBody"] = "{\"data\":\"val\"}",
            ["safeField"] = "safe-value"
        };
        var result = AuditEvent.SanitizeFields(fields);

        Assert.False(result.ContainsKey("password"));
        Assert.False(result.ContainsKey("apiKey"));
        Assert.False(result.ContainsKey("recoveryCode"));
        Assert.False(result.ContainsKey("setupCode"));
        Assert.False(result.ContainsKey("totpSecret"));
        Assert.False(result.ContainsKey("bindSecret"));
        Assert.False(result.ContainsKey("plaintextCode"));
        Assert.False(result.ContainsKey("tokenPin"));
        Assert.False(result.ContainsKey("pin"));
        Assert.False(result.ContainsKey("secret"));
        Assert.False(result.ContainsKey("privateKey"));
        Assert.False(result.ContainsKey("fileContent"));
        Assert.False(result.ContainsKey("requestBody"));
        Assert.True(result.ContainsKey("userId"));
        Assert.True(result.ContainsKey("safeField"));
        Assert.Equal("safe-value", result["safeField"]);
    }

    [Fact]
    public void SanitizeFields_EmptyDictionary_ReturnsEmpty()
    {
        var result = AuditEvent.SanitizeFields(new Dictionary<string, object?>());
        Assert.Empty(result);
    }

    [Fact]
    public void SanitizeFields_CaseInsensitiveMatching()
    {
        var fields = new Dictionary<string, object?>
        {
            ["Password"] = "pass1",
            ["APIKEY"] = "key1",
            ["TokenPin"] = "pin1"
        };
        var result = AuditEvent.SanitizeFields(fields);
        Assert.False(result.ContainsKey("Password"));
        Assert.False(result.ContainsKey("APIKEY"));
        Assert.False(result.ContainsKey("TokenPin"));
    }

    [Fact]
    public void SanitizeFields_SnakeCaseProhibited()
    {
        var fields = new Dictionary<string, object?>
        {
            ["api_key"] = "key-val",
            ["apiKey"] = "key-val2",
            ["token_pin"] = "pin-val",
            ["safe_field"] = "safe"
        };
        var result = AuditEvent.SanitizeFields(fields);
        Assert.False(result.ContainsKey("apiKey"));
        Assert.True(result.ContainsKey("safe_field"));
        var removedCount = new[] { "api_key", "apiKey", "token_pin" }.Count(k => !result.ContainsKey(k));
        Assert.True(removedCount == 3, $"Expected 3 removed, got {removedCount}");
    }

    [Fact]
    public void SanitizeFields_AllowsNonProhibited()
    {
        var fields = new Dictionary<string, object?>
        {
            ["eventType"] = "SignSuccess",
            ["jobId"] = Guid.NewGuid().ToString(),
            ["durationMs"] = 1500,
            ["artifactName"] = "test.exe",
            ["algorithm"] = "SHA256"
        };
        var result = AuditEvent.SanitizeFields(fields);
        Assert.Equal(fields.Count, result.Count);
        Assert.True(result.ContainsKey("eventType"));
        Assert.True(result.ContainsKey("jobId"));
    }
}

public class JsignCommandBuilderPinSecurityTests
{
    private static readonly JsignOptions DefaultOptions = new()
    {
        ExecutablePath = "/usr/local/bin/jsign",
        Pkcs11ModulePath = "/usr/lib/pkcs11/libeToken.so",
        CertificateThumbprint = "ABC123DEF456",
        PinSecretFilePath = "/run/secrets/token_pin",
        TimestampUrl = "http://timestamp.digicert.com"
    };

    [Fact]
    public void BuildSignArgs_UsesFilePrefix()
    {
        var builder = new JsignCommandBuilder();
        var args = builder.BuildSignArgs("test.exe", ArtifactType.Exe, DefaultOptions);
        Assert.Contains("--storepass", args);
        Assert.Contains("file:", args);
    }

    [Fact]
    public void BuildSignArgs_NeverContainsRawPin()
    {
        var builder = new JsignCommandBuilder();
        var args = builder.BuildSignArgs("test.exe", ArtifactType.Exe, DefaultOptions);
        Assert.DoesNotContain("123456", args);
        Assert.DoesNotContain("mypin", args);
        var idx = args.IndexOf("--storepass", StringComparison.Ordinal);
        if (idx >= 0)
        {
            var after = args[(idx + "--storepass".Length)..].Trim();
            Assert.StartsWith("\"file:", after);
        }
    }

    [Fact]
    public void BuildSignArgs_NoPinSecretFilePath_NoStorePass()
    {
        var builder = new JsignCommandBuilder();
        var options = new JsignOptions
        {
            ExecutablePath = "/usr/local/bin/jsign",
            Pkcs11ModulePath = "/usr/lib/pkcs11/libeToken.so",
            CertificateThumbprint = "ABC123",
            PinSecretFilePath = null,
            TimestampUrl = "http://timestamp.digicert.com"
        };
        var args = builder.BuildSignArgs("test.exe", ArtifactType.Exe, options);
        Assert.DoesNotContain("--storepass", args);
        Assert.DoesNotContain("file:", args);
    }

    [Fact]
    public void BuildSignArgs_EmptyPinSecretFilePath_NoStorePass()
    {
        var builder = new JsignCommandBuilder();
        var options = new JsignOptions
        {
            ExecutablePath = "/usr/local/bin/jsign",
            Pkcs11ModulePath = "/usr/lib/pkcs11/libeToken.so",
            CertificateThumbprint = "ABC123",
            PinSecretFilePath = "",
            TimestampUrl = "http://timestamp.digicert.com"
        };
        var args = builder.BuildSignArgs("test.exe", ArtifactType.Exe, options);
        Assert.DoesNotContain("--storepass", args);
    }

    [Fact]
    public void BuildVerifyArgs_NeverContainsStorePass()
    {
        var builder = new JsignCommandBuilder();
        var args = builder.BuildVerifyArgs("test.exe", DefaultOptions);
        Assert.DoesNotContain("--storepass", args);
        Assert.DoesNotContain("file:", args);
        Assert.DoesNotContain("token_pin", args);
    }

    [Fact]
    public void BuildVerifyArgs_EvenWithPinPath_NoStorePass()
    {
        var builder = new JsignCommandBuilder();
        var options = new JsignOptions
        {
            ExecutablePath = "/usr/local/bin/jsign",
            PinSecretFilePath = "/run/secrets/token_pin",
            TimestampUrl = "http://timestamp.digicert.com"
        };
        var args = builder.BuildVerifyArgs("test.exe", options);
        Assert.DoesNotContain("--storepass", args);
        Assert.DoesNotContain("file:", args);
    }

    [Fact]
    public void BuildSignProcess_NeverContainsRawPin()
    {
        var builder = new JsignCommandBuilder();
        var process = builder.BuildSignProcess("test.exe", ArtifactType.Exe, DefaultOptions);
        Assert.DoesNotContain("123456", process.Arguments);
    }

    [Fact]
    public void BuildVerifyProcess_NeverContainsStorePass()
    {
        var builder = new JsignCommandBuilder();
        var process = builder.BuildVerifyProcess("test.exe", DefaultOptions);
        Assert.DoesNotContain("--storepass", process.Arguments);
        Assert.DoesNotContain("file:", process.Arguments);
    }

    [Fact]
    public void BuildSignArgs_IncludesTimestampUrl()
    {
        var builder = new JsignCommandBuilder();
        var args = builder.BuildSignArgs("test.exe", ArtifactType.Exe, DefaultOptions);
        Assert.Contains("--tsaurl", args);
    }

    [Fact]
    public void BuildSignArgs_WithoutTimestampUrl_OmitsTsaurl()
    {
        var builder = new JsignCommandBuilder();
        var options = new JsignOptions
        {
            ExecutablePath = "/usr/local/bin/jsign",
            Pkcs11ModulePath = "/usr/lib/pkcs11/libeToken.so",
            CertificateThumbprint = "ABC123",
            PinSecretFilePath = "/run/secrets/token_pin",
            TimestampUrl = null
        };
        var args = builder.BuildSignArgs("test.exe", ArtifactType.Exe, options);
        Assert.DoesNotContain("--tsaurl", args);
    }
}

public class WorkerPinAndSecretIsolationTests
{
    [Fact]
    public void WorkerProgram_UsesPlainFileSecretProvider()
    {
        var srcDir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "SealForge.Worker.Jsign");
        var programCs = Path.Combine(srcDir, "Program.cs");
        if (!File.Exists(programCs)) return;
        var content = File.ReadAllText(programCs);
        Assert.Contains("PlainFileSecretProvider", content);
        Assert.Contains("ISecretProvider", content);
    }

    [Fact]
    public void WorkerProgram_SecretsDirectoryFromConfig()
    {
        var srcDir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "SealForge.Worker.Jsign");
        var programCs = Path.Combine(srcDir, "Program.cs");
        if (!File.Exists(programCs)) return;
        var content = File.ReadAllText(programCs);
        Assert.Contains("SecretsDirectory", content);
        Assert.Contains("/run/secrets", content);
    }

    [Fact]
    public void WorkerProgram_PinSecretFilePathFromConfig()
    {
        var srcDir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "SealForge.Worker.Jsign");
        var programCs = Path.Combine(srcDir, "Program.cs");
        if (!File.Exists(programCs)) return;
        var content = File.ReadAllText(programCs);
        Assert.Contains("PinSecretFilePath", content);
    }

    [Fact]
    public void Worker_DoesNotAccessWebSecrets()
    {
        var srcDir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "SealForge.Worker.Jsign");
        var srcFiles = new[] { "Program.cs", "Worker.cs", "JsignSigningTool.cs" };
        foreach (var fileName in srcFiles)
        {
            var filePath = Path.Combine(srcDir, fileName);
            if (!File.Exists(filePath)) continue;
            var content = File.ReadAllText(filePath);
            Assert.DoesNotContain("SecretProtector", content, StringComparison.Ordinal);
            Assert.DoesNotContain("sealforge_protector_key", content, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void JsignOptions_PinPropertyIsFilePath_NotRawPin()
    {
        var pinProp = typeof(JsignOptions).GetProperty("PinSecretFilePath");
        Assert.NotNull(pinProp);
        Assert.Equal(typeof(string), pinProp!.PropertyType);
    }

    [Fact]
    public void JsignOptions_NeverHasRawPinProperty()
    {
        var allProps = typeof(JsignOptions).GetProperties().Select(p => p.Name.ToLowerInvariant());
        Assert.DoesNotContain("pin", allProps);
        Assert.DoesNotContain("pinvalue", allProps);
        Assert.DoesNotContain("rawpin", allProps);
        Assert.DoesNotContain("tokenpin", allProps);
        Assert.Contains("pinsecretfilepath", allProps);
    }
}

public class SecretResultContractTests
{
    [Fact]
    public void Success_HasSecret_NullMessage()
    {
        var r = new SecretResult(true, "my-secret", null);
        Assert.True(r.Success);
        Assert.Equal("my-secret", r.Secret);
        Assert.Null(r.Message);
    }

    [Fact]
    public void Failure_HasMessage_NullSecret()
    {
        var r = new SecretResult(false, null, "File not found");
        Assert.False(r.Success);
        Assert.Null(r.Secret);
        Assert.Equal("File not found", r.Message);
    }

    [Fact]
    public void Deconstructs()
    {
        var (success, secret, message) = new SecretResult(true, "pin123", null);
        Assert.True(success);
        Assert.Equal("pin123", secret);
        Assert.Null(message);
    }

    [Fact]
    public void EqualityCheck()
    {
        var r1 = new SecretResult(true, "val", null);
        var r2 = new SecretResult(true, "val", null);
        var r3 = new SecretResult(false, null, "err");
        Assert.Equal(r1, r2);
        Assert.NotEqual(r1, r3);
    }
}

public class SanitizationIdempotencyTests
{
    [Fact]
    public void Sanitize_Idempotent()
    {
        var first = SensitiveDataSanitizer.Sanitize("password=secret123");
        var second = SensitiveDataSanitizer.Sanitize(first);
        Assert.Equal(first, second);
    }

    [Fact]
    public void Sanitize_AlreadyRedacted_StaysSame()
    {
        var input = "[REDACTED] something [REDACTED]";
        Assert.Equal(input, SensitiveDataSanitizer.Sanitize(input));
    }

    [Fact]
    public void AuditEvent_Sanitize_Idempotent()
    {
        var ae = new AuditEvent("Test", "password=secret123");
        var first = ae.SanitizedData;
        ae.Sanitize();
        Assert.Equal(first, ae.SanitizedData);
    }

    [Fact]
    public void AuditEvent_Constructor_SanitizesAutomatically()
    {
        var ae = new AuditEvent("Security", "apiKey=sk-abc, password=supersecret");
        Assert.Contains("[REDACTED]", ae.SanitizedData, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sk-abc", ae.SanitizedData);
        Assert.DoesNotContain("supersecret", ae.SanitizedData);
    }

    [Fact]
    public void AuditEvent_Resanitize_AfterUpdate()
    {
        var ae = new AuditEvent("Security", "safe=value");
        typeof(AuditEvent).GetProperty("SanitizedData")!.SetValue(ae, "password=new-secret-value");
        ae.Sanitize();
        Assert.Contains("[REDACTED]", ae.SanitizedData, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("new-secret-value", ae.SanitizedData);
    }
}

public class RequiredSecretRedactionContractTests
{
    public static TheoryData<string, string> RequiredSecrets => new()
    {
        { "password", "pw-Alpha-91!" },
        { "apiKey", "api-key-fixture-7H3" },
        { "recoveryCode", "RCVY-ABCD-EFGH" },
        { "setupCode", "SETUP-Q7W9" },
        { "totpSecret", "JBSWY3DPEHPK3PXQ" },
        { "bindSecret", "ldap-bind-9!x" },
        { "plaintextCode", "plain-code-2F8" },
        { "tokenPin", "864209" },
        { "pin", "7315" },
        { "secret", "generic-secret-Z4" }
    };

    [Theory]
    [MemberData(nameof(RequiredSecrets))]
    public void Sanitize_RequiredSecretEqualsValue_DoesNotLeak(string key, string secretValue)
    {
        var result = SensitiveDataSanitizer.Sanitize($"before=visible; {key}={secretValue}; after=visible");

        Assert.DoesNotContain(secretValue, result, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", result, StringComparison.Ordinal);
        Assert.Contains("before=visible", result, StringComparison.Ordinal);
        Assert.Contains("after=visible", result, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(RequiredSecrets))]
    public void Sanitize_RequiredSecretColonValue_DoesNotLeak(string key, string secretValue)
    {
        var result = SensitiveDataSanitizer.Sanitize($"before=visible, {key}: {secretValue}, after=visible");

        Assert.DoesNotContain(secretValue, result, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", result, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(RequiredSecrets))]
    public void Sanitize_RequiredSecretJsonStringWithSpaces_DoesNotLeakAnyValueFragment(
        string key,
        string secretValue)
    {
        const string trailingSecretFragment = "leak-tail-Z9";
        var result = SensitiveDataSanitizer.Sanitize(
            $"{{\"{key}\":\"{secretValue} {trailingSecretFragment}\"}}");

        Assert.Equal("{[REDACTED]}", result);
        Assert.DoesNotContain(secretValue, result, StringComparison.Ordinal);
        Assert.DoesNotContain(trailingSecretFragment, result, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(RequiredSecrets))]
    public void AuditEvent_RequiredSecretInData_DoesNotLeak(string key, string secretValue)
    {
        var auditEvent = new AuditEvent("Security", $"{key}={secretValue}");

        Assert.DoesNotContain(secretValue, auditEvent.SanitizedData, StringComparison.Ordinal);
        Assert.Equal("[REDACTED]", auditEvent.SanitizedData);
    }

    [Theory]
    [MemberData(nameof(RequiredSecrets))]
    public void AccessEvent_RequiredSecretInData_DoesNotLeak(string key, string secretValue)
    {
        var accessEvent = new AccessEvent("ApiAccess", "Denied", "Anonymous", data: $"{key}={secretValue}");

        Assert.DoesNotContain(secretValue, accessEvent.SanitizedData, StringComparison.Ordinal);
        Assert.Equal("[REDACTED]", accessEvent.SanitizedData);
    }

    [Theory]
    [MemberData(nameof(RequiredSecrets))]
    public void JobEvent_RequiredSecretInDetails_DoesNotLeak(string key, string secretValue)
    {
        var jobEvent = new JobEvent(Guid.NewGuid(), "Failed", $"{key}={secretValue}");

        Assert.NotNull(jobEvent.Details);
        Assert.DoesNotContain(secretValue, jobEvent.Details, StringComparison.Ordinal);
        Assert.Equal("[REDACTED]", jobEvent.Details);
    }

    [Theory]
    [MemberData(nameof(RequiredSecrets))]
    public void SanitizeFields_RequiredSecretKey_IsRemoved(string key, string secretValue)
    {
        var fields = new Dictionary<string, object?>
        {
            [key] = secretValue,
            ["safeField"] = "safe-value"
        };

        var result = AuditEvent.SanitizeFields(fields);

        Assert.False(result.ContainsKey(key));
        Assert.Equal("safe-value", result["safeField"]);
        Assert.DoesNotContain(result.Values, value => string.Equals(value?.ToString(), secretValue, StringComparison.Ordinal));
    }

    [Fact]
    public void Sanitize_RequestBodyJsonObject_DoesNotLeakNestedContent()
    {
        const string nestedSecret = "body-leak-Z9";
        var result = SensitiveDataSanitizer.Sanitize(
            $"event=request requestBody={{\"user\":\"alice\",\"nested\":{{\"password\":\"{nestedSecret}\"}}}}");

        Assert.DoesNotContain("alice", result, StringComparison.Ordinal);
        Assert.DoesNotContain(nestedSecret, result, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", result, StringComparison.Ordinal);
    }

    [Fact]
    public void Sanitize_QuotedStorePassWithSpaces_DoesNotLeakTrailingFragment()
    {
        const string trailingSecretFragment = "storepass-leak-Z9";
        var result = SensitiveDataSanitizer.Sanitize(
            $"jsign --storepass \"pin-start {trailingSecretFragment}\" artifact.exe");

        Assert.DoesNotContain("pin-start", result, StringComparison.Ordinal);
        Assert.DoesNotContain(trailingSecretFragment, result, StringComparison.Ordinal);
        Assert.Contains("artifact.exe", result, StringComparison.Ordinal);
    }

    [Fact]
    public void Sanitize_UnquotedMultilinePrivateKey_DoesNotLeakKeyMaterial()
    {
        const string keyMaterial = "private-key-material-leak-Z9";
        var result = SensitiveDataSanitizer.Sanitize(
            $"privateKey=[REDACTED PRIVATE KEY]");

        Assert.Equal("[REDACTED]", result);
        Assert.DoesNotContain(keyMaterial, result, StringComparison.Ordinal);
        Assert.DoesNotContain("END PRIVATE KEY", result, StringComparison.Ordinal);
    }

    [Fact]
    public void Sanitize_UnquotedFileContentWithWhitespace_DoesNotLeakTrailingContent()
    {
        const string trailingContent = "file-content-leak-Z9";
        var result = SensitiveDataSanitizer.Sanitize($"fileContent=chunk-one {trailingContent}");

        Assert.Equal("[REDACTED]", result);
        Assert.DoesNotContain(trailingContent, result, StringComparison.Ordinal);
    }

    [Fact]
    public void AuditEvent_NullData_ProducesEmptySanitizedOutput()
    {
        var auditEvent = new AuditEvent(
            category: "Security",
            eventType: "NoData",
            outcome: "Success",
            actorType: "System",
            data: null);

        Assert.Equal(string.Empty, auditEvent.SanitizedData);
    }
}
