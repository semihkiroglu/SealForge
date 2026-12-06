using SealForge.Worker.Jsign;

namespace SealForge.Tests;

public sealed class RegisteredTokenIdentityMatcherTests
{
    [Fact]
    public void ManufacturerMatch_IsCaseInsensitive()
    {
        var id = Guid.NewGuid();

        var matched = RegisteredTokenIdentityMatcher.Find(
            [new RegisteredTokenIdentity(id, "Vendor", "/usr/lib/pkcs11/vendor.so")],
            "vendor", "/usr/lib/pkcs11/vendor.so");

        Assert.Equal(id, matched);
    }

    [Fact]
    public void SymlinkedRegisteredModule_MatchesThePhysicalModulePath()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            return;

        var root = Directory.CreateTempSubdirectory("sealforge-token-identity-");
        try
        {
            var real = Path.Combine(root.FullName, "vendor.so");
            var link = Path.Combine(root.FullName, "registered.so");
            File.WriteAllText(real, "fixture");
            File.CreateSymbolicLink(link, real);
            var id = Guid.NewGuid();

            var matched = RegisteredTokenIdentityMatcher.Find(
                [new RegisteredTokenIdentity(id, "Vendor", link)],
                "vendor",
                real);

            Assert.Equal(id, matched);
        }
        finally
        {
            Directory.Delete(root.FullName, recursive: true);
        }
    }

    [Fact]
    public void AmbiguousOrMissingManufacturer_DoesNotSelectAToken()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        Assert.Null(RegisteredTokenIdentityMatcher.Find(
            [new RegisteredTokenIdentity(first, "Vendor", "/usr/lib/pkcs11/vendor.so"),
             new RegisteredTokenIdentity(second, "VENDOR", "/usr/lib/pkcs11/vendor.so")],
            "vendor", "/usr/lib/pkcs11/vendor.so"));
        Assert.Null(RegisteredTokenIdentityMatcher.Find(
            [new RegisteredTokenIdentity(first, "Vendor", "/usr/lib/pkcs11/vendor.so")],
            "Other", "/usr/lib/pkcs11/vendor.so"));
    }
}
