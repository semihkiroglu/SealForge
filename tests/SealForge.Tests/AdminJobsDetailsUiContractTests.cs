using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;
using SealForge.Web.Components.Pages;
using SealForge.Web.Components.Pages.Admin.Jobs;
using JobsPage = SealForge.Web.Components.Pages.Admin.Jobs.Index;
using SealForge.Web.Services;

namespace SealForge.Tests;

public sealed class AdminJobsDetailsUiContractTests
{
    [Fact]
    public async Task JobsPage_UsesAdminRowClickAndLoadsJobScopedDetails()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        var options = UiRenderTestHelpers.AddDatabase(context);
        var job = new SigningJob("job-admin-001", "sample.exe", ArtifactType.Exe);
        job.Enqueue();
        using (var db = new SealForgeDbContext(options))
        {
            db.SigningJobs.Add(job);
            db.SaveChanges();
        }

        var provider = context.Render<MudDialogProvider>();
        var cut = context.Render<JobsPage>();
        cut.WaitForAssertion(() => Assert.Contains("job-admin-001", cut.Markup));

        var row = cut.FindAll("tbody tr").Single(item => item.TextContent.Contains("job-admin-001", StringComparison.Ordinal));
        await row.ClickAsync(new MouseEventArgs());
        provider.WaitForAssertion(() => Assert.Contains("Signing job details", provider.Markup));
        Assert.Contains("job-admin-001", provider.Markup);
    }

    [Fact]
    public async Task JobDetailsDialog_RendersLayeredFailureStoryAndAuditTimeline()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        var job = CreateFailureJob();
        var provider = context.Render<MudDialogProvider>();
        var parameters = new DialogParameters<SigningJobDetailsDialog>
        {
            { component => component.Job, job },
            { component => component.JobEvents, job.Events },
            { component => component.AuditEvents, Array.Empty<AuditEvent>() },
            { component => component.ErrorCode, job.ErrorCode }
        };

        await context.Services.GetRequiredService<IDialogService>()
            .ShowAsync<SigningJobDetailsDialog>("Signing job details", parameters);
        provider.WaitForAssertion(() => Assert.Contains("Failure summary (L1)", provider.Markup));

        Assert.Contains("Error code", provider.Markup);
        Assert.Contains("Failure reason", provider.Markup);
        Assert.Contains("Diagnostic detail (L2)", provider.Markup);
        Assert.Contains("sanitized diagnostic detail", provider.Markup);
        Assert.Contains("Job events timeline", provider.Markup);
        Assert.Contains("SignFailed", provider.Markup);
        Assert.Contains("Audit records for this job", provider.Markup);
        Assert.Contains("Filtered by job ID", provider.Markup);
    }

    [Fact]
    public async Task FailureDetail_IsOnlyReferencedByAdminJobsSurface()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context);
        UiRenderTestHelpers.AddDatabase(context);
        context.Services.Add(ServiceDescriptor.Singleton<IArtifactStorage>(new UiArtifactStorage()));
        context.Services.Add(ServiceDescriptor.Singleton<IArtifactTypeDetector>(new UiArtifactTypeDetector()));
        context.Services.Add(ServiceDescriptor.Singleton<ITlsCertificateMetadataService>(new UiTlsCertificateMetadataService()));
        context.Services.Add(ServiceDescriptor.Singleton<IAuditService>(new UiAuditService()));
        context.Services.Add(ServiceDescriptor.Singleton<ILogger<Sign>>(NullLogger<Sign>.Instance));
        context.Services.Add(ServiceDescriptor.Singleton<ISigningPermissionAuthorizationService>(
            new UiSigningPermissionAuthorizationService()));
        context.Services.Add(ServiceDescriptor.Singleton<ISessionAuthorizationGuard>(new StubSessionAuthorizationGuard()));
        UiRenderTestHelpers.AddConfiguration(context);

        var requests = context.Render<Requests>();
        var sign = context.Render<Sign>();
        requests.WaitForAssertion(() => Assert.Contains("Requests", requests.Markup));
        sign.WaitForAssertion(() => Assert.Contains("Sign", sign.Markup));

        Assert.DoesNotContain("FailureDetail", requests.Markup);
        Assert.DoesNotContain("FailureDetail", sign.Markup);
    }

    private static SigningJob CreateFailureJob()
    {
        var job = new SigningJob("job-failure-001", "failed.exe", ArtifactType.Exe);
        job.Enqueue();
        job.StartProcessing();
        job.RecordSignFailure("Signing failed", "sanitized diagnostic detail", "SIGN_TOOL_FAILED");
        return job;
    }
}
