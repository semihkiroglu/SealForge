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

    [Fact]
    public void TokensPage_AlwaysRendersSingleTokenAddButtonAndFiveStepWizard()
    {
        var page = File.ReadAllText(FindRepoFile(
            "src", "SealForge.Web", "Components", "Pages", "Admin", "Tokens", "Index.razor"));

        Assert.Contains("data-testid=\"tokens-add\"", page);
        Assert.Contains("Disabled=\"@HasConfiguredToken\"", page);
        Assert.Contains("V1 supports a single token; remove the current selection to add another", page);
        Assert.DoesNotContain("CanRenderAddTokenButton", page);

        foreach (var step in new[] { "Connect", "Detect", "Select", "PIN", "Verify &amp; Save" })
        {
            Assert.Contains($"Title=\"{step}\"", page);
        }

        Assert.Contains("tokens-wizard-detected-list", page);
        Assert.Contains("tokens-wizard-no-token", page);
        Assert.Contains("tokens-wizard-select-list", page);
        Assert.Contains("tokens-wizard-thumbprint-warning", page);
        Assert.Contains("tokens-wizard-summary", page);
    }

    [Fact]
    public void TokensPage_PreservesPinPersistenceMfaAndHealthContracts()
    {
        var page = File.ReadAllText(FindRepoFile(
            "src", "SealForge.Web", "Components", "Pages", "Admin", "Tokens", "Index.razor"));

        Assert.Contains("PKCS11_MODULE", page);
        Assert.Contains("PKCS11_DIR", page);
        Assert.Contains("./pkcs11/", page);
        Assert.Contains("pcscd", page);
        Assert.Contains("RuntimeConfigurationDefaults.PinPersistKey", page);
        Assert.Contains("token.pin_persist", page);
        Assert.Contains("PersistedKeyNeedsRecreation", page);
        Assert.Contains("SwapActive", page);
        Assert.Contains("MfaReVerificationModal", page);
        Assert.Contains("tokenPinHasInput", page);
        Assert.Contains("encryptPinFromInput", page);
        Assert.Contains("clearPinInput", page);
        Assert.Contains("/admin/health#hardware-token-status", page);
        Assert.Contains("AuditService.RecordAuditAsync", page);
        Assert.Contains("KeyAccessStates", page);
        Assert.Contains("ReEnableConfirmationPhrase", page);
        Assert.Contains("AdminReEnable", page);
        Assert.Contains("TokenReEnable", page);
        Assert.Contains("tokens-locked-tokens", page);
        Assert.DoesNotContain("HardwareTokenStatusCard", page);
    }

    private static string FindRepoFile(params string[] parts)
    {
        var root = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", ".."));
        return Path.Combine(new[] { root }.Concat(parts).ToArray());
    }
}
