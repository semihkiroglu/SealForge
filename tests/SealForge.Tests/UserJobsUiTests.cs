using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;
using SealForge.Web.Components.Layout;
using SealForge.Web.Services;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using JobsPage = SealForge.Web.Components.Pages.Jobs;

namespace SealForge.Tests;

public sealed class UserJobsUiTests
{
    private static readonly Guid CurrentUserId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    [Fact]
    public async Task Navigation_ReplacesSignAndRequestsWithOneUserJobsLink_WithoutChangingAdminJobs()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        var cut = context.Render<NavMenu>();

        Assert.Single(cut.FindAll("a[href='/jobs']"));
        Assert.Empty(cut.FindAll("a[href='/sign'], a[href='/requests']"));
        Assert.Equal("Jobs", cut.Find("a[href='/jobs']").TextContent.Trim());
        Assert.Single(cut.FindAll("a[href='/admin/jobs']"));
    }

    [Fact]
    public void JobsPage_HasOneInteractiveJobsRoute()
    {
        var routes = typeof(JobsPage).GetCustomAttributes(typeof(RouteAttribute), false)
            .Cast<RouteAttribute>().Select(route => route.Template).ToArray();
        Assert.Equal(new[] { "/jobs" }, routes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task JobsPage_ListsOnlyCurrentUsersInteractiveJobs_EvenForAnAdministrator(bool isAdmin)
    {
        await using var context = CreateContext(isAdmin, out var options);
        using (var db = new SealForgeDbContext(options))
        {
            db.SigningJobs.AddRange(
                CreateJob("own-job", "my-installer.exe", CurrentUserId),
                CreateJob("foreign-job", "other-user.exe", Guid.NewGuid()),
                CreateJob("unowned-job", "legacy-unowned.exe", null));
            db.SaveChanges();
        }

        var cut = context.Render<JobsPage>();
        cut.WaitForAssertion(() => Assert.Contains("my-installer.exe", cut.Find("[data-testid='user-jobs-table']").TextContent));
        Assert.DoesNotContain("other-user.exe", cut.Markup);
        Assert.DoesNotContain("legacy-unowned.exe", cut.Markup);
        Assert.Single(cut.FindAll("[data-testid='user-job-details']"));
        Assert.Empty(cut.FindAll("[data-testid='signing-request-dialog']"));
    }

    [Fact]
    public async Task JobsPage_FiltersItsOwnList_AndClearsFilters()
    {
        await using var context = CreateContext(false, out var options);
        using (var db = new SealForgeDbContext(options))
        {
            var failed = CreateJob("failed-job", "failed-library.dll", CurrentUserId);
            failed.StartProcessing();
            failed.RecordSignFailure("Test signing failure");
            db.SigningJobs.AddRange(CreateJob("queued-job", "queued-installer.exe", CurrentUserId), failed);
            db.SaveChanges();
        }
        var cut = context.Render<JobsPage>();
        cut.WaitForAssertion(() => Assert.Contains("queued-installer.exe", cut.Markup));
        Assert.Empty(cut.FindAll("[data-testid='user-jobs-filter-bar']"));
        await cut.Find("[data-testid='user-jobs-filter-toggle']").ClickAsync(new MouseEventArgs());
        Assert.Single(cut.FindAll("[data-testid='user-jobs-filter-bar']"));
        var search = cut.FindComponents<MudTextField<string>>().Single(input => input.Instance.Label == "Search");
        await cut.InvokeAsync(() => search.Instance.ValueChanged.InvokeAsync("failed-library"));
        cut.WaitForAssertion(() => Assert.DoesNotContain("queued-installer.exe", cut.Find("[data-testid='user-jobs-table']").TextContent));
        Assert.Contains("failed-library.dll", cut.Markup);
        await cut.Find("[data-testid='user-jobs-filter-clear']").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Contains("queued-installer.exe", cut.Markup));
    }

    [Fact]
    public async Task JobsPage_DetailsAreReadFromTheOwnerScopedJob_WithoutAdminDiagnostics()
    {
        await using var context = CreateContext(false, out var options);
        var job = CreateJob("failed-job", "failed-library.dll", CurrentUserId);
        job.StartProcessing();
        job.RecordSignFailure("Safe failure reason", "Admin-only diagnostic detail", "SIGN_TOOL_FAILED");
        using (var db = new SealForgeDbContext(options))
        {
            db.SigningJobs.Add(job);
            db.SaveChanges();
        }
        var cut = context.Render<JobsPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='user-job-details']")));
        await cut.Find("[data-testid='user-job-details']").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='signing-result-dialog']")));
        var dialog = cut.Find("[data-testid='signing-result-dialog']").TextContent;
        Assert.Contains("failed-library.dll", dialog);
        Assert.Contains("Safe failure reason", dialog);
        Assert.DoesNotContain("Admin-only diagnostic detail", cut.Markup);
    }

    [Fact]
    public async Task JobsPage_RefreshesJobStatusWithoutReopeningTheCreationModal()
    {
        await using var context = CreateContext(false, out var options);
        var job = CreateJob("queued-job", "queued-installer.exe", CurrentUserId);
        using (var db = new SealForgeDbContext(options))
        {
            db.SigningJobs.Add(job);
            db.SaveChanges();
        }
        var cut = context.Render<JobsPage>();
        cut.WaitForAssertion(() => Assert.Contains("Queued", cut.Find("[data-testid='user-jobs-table']").TextContent));
        using (var db = new SealForgeDbContext(options))
        {
            (await db.SigningJobs.SingleAsync()).StartProcessing();
            await db.SaveChangesAsync();
        }
        context.Services.GetRequiredService<ManualPagePollingTimerFactory>().TickAll();
        cut.WaitForAssertion(() => Assert.Contains("Processing", cut.Find("[data-testid='user-jobs-table']").TextContent));
        Assert.Empty(cut.FindAll("[data-testid='signing-request-dialog']"));
    }

    [Fact]
    public async Task JobsPage_MissingUserIdentityNeverExposesUnownedHistoricalJobs()
    {
        await using var context = CreateContext(false, out var options, missingIdentity: true);
        using (var db = new SealForgeDbContext(options))
        {
            db.SigningJobs.Add(CreateJob("unowned-job", "unowned-secret.exe", null));
            db.SaveChanges();
        }
        var cut = context.Render<JobsPage>();
        cut.WaitForAssertion(() => Assert.Contains("Jobs", cut.Markup));
        Assert.DoesNotContain("unowned-secret.exe", cut.Markup);
    }

    [Fact]
    public async Task JobsPage_DetailsRecheckOwnershipAfterTheListWasRendered()
    {
        await using var context = CreateContext(false, out var options);
        var job = CreateJob("owner-snapshot", "owner-snapshot.exe", CurrentUserId);
        using (var db = new SealForgeDbContext(options))
        {
            db.SigningJobs.Add(job);
            db.SaveChanges();
        }
        var cut = context.Render<JobsPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='user-job-details']")));
        using (var db = new SealForgeDbContext(options))
        {
            // Simulate stale UI data without going through the immutable domain API.
            db.Entry(db.SigningJobs.Single()).Property(item => item.UserId).CurrentValue = Guid.NewGuid();
            db.SaveChanges();
        }
        await cut.Find("[data-testid='user-job-details']").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Contains("This job is no longer available", cut.Markup));
        Assert.Empty(cut.FindAll("[data-testid='signing-result-dialog']"));
        Assert.DoesNotContain("owner-snapshot.exe", cut.Markup);
    }

    [Fact]
    public async Task JobsPage_SubmitClosesTheModalAfterQueueing_WithoutWaitingForAWorker()
    {
        await using var context = CreateContext(false, out var options);
        using (var db = new SealForgeDbContext(options))
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=UI signing fixture", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.3") }, true));
            using var publicCertificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
            var token = new RegisteredToken(42, "/usr/lib/pkcs11/ui-fixture.so", "UI token", "UI-001", "Test vendor");
            var certificate = new TokenCertificate(token.Id, "UI certificate", publicCertificate.RawData, "aabb");
            var permission = new SigningAssignment("UI permission");
            permission.Configure("UI permission", CurrentUserId, null, certificate.Id, true);
            db.RegisteredTokens.Add(token);
            db.TokenCertificates.Add(certificate);
            db.SigningAssignments.Add(permission);
            db.SaveChanges();
            context.Services.AddSingleton<ISigningPermissionAuthorizationService>(new UiSigningPermissionAuthorizationService
            {
                Decision = new SigningPermissionDecision(permission, certificate)
            });
        }
        var cut = context.Render<JobsPage>();
        await cut.Find("[data-testid='signing-request-new']").ClickAsync(new MouseEventArgs());
        var permissionSelect = cut.FindComponents<MudSelect<Guid?>>()
            .Single(select => select.Instance.Label == "Signing Permission");
        using (var db = new SealForgeDbContext(options))
            await cut.InvokeAsync(() => permissionSelect.Instance.ValueChanged.InvokeAsync((Guid?)db.SigningAssignments.Single().Id));
        var upload = cut.FindComponent<MudFileUpload<IBrowserFile>>();
        await cut.InvokeAsync(() => upload.Instance.FilesChanged.InvokeAsync(new BrowserFile()));
        Assert.False(cut.Find("[data-testid='signing-request-submit']").HasAttribute("disabled"));
        await cut.Find("[data-testid='signing-request-submit']").ClickAsync(new MouseEventArgs()).WaitAsync(TimeSpan.FromSeconds(5));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid='signing-request-dialog']")));
        Assert.Contains("new-installer.exe", cut.Find("[data-testid='user-jobs-table']").TextContent);
        using (var db = new SealForgeDbContext(options))
        {
            var queued = Assert.Single(db.SigningJobs);
            Assert.Equal(SigningJobStatus.Queued, queued.Status);
            Assert.Equal(CurrentUserId, queued.UserId);
            Assert.Null(queued.ApiClientId);
            Assert.NotNull(queued.SigningAssignmentId);
        }
    }

    private sealed class BrowserFile : IBrowserFile
    {
        public string Name => "new-installer.exe";
        public DateTimeOffset LastModified => DateTimeOffset.UtcNow;
        public long Size => 2;
        public string ContentType => "application/octet-stream";
        public Stream OpenReadStream(long maxAllowedSize = 512000, CancellationToken cancellationToken = default)
            => new MemoryStream([0x4d, 0x5a]);
    }

    private static BunitContext CreateContext(bool isAdmin, out DbContextOptions<SealForgeDbContext> options, bool missingIdentity = false)
    {
        var context = UiRenderTestHelpers.CreateContext();
        var auth = UiRenderTestHelpers.SetUser(context, isAdmin: isAdmin, userId: CurrentUserId);
        if (missingIdentity)
            auth.SetClaims(new Claim(ClaimTypes.Name, "Unresolved user"));
        options = UiRenderTestHelpers.AddDatabase(context);
        UiRenderTestHelpers.AddConfiguration(context);
        context.Services.AddLogging();
        context.Services.AddSingleton<IArtifactStorage>(new UiArtifactStorage());
        context.Services.AddSingleton<IArtifactTypeDetector>(new UiArtifactTypeDetector());
        context.Services.AddSingleton<ITlsCertificateMetadataService>(new UiTlsCertificateMetadataService());
        context.Services.AddSingleton<IAuditService>(new UiAuditService());
        context.Services.AddSingleton<ISigningPermissionAuthorizationService>(new UiSigningPermissionAuthorizationService());
        context.Services.AddSingleton<ISessionAuthorizationGuard>(new StubSessionAuthorizationGuard());
        return context;
    }

    private static SigningJob CreateJob(string externalId, string fileName, Guid? userId)
    {
        var job = new SigningJob(externalId, fileName, ArtifactType.Exe);
        if (userId.HasValue)
            job.AssignToUser(userId.Value);
        job.Enqueue();
        return job;
    }
}
