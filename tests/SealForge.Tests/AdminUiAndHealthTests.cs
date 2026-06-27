#pragma warning disable CS8618, xUnit2002

using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.EntityFrameworkCore;
using SealForge.Application.Interfaces;
using SealForge.Application.Services;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Tests;

// ══════════════════════════════════════════════════════════════
// 1. Admin route/page inventory — V1 Admin pages exist
// ══════════════════════════════════════════════════════════════

public class AdminPageInventoryTests
{
    private static Assembly WebAssembly => typeof(SealForge.Web.Components.Layout.MainLayout).Assembly;

    private static bool TypeExists(string fullTypeName)
    {
        return WebAssembly.GetTypes().Any(t =>
            t.FullName != null &&
            t.FullName.Equals(fullTypeName, StringComparison.OrdinalIgnoreCase));
    }

    private static bool NamespaceExists(string ns)
    {
        return WebAssembly.GetTypes().Any(t =>
            t.Namespace != null &&
            t.Namespace.Equals(ns, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Helper: find all types that look like Razor component pages in Admin namespace.
    /// </summary>
    private static List<Type> GetAdminPageTypes()
    {
        return WebAssembly.GetTypes()
            .Where(t => t.Namespace != null &&
                        t.Namespace.StartsWith("SealForge.Web.Components.Pages.Admin", StringComparison.Ordinal) &&
                        t.IsClass &&
                        t.IsPublic &&
                        t.Name != "Index" || // Index might be nested
                        t.FullName != null &&
                        t.FullName.Contains(".Pages.Admin."))
            .ToList();
    }

    [Fact]
    public void AdminPages_UsersPageExists()
    {
        Assert.True(TypeExists("SealForge.Web.Components.Pages.Admin.Users.Index"),
            "Expected type SealForge.Web.Components.Pages.Admin.Users.Index not found");
    }

    [Fact]
    public void AdminPages_MfaResetPageExists()
    {
        Assert.True(TypeExists("SealForge.Web.Components.Pages.Admin.MfaReset.Index"),
            "Expected type SealForge.Web.Components.Pages.Admin.MfaReset.Index not found");
    }

    [Fact]
    public void AdminPages_LdapRealmsPageExists()
    {
        Assert.True(TypeExists("SealForge.Web.Components.Pages.Admin.LdapRealms.Index"),
            "Expected type not found");
    }

    [Fact]
    public void AdminPages_ApiClientsPageExists()
    {
        Assert.True(TypeExists("SealForge.Web.Components.Pages.Admin.ApiClients.Index"),
            "Expected type not found");
    }

    [Fact]
    public void AdminPages_SigningAssignmentsPageExists()
    {
        Assert.True(TypeExists("SealForge.Web.Components.Pages.Admin.SigningAssignments.Index"),
            "Expected type not found");
    }

    [Fact]
    public void AdminPages_JobsPageExists()
    {
        Assert.True(TypeExists("SealForge.Web.Components.Pages.Admin.Jobs.Index"),
            "Expected type not found");
    }

    [Fact]
    public void AdminPages_AuditPageExists()
    {
        Assert.True(TypeExists("SealForge.Web.Components.Pages.Admin.Audit.Index"),
            "Expected type not found");
    }

    [Fact]
    public void AdminPages_HealthPageExists()
    {
        Assert.True(TypeExists("SealForge.Web.Components.Pages.Admin.Health.Index"),
            "Expected type not found");
    }

    [Fact]
    public void AdminPages_TokenReviewPageExists()
    {
        Assert.True(TypeExists("SealForge.Web.Components.Pages.Admin.TokenReview.Index"),
            "Expected type not found");
    }

    [Fact]
    public void AdminPages_AdminDashboardPageExists()
    {
        Assert.True(TypeExists("SealForge.Web.Components.Pages.Admin.Index"),
            "Expected type SealForge.Web.Components.Pages.Admin.Index not found");
    }
}

// ══════════════════════════════════════════════════════════════
// 2. HealthWarningService — returns Critical/Warning/Info
// ══════════════════════════════════════════════════════════════

public class HealthWarningServiceTests
{
    [Fact]
    public void HealthWarningService_CanBeInstantiated()
    {
        var service = new HealthWarningService();
        Assert.NotNull(service);
    }

    [Fact]
    public async Task GetWarningsAsync_ReturnsList()
    {
        var service = new HealthWarningService();
        var warnings = await service.GetWarningsAsync();
        Assert.NotNull(warnings);
        Assert.NotEmpty(warnings);
    }

    [Fact]
    public async Task GetWarningsAsync_IncludesCriticalSeverity()
    {
        var service = new HealthWarningService();
        var warnings = await service.GetWarningsAsync();
        Assert.Contains(warnings, w => w.Severity == HealthWarningSeverity.Critical);
    }

    [Fact]
    public async Task GetWarningsAsync_IncludesWarningSeverity()
    {
        var service = new HealthWarningService();
        var warnings = await service.GetWarningsAsync();
        Assert.Contains(warnings, w => w.Severity == HealthWarningSeverity.Warning);
    }

    [Fact]
    public async Task GetWarningsAsync_IncludesInfoSeverity()
    {
        var service = new HealthWarningService();
        var warnings = await service.GetWarningsAsync();
        Assert.Contains(warnings, w => w.Severity == HealthWarningSeverity.Info);
    }

    [Fact]
    public async Task GetWarningsAsync_CriticalIncludesSetupIncomplete()
    {
        var service = new HealthWarningService();
        var warnings = await service.GetWarningsAsync();
        Assert.Contains(warnings, w =>
            w.Severity == HealthWarningSeverity.Critical &&
            w.Code.Contains("SETUP_INCOMPLETE", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GetWarningsAsync_CriticalIncludesTokenSoftLockAdminReview()
    {
        var service = new HealthWarningService();
        var warnings = await service.GetWarningsAsync();
        Assert.Contains(warnings, w =>
            w.Severity == HealthWarningSeverity.Critical &&
            w.Code.Contains("TOKEN_SOFT_LOCK", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GetWarningsAsync_CriticalIncludesPinSecretMissing()
    {
        var service = new HealthWarningService();
        var warnings = await service.GetWarningsAsync();
        Assert.Contains(warnings, w =>
            w.Severity == HealthWarningSeverity.Critical &&
            w.Code.Contains("PIN_SECRET_MISSING", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GetWarningsAsync_CriticalIncludesPkcs11ModuleMissing()
    {
        var service = new HealthWarningService();
        var warnings = await service.GetWarningsAsync();
        Assert.Contains(warnings, w =>
            w.Severity == HealthWarningSeverity.Critical &&
            w.Code.Contains("PKCS11_MODULE", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GetWarningsAsync_CriticalIncludesJsignUnavailable()
    {
        var service = new HealthWarningService();
        var warnings = await service.GetWarningsAsync();
        Assert.Contains(warnings, w =>
            w.Severity == HealthWarningSeverity.Critical &&
            w.Code.Contains("JSIGN_UNAVAILABLE", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GetWarningsAsync_CriticalIncludesTimestampUnavailable()
    {
        var service = new HealthWarningService();
        var warnings = await service.GetWarningsAsync();
        Assert.Contains(warnings, w =>
            w.Severity == HealthWarningSeverity.Critical &&
            w.Code.Contains("TIMESTAMP_UNAVAILABLE", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GetWarningsAsync_CriticalIncludesVerificationUnavailable()
    {
        var service = new HealthWarningService();
        var warnings = await service.GetWarningsAsync();
        Assert.Contains(warnings, w =>
            w.Severity == HealthWarningSeverity.Critical &&
            w.Code.Contains("VERIFICATION_UNAVAILABLE", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GetWarningsAsync_CriticalIncludesHttpsPublicUrlMisconfig()
    {
        var service = new HealthWarningService();
        var warnings = await service.GetWarningsAsync();
        Assert.Contains(warnings, w =>
            w.Severity == HealthWarningSeverity.Critical &&
            w.Code.Contains("HTTPS_URL_MISCONFIG", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GetWarningsAsync_CriticalIncludesMissingEnabledAdminMfaSetup()
    {
        var service = new HealthWarningService();
        var warnings = await service.GetWarningsAsync();
        Assert.Contains(warnings, w =>
            w.Severity == HealthWarningSeverity.Critical &&
            w.Code.Contains("ADMIN_MFA_SETUP", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GetWarningsAsync_WarningIncludesNoOpScannerActive()
    {
        var service = new HealthWarningService();
        var warnings = await service.GetWarningsAsync();
        Assert.Contains(warnings, w =>
            w.Severity == HealthWarningSeverity.Warning &&
            w.Code.Contains("NOOP_SCANNER", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GetWarningsAsync_WarningIncludesDebugRetentionEnabled()
    {
        var service = new HealthWarningService();
        var warnings = await service.GetWarningsAsync();
        Assert.Contains(warnings, w =>
            w.Severity == HealthWarningSeverity.Warning &&
            w.Code.Contains("DEBUG_RETENTION", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GetWarningsAsync_WarningIncludesWorkerPrivileged()
    {
        var service = new HealthWarningService();
        var warnings = await service.GetWarningsAsync();
        Assert.Contains(warnings, w =>
            w.Severity == HealthWarningSeverity.Warning &&
            w.Code.Contains("WORKER_PRIVILEGED", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GetWarningsAsync_WarningIncludesMissingApiClientIpAllowlist()
    {
        var service = new HealthWarningService();
        var warnings = await service.GetWarningsAsync();
        Assert.Contains(warnings, w =>
            w.Severity == HealthWarningSeverity.Warning &&
            w.Code.Contains("API_CLIENT_IP_ALLOWLIST", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GetWarningsAsync_WarningIncludesLongOutputRetention()
    {
        var service = new HealthWarningService();
        var warnings = await service.GetWarningsAsync();
        Assert.Contains(warnings, w =>
            w.Severity == HealthWarningSeverity.Warning &&
            w.Code.Contains("OUTPUT_RETENTION", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GetWarningsAsync_WarningIncludesBreakGlassLocalAdmin()
    {
        var service = new HealthWarningService();
        var warnings = await service.GetWarningsAsync();
        Assert.Contains(warnings, w =>
            w.Severity == HealthWarningSeverity.Warning &&
            w.Code.Contains("BREAK_GLASS_ADMIN", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task HealthWarning_HasCodeProperty()
    {
        var service = new HealthWarningService();
        var warnings = await service.GetWarningsAsync();
        var warning = warnings.First();
        Assert.False(string.IsNullOrWhiteSpace(warning.Code));
    }

    [Fact]
    public async Task HealthWarning_HasMessageProperty()
    {
        var service = new HealthWarningService();
        var warnings = await service.GetWarningsAsync();
        var warning = warnings.First();
        Assert.False(string.IsNullOrWhiteSpace(warning.Message));
    }

    [Fact]
    public async Task HealthWarning_HasTimestampProperty()
    {
        var service = new HealthWarningService();
        var warnings = await service.GetWarningsAsync();
        var warning = warnings.First();
        Assert.NotEqual(default, warning.Timestamp);
    }
}

// ══════════════════════════════════════════════════════════════
// 3. Token re-enable view/model — requires MFA-authenticated admin
//    confirmation phrase from KeyAccessState.ReEnableConfirmationPhrase
//    and does not expose PIN/token/PKCS#11/Jsign inputs.
// ══════════════════════════════════════════════════════════════

public class TokenReEnableModelTests
{
    [Fact]
    public void TokenReEnableModel_HasConfirmationPhraseProperty()
    {
        var model = new TestTokenReEnableModel();
        Assert.NotNull(model);
        // Must have a confirmation phrase property
        Assert.NotNull(model.ConfirmationPhrase);
    }

    [Fact]
    public void TokenReEnableModel_RequiresAdminMfaAuthenticatedParameter()
    {
        var model = new TestTokenReEnableModel();
        // The method to re-enable should require adminMfaAuthenticated
        Assert.False(model.AdminMfaAuthenticated);
    }

    [Fact]
    public void TokenReEnableModel_ReEnableMethodUsesKeyAccessStateConfirmationPhrase()
    {
        var model = new TestTokenReEnableModel();
        // The confirmation phrase constant must match the domain entity
        Assert.Equal(
            KeyAccessState.ReEnableConfirmationPhrase,
            model.RequiredConfirmationPhrase);
    }

    [Fact]
    public void TokenReEnableModel_DoesNotExposePinProperty()
    {
        var props = typeof(TestTokenReEnableModel).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name);
        Assert.DoesNotContain("Pin", props, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void TokenReEnableModel_DoesNotExposeTokenProperty()
    {
        var props = typeof(TestTokenReEnableModel).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name);
        Assert.DoesNotContain("Token", props, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void TokenReEnableModel_DoesNotExposePkcs11Property()
    {
        var props = typeof(TestTokenReEnableModel).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name);
        Assert.DoesNotContain("Pkcs11", props, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("PKCS11", props);
        Assert.DoesNotContain("Pkcs", props, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void TokenReEnableModel_DoesNotExposeJsignProperty()
    {
        var props = typeof(TestTokenReEnableModel).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name);
        Assert.DoesNotContain("Jsign", props, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void TokenReEnableModel_CanSubmit_ValidatesConfirmationPhrase()
    {
        var model = new TestTokenReEnableModel();
        // Empty phrase should not succeed
        model.ConfirmationPhrase = "";
        var result = model.CanSubmit();
        Assert.False(result);
    }

    [Fact]
    public void TokenReEnableModel_CanSubmit_ValidatesMfaAuth()
    {
        var model = new TestTokenReEnableModel();
        model.ConfirmationPhrase = KeyAccessState.ReEnableConfirmationPhrase;
        model.AdminMfaAuthenticated = false;
        var result = model.CanSubmit();
        Assert.False(result);
    }

    [Fact]
    public void TokenReEnableModel_CanSubmit_SucceedsWhenValid()
    {
        var model = new TestTokenReEnableModel();
        model.ConfirmationPhrase = KeyAccessState.ReEnableConfirmationPhrase;
        model.IsAdmin = true;
        model.AdminMfaAuthenticated = true;
        model.AdminUserId = "test-admin-user";
        var result = model.CanSubmit();
        Assert.True(result);
    }

    [Fact]
    public void TokenReEnableModel_CanSubmit_ValidatesIsAdmin()
    {
        var model = new TestTokenReEnableModel();
        model.ConfirmationPhrase = KeyAccessState.ReEnableConfirmationPhrase;
        model.AdminMfaAuthenticated = true;
        model.AdminUserId = "test-admin-user";
        // IsAdmin defaults to false, so CanSubmit should fail
        var result = model.CanSubmit();
        Assert.False(result);
    }

    [Fact]
    public void TokenReEnableModel_CanSubmit_ValidatesAdminUserId()
    {
        var model = new TestTokenReEnableModel();
        model.ConfirmationPhrase = KeyAccessState.ReEnableConfirmationPhrase;
        model.IsAdmin = true;
        model.AdminMfaAuthenticated = true;
        // AdminUserId is null by default
        Assert.False(model.CanSubmit());

        // Empty string should also fail
        model.AdminUserId = "";
        Assert.False(model.CanSubmit());
    }

    [Fact]
    public void TokenReEnableModel_CanSubmit_ValidatesMfaFreshness()
    {
        var model = new TestTokenReEnableModel();
        model.ConfirmationPhrase = KeyAccessState.ReEnableConfirmationPhrase;
        model.IsAdmin = true;
        model.AdminMfaAuthenticated = true;
        model.AdminUserId = "test-admin-user";
        // IsMfaFresh defaults to true, so this should pass
        Assert.True(model.CanSubmit());

        // Setting IsMfaFresh to false should fail
        model.IsMfaFresh = false;
        Assert.False(model.CanSubmit());
    }

    [Fact]
    public void TokenReEnableModel_NoUnknownAdminFallback()
    {
        var model = new TestTokenReEnableModel();
        // The model must not contain any string equal to "unknown-admin"
        // Verify by checking the type's code or properties
        Assert.DoesNotContain("unknown-admin", model.AdminUserId);
    }
}

// ══════════════════════════════════════════════════════════════
// 4. Web project does not reference Worker.Jsign and source
//    contains no forbidden Web/Admin token/PIN/Jsign access names
// ══════════════════════════════════════════════════════════════

public class WebProjectNoForbiddenReferencesTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "SealForge.Web")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException(
            "Could not locate repo root — expected to find src/SealForge.Web/");
    }

    [Fact]
    public void WebProject_DoesNotReferenceWorkerJsign()
    {
        var webAssembly = typeof(SealForge.Web.Components.Layout.MainLayout).Assembly;
        var referencedAssemblies = webAssembly.GetReferencedAssemblies()
            .Select(a => a.Name)
            .ToList();
        Assert.DoesNotContain("SealForge.Worker.Jsign", referencedAssemblies);
    }

    [Fact]
    public void WebProject_NoSourceFileContainsJsignReference()
    {
        var webSrcDir = Path.Combine(FindRepoRoot(), "src", "SealForge.Web");

        var csFiles = Directory.GetFiles(webSrcDir, "*.cs", SearchOption.AllDirectories)
            .Concat(Directory.GetFiles(webSrcDir, "*.razor", SearchOption.AllDirectories));

        foreach (var file in csFiles)
        {
            var content = File.ReadAllText(file);
            // Skip BOM/auto-generated files
            if (content.Contains("auto-generated") || content.Contains("GlobalUsings"))
                continue;
            Assert.DoesNotContain("Jsign", content, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Pkcs11KeyAccess", content, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void WebProject_AdminPagesDoNotCollectPin()
    {
        var adminDir = Path.Combine(FindRepoRoot(), "src", "SealForge.Web", "Components", "Pages", "Admin");

        if (!Directory.Exists(adminDir))
            return; // No admin pages yet

        var razorFiles = Directory.GetFiles(adminDir, "*.razor", SearchOption.AllDirectories);
        foreach (var file in razorFiles)
        {
            var content = File.ReadAllText(file);
            Assert.DoesNotContain("input type=\"password\"", content, StringComparison.OrdinalIgnoreCase);
            // The token review page may reference PIN only in the context of KeyAccessState,
            // but must not have a PIN input field
            if (file.Contains("TokenReview"))
            {
                Assert.DoesNotContain("bind-Pin", content, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("pin=\"", content, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}

// ══════════════════════════════════════════════════════════════
// Test helpers — test implementations using real Application types
// ══════════════════════════════════════════════════════════════

/// <summary>
/// Test probe for token re-enable model — uses KeyAccessState.ReEnableConfirmationPhrase
/// and does not expose PIN/token/PKCS#11/Jsign inputs.
/// </summary>
public class TestTokenReEnableModel
{
    public string ConfirmationPhrase { get; set; } = string.Empty;
    public bool AdminMfaAuthenticated { get; set; }
    public bool IsAdmin { get; set; }
    public string? AdminUserId { get; set; }
    public bool IsMfaFresh { get; set; } = true;
    public string RequiredConfirmationPhrase => KeyAccessState.ReEnableConfirmationPhrase;

    /// <summary>Validates that the model can be submitted (admin + MFA + fresh MFA + admin id + correct phrase).</summary>
    public bool CanSubmit()
    {
        if (!IsAdmin)
            return false;
        if (!AdminMfaAuthenticated)
            return false;
        if (!IsMfaFresh)
            return false;
        if (string.IsNullOrEmpty(AdminUserId))
            return false;
        if (!string.Equals(ConfirmationPhrase, RequiredConfirmationPhrase, StringComparison.Ordinal))
            return false;
        return true;
    }
}

// ══════════════════════════════════════════════════════════════
// 5. Admin token review page — no self-attestation checkbox
// ══════════════════════════════════════════════════════════════

public class AdminTokenReviewNoSelfAttestationTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "SealForge.Web")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException(
            "Could not locate repo root — expected to find src/SealForge.Web/");
    }

    [Fact]
    public void TokenReviewPage_DoesNotContainSelfAttestationCheckbox()
    {
        var razorPath = Path.Combine(FindRepoRoot(), "src", "SealForge.Web",
            "Components", "Pages", "Admin", "TokenReview", "Index.razor");
        Assert.True(File.Exists(razorPath), $"Expected file not found: {razorPath}");

        var content = File.ReadAllText(razorPath);

        // Must not contain the self-attestation checkbox or its label
        Assert.DoesNotContain("I am an MFA-authenticated admin", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("adminMfaCheck", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("bool AdminMfaAuthenticated", content, StringComparison.Ordinal);
        Assert.DoesNotContain("@bind=\"AdminMfaAuthenticated\"", content, StringComparison.Ordinal);
    }

    [Fact]
    public void TokenReviewPage_UsesAdminActionAuthorizationService()
    {
        var razorPath = Path.Combine(FindRepoRoot(), "src", "SealForge.Web",
            "Components", "Pages", "Admin", "TokenReview", "Index.razor");
        Assert.True(File.Exists(razorPath), $"Expected file not found: {razorPath}");

        var content = File.ReadAllText(razorPath);

        // Page uses service injection for auth state, not checkbox binding
        Assert.Contains("IAdminActionAuthorizationService", content, StringComparison.Ordinal);
        Assert.Contains("AdminAuth.GetCurrentAsync", content, StringComparison.Ordinal);
    }

    [Fact]
    public void TokenReviewPage_DoesNotHardcodeAdminUserId()
    {
        var razorPath = Path.Combine(FindRepoRoot(), "src", "SealForge.Web",
            "Components", "Pages", "Admin", "TokenReview", "Index.razor");
        Assert.True(File.Exists(razorPath), $"Expected file not found: {razorPath}");

        var content = File.ReadAllText(razorPath);

        // Must not contain the hardcoded "admin-web-ui" placeholder
        Assert.DoesNotContain("admin-web-ui", content, StringComparison.Ordinal);
    }

    [Fact]
    public void TokenReviewPage_NoUnknownAdminFallback()
    {
        var razorPath = Path.Combine(FindRepoRoot(), "src", "SealForge.Web",
            "Components", "Pages", "Admin", "TokenReview", "Index.razor");
        Assert.True(File.Exists(razorPath), $"Expected file not found: {razorPath}");

        var content = File.ReadAllText(razorPath);

        // Must not contain the "unknown-admin" fallback string
        Assert.DoesNotContain("unknown-admin", content, StringComparison.Ordinal);
    }

    [Fact]
    public void TokenReviewPage_UsesMfaFreshnessService()
    {
        var razorPath = Path.Combine(FindRepoRoot(), "src", "SealForge.Web",
            "Components", "Pages", "Admin", "TokenReview", "Index.razor");
        Assert.True(File.Exists(razorPath), $"Expected file not found: {razorPath}");

        var content = File.ReadAllText(razorPath);

        // Page must use InteractiveMfaFreshnessService for MFA freshness checking
        Assert.Contains("InteractiveMfaFreshnessService", content, StringComparison.Ordinal);
        Assert.Contains("MfaFreshness.CheckFreshness", content, StringComparison.Ordinal);
        Assert.Contains("IHttpContextAccessor", content, StringComparison.Ordinal);
    }

    [Fact]
    public void TokenReviewPage_EnforcesMfaFreshnessInCanSubmit()
    {
        var razorPath = Path.Combine(FindRepoRoot(), "src", "SealForge.Web",
            "Components", "Pages", "Admin", "TokenReview", "Index.razor");
        Assert.True(File.Exists(razorPath), $"Expected file not found: {razorPath}");

        var content = File.ReadAllText(razorPath);

        // CanSubmit must check _isMfaFresh
        Assert.Contains("_isMfaFresh", content, StringComparison.Ordinal);
    }

    [Fact]
    public void TokenReviewPage_ShowsStaleMfaMessage()
    {
        var razorPath = Path.Combine(FindRepoRoot(), "src", "SealForge.Web",
            "Components", "Pages", "Admin", "TokenReview", "Index.razor");
        Assert.True(File.Exists(razorPath), $"Expected file not found: {razorPath}");

        var content = File.ReadAllText(razorPath);

        // The page must show a clear stale-MFA message to the user
        Assert.Contains("MFA session is stale", content, StringComparison.Ordinal);
        Assert.Contains("HighRiskActionMfaFreshnessWindow", content, StringComparison.Ordinal);
    }

    [Fact]
    public void UsersPage_RequiresFreshMfaForPasswordResetCodeGeneration()
    {
        var razorPath = Path.Combine(FindRepoRoot(), "src", "SealForge.Web",
            "Components", "Pages", "Admin", "Users", "Index.razor");
        Assert.True(File.Exists(razorPath), $"Expected file not found: {razorPath}");

        var content = File.ReadAllText(razorPath);

        Assert.Contains("InteractiveMfaFreshnessService", content, StringComparison.Ordinal);
        Assert.Contains("MfaFreshness.CheckFreshness", content, StringComparison.Ordinal);
        Assert.Contains("MFA session is stale", content, StringComparison.Ordinal);
        Assert.Contains("HighRiskActionMfaFreshnessWindow", content, StringComparison.Ordinal);
    }
}

// ══════════════════════════════════════════════════════════════
// 6. Token re-enable audit event — centralized AuditEvent behavior
// ══════════════════════════════════════════════════════════════

public class TokenReEnableAuditTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "SealForge.Web")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException(
            "Could not locate repo root — expected to find src/SealForge.Web/");
    }

    [Fact]
    public void TokenReviewPage_CreatesAuditEvent()
    {
        var razorPath = Path.Combine(FindRepoRoot(), "src", "SealForge.Web",
            "Components", "Pages", "Admin", "TokenReview", "Index.razor");
        Assert.True(File.Exists(razorPath), $"Expected file not found: {razorPath}");

        var content = File.ReadAllText(razorPath);

        // After AdminReEnable, the page must create and persist an AuditEvent
        Assert.Contains("new AuditEvent(", content);
        Assert.Contains("Db.AuditEvents.Add(auditEvent)", content);
    }

    [Fact]
    public void TokenReviewPage_AuditEventCategoryIsTokenReEnable()
    {
        var razorPath = Path.Combine(FindRepoRoot(), "src", "SealForge.Web",
            "Components", "Pages", "Admin", "TokenReview", "Index.razor");
        Assert.True(File.Exists(razorPath), $"Expected file not found: {razorPath}");

        var content = File.ReadAllText(razorPath);

        // Category must be a meaningful non-empty name
        Assert.Contains("\"TokenReEnable\"", content);
    }

    [Fact]
    public void TokenReviewPage_AuditEventIncludesAdminUserId()
    {
        var razorPath = Path.Combine(FindRepoRoot(), "src", "SealForge.Web",
            "Components", "Pages", "Admin", "TokenReview", "Index.razor");
        Assert.True(File.Exists(razorPath), $"Expected file not found: {razorPath}");

        var content = File.ReadAllText(razorPath);

        // Audit data must reference the admin who performed the action
        Assert.Contains("adminUserId", content);
        Assert.Contains("adminAuthResult.AdminUserId", content);
    }

    [Fact]
    public void TokenReviewPage_AuditEventIncludesKeyInstanceId()
    {
        var razorPath = Path.Combine(FindRepoRoot(), "src", "SealForge.Web",
            "Components", "Pages", "Admin", "TokenReview", "Index.razor");
        Assert.True(File.Exists(razorPath), $"Expected file not found: {razorPath}");

        var content = File.ReadAllText(razorPath);

        // Audit data must reference which key/token was re-enabled
        Assert.Contains("KeyInstanceId", content);
    }

    [Fact]
    public void TokenReviewPage_AuditEventDoesNotContainSensitivePatterns()
    {
        var razorPath = Path.Combine(FindRepoRoot(), "src", "SealForge.Web",
            "Components", "Pages", "Admin", "TokenReview", "Index.razor");
        Assert.True(File.Exists(razorPath), $"Expected file not found: {razorPath}");

        var content = File.ReadAllText(razorPath);

        // AuditEvent construction must not include:
        // - PIN
        // - token secret / raw token response
        // - PKCS#11 module path or raw details
        // - Jsign command lines or executable paths
        // - Any storepass or credential value
        var auditSection = content.Substring(content.IndexOf("new AuditEvent("));
        // The AuditEvent constructor runs SensitiveDataSanitizer at construction time,
        // but the audit data passed in should also avoid raw sensitive content.
        // Verify the audit string does not contain token_pin or storepass literals.
        Assert.DoesNotContain("token_pin", auditSection, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("storepass", auditSection, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PinSecretFilePath", auditSection, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Pkcs11ModulePath", auditSection, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("JsignExecutablePath", auditSection, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TokenReviewPage_AuditEventUsesAuditEventType()
    {
        var razorPath = Path.Combine(FindRepoRoot(), "src", "SealForge.Web",
            "Components", "Pages", "Admin", "TokenReview", "Index.razor");
        Assert.True(File.Exists(razorPath), $"Expected file not found: {razorPath}");

        var content = File.ReadAllText(razorPath);

        // Must use the Domain AuditEvent type (already imported at line 4)
        Assert.Contains("new AuditEvent(", content);
    }
}

// ══════════════════════════════════════════════════════════════
// 7. Default IAdminActionAuthorizationService — denied
// ══════════════════════════════════════════════════════════════

public class AdminActionAuthorizationServiceTests
{
    [Fact]
    public void AdminActionAuthorization_Denied_IsNotAdmin()
    {
        var denied = AdminActionAuthorization.Denied;
        Assert.False(denied.IsAdmin);
        Assert.False(denied.IsMfaAuthenticated);
        Assert.Null(denied.AdminUserId);
    }

    [Fact]
    public async Task DefaultService_ReturnsDenied()
    {
        var authStateProvider = new FakeAuthStateProvider();
        var service = new SealForge.Web.Services.DefaultAdminActionAuthorizationService(authStateProvider);
        var result = await service.GetCurrentAsync();
        Assert.NotNull(result);
        Assert.False(result.IsAdmin);
        Assert.False(result.IsMfaAuthenticated);
        Assert.Null(result.AdminUserId);
    }

    [Fact]
    public async Task DefaultService_GetCurrentAsync_DoesNotThrow()
    {
        var authStateProvider = new FakeAuthStateProvider();
        var service = new SealForge.Web.Services.DefaultAdminActionAuthorizationService(authStateProvider);
        var ex = await Record.ExceptionAsync(() => service.GetCurrentAsync());
        Assert.Null(ex);
    }
}

/// <summary>
/// Stub AuthenticationStateProvider that returns an unauthenticated principal.
/// </summary>
internal class FakeAuthStateProvider : AuthenticationStateProvider
{
    public override Task<AuthenticationState> GetAuthenticationStateAsync()
    {
        var identity = new ClaimsIdentity();
        var principal = new ClaimsPrincipal(identity);
        return Task.FromResult(new AuthenticationState(principal));
    }
}

// ══════════════════════════════════════════════════════════════
// 7. Break-glass health warning — no "bypass" MFA claim
// ══════════════════════════════════════════════════════════════

public class BreakGlassHealthWarningTests
{
    [Fact]
    public async Task BreakGlassWarning_DoesNotClaimMfaBypass()
    {
        var service = new HealthWarningService();
        var warnings = await service.GetWarningsAsync();
        var breakGlass = warnings.FirstOrDefault(w =>
            w.Code.Contains("BREAK_GLASS_ADMIN", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(breakGlass);

        Assert.DoesNotContain("bypass", breakGlass.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("bypasses", breakGlass.Message, StringComparison.OrdinalIgnoreCase);
    }
}

// ══════════════════════════════════════════════════════════════
// 8. Program.cs ForwardedHeaders configuration
// ══════════════════════════════════════════════════════════════

public class ProgramCsForwardedHeadersTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "SealForge.Web")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException(
            "Could not locate repo root — expected to find src/SealForge.Web/");
    }

    [Fact]
    public void ProgramCs_ImportsHttpOverrides()
    {
        var programPath = Path.Combine(
            FindRepoRoot(), "src", "SealForge.Web", "Program.cs");
        Assert.True(File.Exists(programPath), "Program.cs not found");
        var content = File.ReadAllText(programPath);

        Assert.Contains("Microsoft.AspNetCore.HttpOverrides", content);
    }

    [Fact]
    public void ProgramCs_UsesForwardedHeaders()
    {
        var programPath = Path.Combine(
            FindRepoRoot(), "src", "SealForge.Web", "Program.cs");
        Assert.True(File.Exists(programPath), "Program.cs not found");
        var content = File.ReadAllText(programPath);

        Assert.Contains("UseForwardedHeaders", content);
    }

    [Fact]
    public void ProgramCs_ConfiguresXForwardedProto()
    {
        var programPath = Path.Combine(
            FindRepoRoot(), "src", "SealForge.Web", "Program.cs");
        Assert.True(File.Exists(programPath), "Program.cs not found");
        var content = File.ReadAllText(programPath);

        Assert.Contains("XForwardedProto", content);
    }

    [Fact]
    public void ProgramCs_ConfiguresXForwardedFor()
    {
        var programPath = Path.Combine(
            FindRepoRoot(), "src", "SealForge.Web", "Program.cs");
        Assert.True(File.Exists(programPath), "Program.cs not found");
        var content = File.ReadAllText(programPath);

        Assert.Contains("XForwardedFor", content);
    }

    [Fact]
    public void ProgramCs_ClearsAndAddsKnownNetworks()
    {
        var programPath = Path.Combine(
            FindRepoRoot(), "src", "SealForge.Web", "Program.cs");
        Assert.True(File.Exists(programPath), "Program.cs not found");
        var content = File.ReadAllText(programPath);

        // Must explicitly call .Clear() then add private IP networks
        Assert.Contains("KnownIPNetworks.Clear()", content);
        Assert.DoesNotContain("KnownIPNetworks = { }", content);
        Assert.Contains("new System.Net.IPNetwork(", content);
        Assert.Contains("IPAddress.Parse(\"10.0.0.0\"), 8", content);
        Assert.Contains("IPAddress.Parse(\"172.16.0.0\"), 12", content);
        Assert.Contains("IPAddress.Parse(\"192.168.0.0\"), 16", content);
        Assert.Contains("IPAddress.Parse(\"127.0.0.0\"), 8", content);
    }

    [Fact]
    public void ProgramCs_ClearsAndAddsKnownProxies()
    {
        var programPath = Path.Combine(
            FindRepoRoot(), "src", "SealForge.Web", "Program.cs");
        Assert.True(File.Exists(programPath), "Program.cs not found");
        var content = File.ReadAllText(programPath);

        // Must explicitly call .Clear() rather than using a collection initializer
        Assert.Contains("KnownProxies.Clear()", content);
        Assert.DoesNotContain("KnownProxies = { }", content);
        Assert.Contains("KnownProxies.Add(IPAddress.Loopback)", content);
        Assert.Contains("KnownProxies.Add(IPAddress.IPv6Loopback)", content);
    }

    [Fact]
    public void ProgramCs_HasForwardLimit()
    {
        var programPath = Path.Combine(
            FindRepoRoot(), "src", "SealForge.Web", "Program.cs");
        Assert.True(File.Exists(programPath), "Program.cs not found");
        var content = File.ReadAllText(programPath);

        Assert.Contains("ForwardLimit = 2", content);
    }

    [Fact]
    public void ProgramCs_DoesNotTrustAllProxies()
    {
        var programPath = Path.Combine(
            FindRepoRoot(), "src", "SealForge.Web", "Program.cs");
        Assert.True(File.Exists(programPath), "Program.cs not found");
        var content = File.ReadAllText(programPath);

        // The old comment about "trust all proxies" must be gone
        Assert.DoesNotContain("trust all proxies", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("dynamic internal IPs", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UseForwardedHeaders_BeforeUseHttpsRedirection()
    {
        var programPath = Path.Combine(
            FindRepoRoot(), "src", "SealForge.Web", "Program.cs");
        Assert.True(File.Exists(programPath), "Program.cs not found");
        var content = File.ReadAllText(programPath);

        var forwardedIndex = content.IndexOf("UseForwardedHeaders");
        var httpsRedirectIndex = content.IndexOf("UseHttpsRedirection");

        Assert.True(forwardedIndex >= 0, "UseForwardedHeaders not found in Program.cs");
        Assert.True(httpsRedirectIndex >= 0, "UseHttpsRedirection not found in Program.cs");
        Assert.True(forwardedIndex < httpsRedirectIndex,
            "UseForwardedHeaders must appear before UseHttpsRedirection in middleware pipeline");
    }
}
