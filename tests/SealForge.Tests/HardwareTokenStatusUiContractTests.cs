namespace SealForge.Tests;

public sealed class HardwareTokenStatusUiContractTests
{
    [Fact]
    public void HardwareTokenStatusCard_ContainsContract()
    {
        var page = File.ReadAllText(FindRepoFile(
            "src", "SealForge.Web", "Components", "Pages", "Admin", "HardwareTokenStatusCard.razor"));

        Assert.Contains("Hardware Token Status", page);
        Assert.Contains("Token label", page);
        Assert.Contains("Serial number", page);
        Assert.Contains("Certificate thumbprint match", page);
        Assert.Contains("✅ Match", page);
        Assert.Contains("❌ Mismatch", page);
        Assert.Contains(
            "No token found. Make sure a USB token is plugged in and Worker__Pkcs11ModulePath is configured correctly.",
            page);
        Assert.Contains("Token PIN configuration", page);
        Assert.Contains("WorkerTokenStatusService", page);
    }

    [Fact]
    public void WorkerProgram_MapsTokenStatusEndpoint()
    {
        var program = File.ReadAllText(FindRepoFile(
            "src", "SealForge.Worker.Jsign", "Program.cs"));

        Assert.Contains("/api/v1/token-status", program);
        Assert.Contains("HardwareTokenStatusProbe", program);
    }

    private static string FindRepoFile(params string[] parts)
    {
        var root = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", ".."));
        return Path.Combine(new[] { root }.Concat(parts).ToArray());
    }
}
