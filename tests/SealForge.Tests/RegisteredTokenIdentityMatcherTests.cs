using SealForge.Worker.Jsign;

namespace SealForge.Tests;

public sealed class RegisteredTokenIdentityMatcherTests
{
    [Fact]
    public void ManufacturerMatch_IsCaseInsensitive()
    {
        var id = Guid.NewGuid();

        var matched = RegisteredTokenIdentityMatcher.Find(
            [new RegisteredTokenIdentity(id, "Vendor")],
            "vendor");

        Assert.Equal(id, matched);
    }

    [Fact]
    public void AmbiguousOrMissingManufacturer_DoesNotSelectAToken()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        Assert.Null(RegisteredTokenIdentityMatcher.Find(
            [new RegisteredTokenIdentity(first, "Vendor"),
             new RegisteredTokenIdentity(second, "VENDOR")],
            "vendor"));
        Assert.Null(RegisteredTokenIdentityMatcher.Find(
            [new RegisteredTokenIdentity(first, "Vendor")],
            "Other"));
    }
}
