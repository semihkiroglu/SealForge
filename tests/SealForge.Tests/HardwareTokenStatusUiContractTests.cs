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

    [Fact]
    public void AdminHealthTokenModal_UsesStructuredStatesAndRequiredRows()
    {
        var page = File.ReadAllText(FindRepoFile(
            "src", "SealForge.Web", "Components", "Pages", "Admin", "Health", "Index.razor"));

        Assert.Contains("nameof(Pkcs11ModuleState.NotConfigured)", page);
        Assert.Contains("nameof(Pkcs11ModuleState.PresentButNotLoadable)", page);
        Assert.Contains("nameof(HardwareTokenState.NoTokenPresent)", page);
        Assert.Contains("nameof(HardwareTokenState.TokenUninitialized)", page);
        Assert.Contains("nameof(HardwareTokenState.TokenQueryFailed)", page);
        Assert.Contains("GetLegacyTokenValue()", page);

        var modalStart = page.IndexOf(
            "private async Task OpenTokenDialogAsync()",
            StringComparison.Ordinal);
        var modalEnd = page.IndexOf(
            "private async Task OpenSigningCertDialogAsync()",
            modalStart,
            StringComparison.Ordinal);
        Assert.True(modalStart >= 0 && modalEnd > modalStart);

        var modal = page[modalStart..modalEnd];
        foreach (var row in new[]
                 {
                     "Signing readiness",
                     "PKCS#11 module",
                     "PKCS#11 module path",
                     "Token",
                     "Token label",
                     "Token serial",
                     "Certificate thumbprint configuration",
                     "PIN secret",
                     "Timestamp URL",
                     "Locked key access",
                     "Last checked"
                 })
        {
            Assert.Contains(row, modal);
        }

        Assert.Contains("GetLockedInstances()", modal);
        // Module path and timestamp URL are deploy-time settings — the modal
        // shows them read-only, never as editable configuration.
        Assert.Contains("Read-only — set at deploy time", modal);
        Assert.DoesNotContain("Jsign", modal);
        Assert.DoesNotContain("Signing certificate", modal);
    }

    [Fact]
    public void HealthDetailsDialog_RendersSecondaryReasonsAndLockedInstances()
    {
        var dialog = File.ReadAllText(FindRepoFile(
            "src", "SealForge.Web", "Components", "Pages", "Admin", "Health", "HealthCardDetailsDialog.razor"));

        Assert.Contains("item.SecondaryText", dialog);
        Assert.Contains("LockedInstances.Count > 0", dialog);
        Assert.Contains("foreach (var instance in LockedInstances)", dialog);
        Assert.Contains("health-token-locked-instances", dialog);
    }

    private static string FindRepoFile(params string[] parts)
    {
        var root = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", ".."));
        return Path.Combine(new[] { root }.Concat(parts).ToArray());
    }
}
