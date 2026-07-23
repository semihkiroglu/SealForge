using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SealForge.Application.Dtos;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;
using SealForge.Infrastructure.Security;
using SealForge.Web.Auth;
using Testcontainers.PostgreSql;

namespace SealForge.Tests;

public class ReadyForDownloadE2ETests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container;
    private WebApplicationFactory<Program> _factory = null!;
    private string _plaintextKey = null!;
    private string _tempDir = null!;
    private static readonly byte[] _artifactBytes = { 0x4D, 0x5A, 0x90, 0x00 };

    public ReadyForDownloadE2ETests()
    {
        _container = PostgreSqlFixture.CreateContainer();
    }

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        var cs = _container.GetConnectionString();
        var dbOptions = new DbContextOptionsBuilder<SealForgeDbContext>().UseNpgsql(cs).Options;
        _plaintextKey = "sf_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var prefix = _plaintextKey[..10];
        var hash = new ApiKeyHasher().Hash(_plaintextKey);
        _tempDir = Path.Combine(Path.GetTempPath(), "sf_e2e_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        var e2eStorage = new E2EArtifactStorage(_tempDir);

        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureServices(services =>
                {
                    foreach (var t in new[] { typeof(SealForgeDbContext), typeof(DbContextOptions<SealForgeDbContext>), typeof(DbContextOptions) })
                    {
                        var r = services.SingleOrDefault(d => d.ServiceType == t);
                        if (r != null) services.Remove(r);
                    }
                    services.AddScoped<SealForgeDbContext>(_ => new SealForgeDbContext(dbOptions));
                    var rateDesc = services.SingleOrDefault(d => d.ServiceType == typeof(IApiClientRateLimiter));
                    if (rateDesc != null) services.Remove(rateDesc);
                    services.AddSingleton<IApiClientRateLimiter>(new TestPermissiveRateLimiter());
                    var tlsDesc = services.SingleOrDefault(d => d.ServiceType == typeof(ITlsCertificateMetadataService));
                    if (tlsDesc != null) services.Remove(tlsDesc);
                    services.AddSingleton<ITlsCertificateMetadataService>(new TestTlsCertificateMetadataService());
                    services.Configure<AuthenticationOptions>(options => options.DefaultForbidScheme = AuthConstants.ApiKeyScheme);
                    var storageDesc = services.SingleOrDefault(d => d.ServiceType == typeof(IArtifactStorage));
                    if (storageDesc != null) services.Remove(storageDesc);
                    services.AddSingleton<IArtifactStorage>(e2eStorage);
                    var detectorDesc = services.SingleOrDefault(d => d.ServiceType == typeof(IArtifactTypeDetector));
                    if (detectorDesc != null) services.Remove(detectorDesc);
                    services.AddSingleton<IArtifactTypeDetector>(new TestArtifactTypeDetector());
                    var retentionHosted = services.Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType?.Name.Contains("ArtifactRetentionService") == true).ToList();
                    foreach (var desc in retentionHosted) services.Remove(desc);
                });
            });

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            db.Database.EnsureCreated();
            db.ApiClients.Add(new ApiClient("e2e-test-client", prefix, hash));
            db.SaveChanges();
        }
    }

    public async Task DisposeAsync()
    {
        _factory?.Dispose();
        await _container.DisposeAsync();
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
    }

    private HttpClient CreateAuthClient()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _plaintextKey);
        return client;
    }

    private MultipartFormDataContent CreateMultipart(string fileName = "test.exe", string? correlationId = null)
    {
        var ac = new ByteArrayContent(_artifactBytes);
        ac.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var form = new MultipartFormDataContent();
        form.Add(ac, "artifact", fileName);
        if (correlationId != null) form.Add(new StringContent(correlationId), "clientCorrelationId");
        return form;
    }

    private async Task<Guid> SubmitAndGetId(HttpClient client, string? correlationId = null)
    {
        var r = await client.PostAsync("/api/v1/signing-jobs", CreateMultipart("test.exe", correlationId));
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        var body = await r.Content.ReadFromJsonAsync<SigningJobStatusResponse>();
        Assert.NotNull(body);
        return body.JobId;
    }

    private async Task SimulatePipeline(Guid jobId, string outputRef)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
        var job = await db.SigningJobs.FindAsync(jobId);
        Assert.NotNull(job);
        if (job.Status == SigningJobStatus.Queued) job.StartProcessing();
        if (job.Status == SigningJobStatus.Processing)
        {
            typeof(SigningJob).GetField("_signSucceeded", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(job, true);
            typeof(SigningJob).GetField("_timestampSucceeded", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(job, true);
            typeof(SigningJob).GetField("_verifySucceeded", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(job, true);
            job.RecordSignSuccess();
            job.RecordTimestampSuccess();
            job.RecordVerifySuccess();
            job.MarkReadyForDownload(outputRef);
        }
        await db.SaveChangesAsync();
    }

    private async Task<string> StoreFakeOutput(string fileName = "signed.exe")
    {
        var storage = (E2EArtifactStorage)_factory.Services.GetRequiredService<IArtifactStorage>();
        var bytes = "SIGNED_BY_FAKE_PROVIDER_"u8.ToArray();
        await using var ms = new MemoryStream(bytes);
        return await storage.StoreStreamAsync(ms, "output", fileName);
    }

    [Fact]
    public async Task E2E_Submit_Pipeline_ReadyForDownload_DownloadSucceeds()
    {
        var client = CreateAuthClient();
        var corrId = "e2e-" + Guid.NewGuid().ToString("N")[..8];
        var submitResp = await client.PostAsync("/api/v1/signing-jobs", CreateMultipart("test.exe", corrId));
        Assert.Equal(HttpStatusCode.Created, submitResp.StatusCode);
        var submitBody = await submitResp.Content.ReadFromJsonAsync<SigningJobStatusResponse>();
        var jobId = submitBody!.JobId;
        Assert.Equal("Queued", submitBody.Status);

        var s1 = await client.GetAsync($"/api/v1/signing-jobs/{jobId}");
        Assert.Equal("Queued", (await s1.Content.ReadFromJsonAsync<SigningJobStatusResponse>())!.Status);

        var outputRef = await StoreFakeOutput("test_signed.exe");
        await SimulatePipeline(jobId, outputRef);

        var s2 = await client.GetAsync($"/api/v1/signing-jobs/{jobId}");
        var b2 = await s2.Content.ReadFromJsonAsync<SigningJobStatusResponse>();
        Assert.Equal("ReadyForDownload", b2!.Status);
        Assert.NotNull(b2.CompletedAt);

        var dl = await client.GetAsync($"/api/v1/signing-jobs/{jobId}/download");
        Assert.Equal(HttpStatusCode.OK, dl.StatusCode);
        Assert.Equal("application/octet-stream", dl.Content.Headers.ContentType?.MediaType);
        Assert.Equal("test.exe", dl.Content.Headers.ContentDisposition?.FileName);
        var bytes = await dl.Content.ReadAsByteArrayAsync();
        Assert.Equal("SIGNED_BY_FAKE_PROVIDER_", Encoding.UTF8.GetString(bytes));

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
        Assert.Contains(db.AccessEvents, e => e.EventType == AuditEventTypes.JobSubmit && e.Outcome == AuditOutcomes.Success && e.JobId == jobId);
        Assert.Contains(db.AccessEvents, e => e.EventType == AuditEventTypes.ArtifactDownload && e.Outcome == AuditOutcomes.Success && e.JobId == jobId);
    }

    [Fact]
    public async Task JobEventLifecycle_FullFlow_AllExpectedEvents()
    {
        var client = CreateAuthClient();
        var jobId = await SubmitAndGetId(client);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            var job = await db.SigningJobs.FindAsync(jobId);
            Assert.Contains(job!.Events, e => e.EventType == "Enqueued");
        }
        var outputRef = await StoreFakeOutput();
        await SimulatePipeline(jobId, outputRef);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            var job = await db.SigningJobs.FindAsync(jobId);
            var types = job!.Events.OrderBy(e => e.OccurredAt).Select(e => e.EventType).ToList();
            Assert.Contains("Enqueued", types);
            Assert.Contains("ProcessingStarted", types);
            Assert.Contains("Signed", types);
            Assert.Contains("Timestamped", types);
            Assert.Contains("Verified", types);
            Assert.Contains("ReadyForDownload", types);
        }
        await client.GetAsync($"/api/v1/signing-jobs/{jobId}/download");
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            var job = await db.SigningJobs.FindAsync(jobId);
            Assert.Contains(job!.Events, e => e.EventType == "Downloaded");
        }
    }

    [Fact]
    public async Task Download_QueuedJob_ReturnsForbidden()
    {
        var client = CreateAuthClient();
        var jobId = await SubmitAndGetId(client);
        var r = await client.GetAsync($"/api/v1/signing-jobs/{jobId}/download");
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
    }

    [Fact]
    public async Task Download_FailedJob_ReturnsForbidden()
    {
        var client = CreateAuthClient();
        var jobId = await SubmitAndGetId(client);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            var job = await db.SigningJobs.FindAsync(jobId);
            job!.StartProcessing();
            job.RecordSignFailure("Test failure");
            await db.SaveChangesAsync();
        }
        var r = await client.GetAsync($"/api/v1/signing-jobs/{jobId}/download");
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
    }

    [Fact]
    public async Task Download_AfterReadyForDownload_ReturnsFileContent()
    {
        var client = CreateAuthClient();
        var jobId = await SubmitAndGetId(client);
        var outputRef = await StoreFakeOutput("my_signed.exe");
        await SimulatePipeline(jobId, outputRef);
        var dl = await client.GetAsync($"/api/v1/signing-jobs/{jobId}/download");
        Assert.Equal(HttpStatusCode.OK, dl.StatusCode);
        Assert.Equal("test.exe", dl.Content.Headers.ContentDisposition?.FileName);
        var bytes = await dl.Content.ReadAsByteArrayAsync();
        Assert.Equal("SIGNED_BY_FAKE_PROVIDER_", Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public async Task Download_SetsDownloadedAtAndExpiry()
    {
        var client = CreateAuthClient();
        var jobId = await SubmitAndGetId(client);
        var outputRef = await StoreFakeOutput();
        await SimulatePipeline(jobId, outputRef);
        await client.GetAsync($"/api/v1/signing-jobs/{jobId}/download");
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
        var job = await db.SigningJobs.FindAsync(jobId);
        Assert.NotNull(job!.DownloadedAt);
        Assert.NotNull(job!.ArtifactExpiresAt);
    }

    [Fact]
    public async Task Download_StillDownloadableAfterFirst()
    {
        var client = CreateAuthClient();
        var jobId = await SubmitAndGetId(client);
        var outputRef = await StoreFakeOutput();
        await SimulatePipeline(jobId, outputRef);
        await client.GetAsync($"/api/v1/signing-jobs/{jobId}/download");
        var r2 = await client.GetAsync($"/api/v1/signing-jobs/{jobId}/download");
        Assert.Equal(HttpStatusCode.OK, r2.StatusCode);
    }

    [Fact]
    public async Task Download_UnknownJob_ReturnsNotFound()
    {
        var client = CreateAuthClient();
        var r = await client.GetAsync($"/api/v1/signing-jobs/{Guid.NewGuid()}/download");
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
    }

    [Fact]
    public async Task Download_NoApiKey_ReturnsUnauthorized()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var r = await client.GetAsync($"/api/v1/signing-jobs/{Guid.NewGuid()}/download");
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
    }

    [Fact]
    public async Task Status_UnknownJob_ReturnsNotFound()
    {
        var client = CreateAuthClient();
        var r = await client.GetAsync($"/api/v1/signing-jobs/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
    }

    [Fact]
    public async Task Status_FailureReasonShownWhenFailed()
    {
        var client = CreateAuthClient();
        var jobId = await SubmitAndGetId(client);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            var job = await db.SigningJobs.FindAsync(jobId);
            job!.StartProcessing();
            job.RecordSignFailure("Malware detected");
            await db.SaveChangesAsync();
        }
        var s = await client.GetAsync($"/api/v1/signing-jobs/{jobId}");
        var b = await s.Content.ReadFromJsonAsync<SigningJobStatusResponse>();
        Assert.Equal("Failed", b!.Status);
        Assert.Contains("Malware detected", b.FailureReason);
    }

    [Fact]
    public async Task ClientPollsUntilReadyThenDownloads()
    {
        var client = CreateAuthClient();
        var jobId = await SubmitAndGetId(client);
        Assert.Equal("Queued", (await (await client.GetAsync($"/api/v1/signing-jobs/{jobId}")).Content.ReadFromJsonAsync<SigningJobStatusResponse>())!.Status);
        var outputRef = await StoreFakeOutput();
        await SimulatePipeline(jobId, outputRef);
        Assert.Equal("ReadyForDownload", (await (await client.GetAsync($"/api/v1/signing-jobs/{jobId}")).Content.ReadFromJsonAsync<SigningJobStatusResponse>())!.Status);
        var dl = await client.GetAsync($"/api/v1/signing-jobs/{jobId}/download");
        Assert.Equal(HttpStatusCode.OK, dl.StatusCode);
    }
}

internal class E2EArtifactStorage : IArtifactStorage
{
    private readonly string _baseDir;
    private readonly Dictionary<string, byte[]> _store = new();
    private int _counter;

    public E2EArtifactStorage(string baseDir) { _baseDir = baseDir; Directory.CreateDirectory(baseDir); }

    public Task<string> StoreInputAsync(Stream stream, string fileName, CancellationToken ct = default)
    {
        var refId = $"input/e2e-ref-{Interlocked.Increment(ref _counter):000}_{fileName}";
        var targetPath = Path.Combine(_baseDir, refId);
        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
        using (var fs = File.Create(targetPath)) stream.CopyTo(fs);
        return Task.FromResult(refId);
    }

    public Task<string> PrepareForProcessingAsync(string artifactReference, CancellationToken ct = default)
    {
        var path = Path.Combine(_baseDir, artifactReference);
        if (!File.Exists(path)) throw new FileNotFoundException($"Artifact {artifactReference} not found");
        return Task.FromResult(path);
    }

    public Task<string> StoreAsync(string sourcePath, string category, CancellationToken ct = default)
    {
        var refId = $"{category}/e2e-store-{Interlocked.Increment(ref _counter):000}";
        _store[refId] = File.ReadAllBytes(sourcePath);
        return Task.FromResult(refId);
    }

    public async Task<string> StoreStreamAsync(Stream stream, string category, string fileName)
    {
        var refId = $"{category}/e2e-{Interlocked.Increment(ref _counter):000}_{fileName}";
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms);
        _store[refId] = ms.ToArray();
        return refId;
    }

    public Task<Stream> RetrieveAsync(string artifactReference, CancellationToken ct = default)
    {
        if (_store.TryGetValue(artifactReference, out var bytes))
            return Task.FromResult<Stream>(new MemoryStream(bytes));
        throw new InvalidOperationException($"Artifact {artifactReference} not found. Keys: {string.Join(", ", _store.Keys)}");
    }

    public Task DeleteAsync(string artifactReference, CancellationToken ct = default) { _store.Remove(artifactReference); return Task.CompletedTask; }
    public Task DeleteInputAsync(string inputPath, CancellationToken ct = default) { if (File.Exists(inputPath)) File.Delete(inputPath); return Task.CompletedTask; }
    public Task<long> GetAvailableFreeSpaceAsync(CancellationToken ct = default) => Task.FromResult(long.MaxValue);
}
