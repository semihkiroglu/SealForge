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
            "Takılı bir token bulunamadı. USB token'ı taktığınızdan ve Worker__Pkcs11ModulePath ayarının doğru olduğundan emin olun.",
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
