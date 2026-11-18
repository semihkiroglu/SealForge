namespace SealForge.Tests;

/// <summary>
/// The app shell must load its static assets through the fingerprinted
/// <c>@Assets</c> manifest so a deploy invalidates browser caches, and must not
/// pull fonts from a third-party host.
/// </summary>
public class BrandingUiContractTests
{
    private static readonly string WebProjectDir = FindWebProjectDir();

    [Fact]
    public void AppShell_UsesFingerprintedAppAssetsAndNoExternalFont()
    {
        var app = ReadWebFile("Components/App.razor");

        Assert.Contains("@Assets[\"app.css\"]", app);
        Assert.Contains("@Assets[\"favicon.svg\"]", app);
        Assert.Contains("@Assets[\"favicon.png\"]", app);
        Assert.Contains("@Assets[\"favicon.ico\"]", app);
        Assert.Contains("@Assets[\"apple-touch-icon.png\"]", app);
        Assert.DoesNotContain("fonts.googleapis.com", app);
    }

    private static string ReadWebFile(string relativePath)
    {
        var path = Path.Combine(WebProjectDir, relativePath);
        Assert.True(File.Exists(path), $"Expected file not found: {path}");
        return File.ReadAllText(path);
    }

    private static string FindWebProjectDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "SealForge.Web");
            if (Directory.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate src/SealForge.Web/");
    }
}
