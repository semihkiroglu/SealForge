namespace SealForge.Tests;

public sealed class RequiredFormMarkerUiContractTests
{
    [Fact]
    public void RequiredFieldsHaveOneMarkerAndOptionalFieldsStayUnmarked()
    {
        var login = ReadPage("Login.razor");
        Assert.Contains("Label=\"Authentication realm\"", login);
        Assert.Contains("Label=\"Username\"", login);
        Assert.Contains("Label=\"Password\"", login);
        Assert.DoesNotContain("Label=\"Authentication realm *\"", login);
        Assert.DoesNotContain("Label=\"Username *\"", login);
        Assert.DoesNotContain("Label=\"Password *\"", login);
        Assert.Contains("Label=\"Recovery Code *\"", login);
        Assert.Contains("Label=\"Username\" Variant=\"Variant.Outlined\"", login);
        Assert.Contains("Label=\"Password\" Variant=\"Variant.Outlined\"", login);
        Assert.Contains("Required=\"true\"", login);

        Assert.Contains("Label=\"TOTP Code *\"", ReadPage("Shared", "MfaTotpCodeInput.razor"));

        var passwordReset = ReadPage("PasswordReset.razor");
        Assert.Contains("Label=\"Reset Code *\"", passwordReset);
        Assert.Contains("Label=\"New Password *\"", passwordReset);
        Assert.Contains("Label=\"Confirm New Password *\"", passwordReset);

        var profile = ReadPage("Profile.razor");
        Assert.Contains("Label=\"Current password *\"", profile);
        Assert.Contains("Label=\"New password *\"", profile);
        Assert.Contains("Label=\"Confirm new password *\"", profile);

        var users = ReadPage("Admin", "Users", "Index.razor");
        Assert.Contains("Label=\"Authentication Realm *\"", users);
        Assert.Contains("Label=\"Username\"", users);
        Assert.Contains("Label=\"Display Name\"", users);
        Assert.DoesNotContain("Label=\"Username *\"", users);
        Assert.DoesNotContain("Label=\"Display Name *\"", users);
        Assert.Contains("Required=\"true\" RequiredError=\"Username is required.\"", users);
        Assert.Contains("Required=\"true\" RequiredError=\"Display name is required.\"", users);
        Assert.Contains("Label=\"Confirm Password *\"", users);
        Assert.DoesNotContain("Label=\"Initial Password *\"", users);

        var clients = ReadPage("Admin", "ApiClients", "Index.razor");
        Assert.Contains("Label=\"Name *\"", clients);
        Assert.Contains("Label=\"Owner\" Required=\"true\"", clients);
        Assert.DoesNotContain("Label=\"Owner *\"", clients);
        Assert.DoesNotContain("Label=\"Expiry (optional) *\"", clients);
        Assert.DoesNotContain("IP Allowlist (semicolon-separated, optional) *", clients);

        var ldap = ReadPage("Admin", "LdapRealms", "Index.razor");
        Assert.Contains("Label=\"Name *\"", ldap);
        Assert.Contains("Label=\"LDAP Server *\"", ldap);
        Assert.Contains("Label=\"Port *\"", ldap);
        Assert.Contains("Label=\"Base DN *\"", ldap);
        Assert.Contains("Label=\"@CreateBindDnLabel\"", ldap);
        Assert.Contains("Label=\"@CreateBindSecretLabel\"", ldap);
        Assert.Contains("Label=\"@EditBindDnLabel\"", ldap);
        Assert.Contains("Label=\"@EditBindSecretLabel\"", ldap);
        Assert.Contains("Label=\"Username *\"", ldap);
        Assert.Contains("Label=\"Password *\"", ldap);
        Assert.Contains("Search Filter\"", ldap);

        var permissions = ReadPage("Admin", "SigningAssignments", "Index.razor");
        Assert.Contains("Label=\"User or client *\"", permissions);
        Assert.Contains("Label=\"Certificate\" Required=\"true\"", permissions);
        Assert.DoesNotContain("Label=\"Certificate *\"", permissions);

        var jobs = ReadPage("Jobs.razor");
        Assert.Contains("Label=\"Signing Permission\" Required=\"true\"", jobs);
        Assert.DoesNotContain("Label=\"Signing Permission *\"", jobs);
        Assert.Contains("id=\"job-artifact-label\"", jobs);
        Assert.Contains(">Artifact *</MudText>", jobs);
        // The upload queue is the single file list; MudFileUpload must not also
        // render its default chip list with its own remove control.
        Assert.Contains("<SelectedTemplate>", jobs);

        var tokens = ReadPage("Admin", "Tokens", "Index.razor");
        Assert.Contains("Label=\"Confirmation Phrase *\"", tokens);
        Assert.Contains("Label=\"Token PIN *\"", tokens);
        Assert.Contains("Label=\"Replacement token PIN\"", tokens);
        Assert.Contains("Label=\"Timestamp authority URL *\"", tokens);
        Assert.DoesNotContain("HelperText=\"Absolute HTTP(S) URL; leave blank to block signing.\"", tokens);
        Assert.DoesNotContain("Label=\"Replacement token PIN (optional)\"", tokens);
        Assert.DoesNotContain("Optional. Leave empty to keep the current PIN provisioning state unchanged.", tokens);
    }

    private static string ReadPage(params string[] pathParts)
    {
        var componentPath = pathParts[0] == "Shared"
            ? Path.Combine(pathParts)
            : Path.Combine("Pages", Path.Combine(pathParts));
        var path = Path.Combine(
            FindRepositoryRoot(),
            "src",
            "SealForge.Web",
            "Components",
            componentPath);
        return File.ReadAllText(path);
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "SealForge.sln")))
                return directory.FullName;

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root.");
    }
}
