namespace SealForge.Tests;

public sealed class AdminManagementUiContractTests
{
    [Fact]
    public void Program_RegistersAdminManagementServices()
    {
        var content = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "SealForge.Web", "Program.cs"));

        Assert.Contains("AddScoped<IUserManagementService, AdminUserManagementService>", content);
        Assert.Contains("AddScoped<ISigningAssignmentManagementService, AdminSigningAssignmentManagementService>", content);
        Assert.Contains("AddMemoryCache", content);
        Assert.Contains("AddSingleton<MfaReVerificationTicketStore>", content);
        Assert.Contains("ticketStore.MarkVerified(refreshedPrincipal, verifiedAt)", content);
        Assert.Contains("ticketStore.Remove(httpContext.User)", content);

        foreach (var pageName in new[] { "Users", "ApiClients", "SigningAssignments", "TokenReview" })
        {
            var page = ReadAdminPage(pageName);
            Assert.Contains("@inject IAdminActionAuthorizationService AdminAuth", page);
            Assert.Contains("<_MfaReVerificationModal", page);
        }
    }

    [Fact]
    public void UsersPage_UsesManagementServiceForEnableAndRoleMutations()
    {
        var content = ReadAdminPage("Users");

        Assert.Contains("@inject IUserManagementService UserManagementService", content);
        Assert.Contains("UserManagementService.SetEnabledAsync", content);
        Assert.Contains("UserManagementService.SetAdminRoleAsync", content);
        Assert.Contains("UserManagementService.CreateUserAsync", content);
        Assert.Contains("Create User", content);
        Assert.Contains("MudOverlay", content);
        Assert.Contains("Local authentication realm", content);
        Assert.DoesNotContain("CreateRealmIsLdap", content);
        Assert.Contains("Initial Password", content);
        Assert.Contains("IsAdmin", content);
        Assert.Contains("enroll MFA on first login", content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("fresh MFA", content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("EnsureFreshMfaAsync", content);
    }

    [Fact]
    public void SigningAssignmentsPage_ProvidesCreateAndUpdateManagementFlow()
    {
        var content = ReadAdminPage("SigningAssignments");

        Assert.Contains("@inject ISigningAssignmentManagementService AssignmentManagement", content);
        Assert.Contains("AssignmentManagement.CreateAsync", content);
        Assert.Contains("AssignmentManagement.UpdateAsync", content);
        Assert.Contains("SigningAssignmentChange", content);
        Assert.Contains("fresh MFA", content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("EnsureFreshMfaAsync", content);
    }

    private static string ReadAdminPage(string pageName) => File.ReadAllText(Path.Combine(
        FindRepoRoot(),
        "src",
        "SealForge.Web",
        "Components",
        "Pages",
        "Admin",
        pageName,
        "Index.razor"));

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "SealForge.sln")))
                return directory.FullName;
            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root.");
    }
}
