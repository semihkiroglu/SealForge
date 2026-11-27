using SealForge.Worker.Jsign;

namespace SealForge.Tests;

public sealed class Pkcs11ModuleCatalogTests
{
    [Fact]
    public void DiscoverCandidates_ListsOnlyTopLevelSoFiles_AndSortsThem()
    {
        var root = Path.Combine(Path.GetTempPath(), $"sealforge-pkcs11-catalog-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "vendor-b.so"), "fixture");
        File.WriteAllText(Path.Combine(root, "vendor-a.so"), "fixture");
        File.WriteAllText(Path.Combine(root, "notes.txt"), "fixture");
        Directory.CreateDirectory(Path.Combine(root, "nested"));
        File.WriteAllText(Path.Combine(root, "nested", "hidden.so"), "fixture");

        try
        {
            var candidates = Pkcs11ModuleCatalog.DiscoverCandidates(root);

            Assert.Equal(
                [Path.Combine(root, "vendor-a.so"), Path.Combine(root, "vendor-b.so")],
                candidates);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void DiscoverCandidates_MissingDirectory_ReturnsEmpty()
        => Assert.Empty(Pkcs11ModuleCatalog.DiscoverCandidates(
            Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}")));
}
