using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Mime;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SealForge.Application.Dtos;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;
using SealForge.Infrastructure.Security;
using SealForge.Web.Auth;

namespace SealForge.Tests;

/// <summary>
/// Integration tests exercising the REST API through the real HTTP pipeline,
/// using WebApplicationFactory{Program} with InMemory EF Core database.
/// </summary>
public class ApiIntegrationTests : IDisposable
{
    private readonly WebApplicationFactory<Program> _factory;
    private readonly string _plaintextKey;
    private readonly string _tempDir;
    private static readonly InMemoryDatabaseRoot _dbRoot = new();

    public ApiIntegrationTests()
    {
        // Generate a unique database name per test class instance.
        var dbName = Guid.NewGuid().ToString("N");

        // Create shared InMemory options so seed data is visible to
        // both the seed scope and the request pipeline scope.
        var inMemoryOptions = new DbContextOptionsBuilder<SealForgeDbContext>()
            .UseInMemoryDatabase(dbName, _dbRoot)
            .Options;

        // Generate the API key BEFORE building the factory
        _plaintextKey = "sf_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var prefix = _plaintextKey[..10];
        // Use production ApiKeyHasher (HMACSHA256 with production salt) so the
        // handler's validation matches. TestApiKeyHasher uses a different salt.
        var hasher = new ApiKeyHasher();
        var hash = hasher.Hash(_plaintextKey);

        // Create a temp directory for artifact storage
        _tempDir = Path.Combine(Path.GetTempPath(), "sf_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);

        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureServices(services =>
                {
                    // Replace SealForgeDbContext with InMemory-backed instance.
                    // This bypasses the Npgsql AddDbContext registration and
                    // avoids multi-provider conflicts.
                    services.AddScoped<SealForgeDbContext>(_ =>
                        new SealForgeDbContext(inMemoryOptions));

                    // Override rate limiter to permissive values
                    var rateDesc = services.SingleOrDefault(
                        d => d.ServiceType == typeof(IApiClientRateLimiter));
                    if (rateDesc != null)
                        services.Remove(rateDesc);
                    services.AddSingleton<IApiClientRateLimiter>(
                        new TestPermissiveRateLimiter());

                    // Override TLS certificate metadata service to allow submission
                    var tlsDesc = services.SingleOrDefault(
                        d => d.ServiceType == typeof(ITlsCertificateMetadataService));
                    if (tlsDesc != null)
                        services.Remove(tlsDesc);
                    services.AddSingleton<ITlsCertificateMetadataService>(
                        new TestTlsCertificateMetadataService());

                    // Ensure Results.Forbid() uses the ApiKey scheme (not Cookie redirect)
                    services.Configure<AuthenticationOptions>(options =>
                        options.DefaultForbidScheme = AuthConstants.ApiKeyScheme);

                    // Override artifact storage with temp-dir-backed implementation
                    var storageDesc = services.SingleOrDefault(
                        d => d.ServiceType == typeof(IArtifactStorage));
                    if (storageDesc != null)
                        services.Remove(storageDesc);
                    services.AddSingleton<IArtifactStorage>(
                        new TestArtifactStorage(_tempDir));

                    // Override artifact type detector to return success for any file
                    var detectorDesc = services.SingleOrDefault(
                        d => d.ServiceType == typeof(IArtifactTypeDetector));
                    if (detectorDesc != null)
                        services.Remove(detectorDesc);
                    services.AddSingleton<IArtifactTypeDetector>(
                        new TestArtifactTypeDetector());

                    // Remove retention hosted service
                    var retentionHosted = services
                        .Where(d => d.ServiceType == typeof(IHostedService) &&
                                    d.ImplementationType?.Name.Contains("ArtifactRetentionService") == true)
                        .ToList();
                    foreach (var desc in retentionHosted)
                        services.Remove(desc);
                });
            });

        // Seed an enabled ApiClient into the InMemory database.
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            db.Database.EnsureCreated();
            db.ApiClients.Add(new ApiClient("integration-test-client", prefix, hash));
            db.SaveChanges();
        }
    }

    public void Dispose()
    {
        _factory?.Dispose();
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public async Task ApiStatus_WithoutApiKey_ReturnsUnauthorized()
    {
        var client = _factory.CreateClient();
        var response = await client.GetAsync("/api/v1/signing-jobs/" + Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ApiStatus_WithInvalidApiKey_ReturnsUnauthorized()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", "sf_" + new string('z', 62));
        var response = await client.GetAsync("/api/v1/signing-jobs/" + Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ApiStatus_WithValidApiKey_ReturnsNotFoundForUnknownJob()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", _plaintextKey);
        var response = await client.GetAsync("/api/v1/signing-jobs/" + Guid.NewGuid());

        // Authenticated request reaches the protected endpoint and returns
        // NotFound (404) for a nonexistent job ID.
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task SubmitSigningJob_WithValidApiKeyAndMultipartArtifact_ReturnsCreatedOrAccepted()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", _plaintextKey);

        // Build a multipart form request with a dummy artifact file
        var artifactBytes = new byte[] { 0x4D, 0x5A }; // MZ header (valid PE)
        var artifactContent = new ByteArrayContent(artifactBytes);
        artifactContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        var formContent = new MultipartFormDataContent();
        formContent.Add(artifactContent, "artifact", "test.exe");
        formContent.Add(new StringContent("bridge-083-test"), "clientCorrelationId");

        var response = await client.PostAsync("/api/v1/signing-jobs", formContent);

        // The endpoint returns 201 Created on successful submission
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        // Verify the signing job was persisted in the database
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            var job = db.SigningJobs.SingleOrDefault();
            Assert.NotNull(job);
            Assert.Equal("test.exe", job.FileName);
            Assert.Equal("bridge-083-test", job.ClientCorrelationId);
            // job.Enqueue() transitions from Created to Queued
            Assert.Equal(SigningJobStatus.Queued, job.Status);
        }
    }

    [Fact]
    public async Task GetStatus_AfterSubmitWithValidApiKey_ReturnsQueuedJob()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", _plaintextKey);

        // 1. Submit a dummy artifact via the real HTTP endpoint
        var artifactBytes = new byte[] { 0x4D, 0x5A };
        var artifactContent = new ByteArrayContent(artifactBytes);
        artifactContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        var corrId = "st-085-" + Guid.NewGuid().ToString("N")[..8];
        var formContent = new MultipartFormDataContent();
        formContent.Add(artifactContent, "artifact", "test.exe");
        formContent.Add(new StringContent(corrId), "clientCorrelationId");

        var submitResponse = await client.PostAsync("/api/v1/signing-jobs", formContent);
        Assert.Equal(HttpStatusCode.Created, submitResponse.StatusCode);

        // 2. Parse job ID from response body
        var submitBody = await submitResponse.Content.ReadFromJsonAsync<SigningJobStatusResponse>();
        Assert.NotNull(submitBody);
        var jobId = submitBody.JobId;

        // 3. Query job status via the real HTTP endpoint
        var statusResponse = await client.GetAsync($"/api/v1/signing-jobs/{jobId}");
        Assert.Equal(HttpStatusCode.OK, statusResponse.StatusCode);

        // 4. Verify status response matches the submitted job
        var statusBody = await statusResponse.Content.ReadFromJsonAsync<SigningJobStatusResponse>();
        Assert.NotNull(statusBody);
        Assert.Equal(jobId, statusBody.JobId);
        Assert.Equal("Queued", statusBody.Status);
    }

    [Fact]
    public async Task Download_QueuedJobWithValidApiKey_ReturnsForbidden()
    {
        // Use a client that does NOT follow redirects so we can see
        // the actual Forbid/redirect response from the endpoint.
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", _plaintextKey);

        // 1. Submit a dummy artifact via the real HTTP endpoint
        var artifactBytes = new byte[] { 0x4D, 0x5A };
        var artifactContent = new ByteArrayContent(artifactBytes);
        artifactContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        var corrId = "dl-091-" + Guid.NewGuid().ToString("N")[..8];
        var formContent = new MultipartFormDataContent();
        formContent.Add(artifactContent, "artifact", "test.exe");
        formContent.Add(new StringContent(corrId), "clientCorrelationId");

        var submitResponse = await client.PostAsync("/api/v1/signing-jobs", formContent);
        Assert.Equal(HttpStatusCode.Created, submitResponse.StatusCode);

        // 2. Parse job ID from response body
        var submitBody = await submitResponse.Content.ReadFromJsonAsync<SigningJobStatusResponse>();
        Assert.NotNull(submitBody);
        var jobId = submitBody.JobId;

        // 3. Call the download endpoint for a queued job.
        // Results.Forbid() delegates to the default forbid scheme (Cookie auth),
        // which redirects to the AccessDenied/Login path. With auto-redirect
        // disabled we see the actual redirect response.
        var downloadResponse = await client.GetAsync($"/api/v1/signing-jobs/{jobId}/download");
        Assert.Equal(HttpStatusCode.Forbidden, downloadResponse.StatusCode);
    }
}

internal class TestPermissiveRateLimiter : IApiClientRateLimiter
{
    public bool IsAllowed(Guid clientId) => true;
    public void Reset(Guid clientId) { }
}

internal class TestTlsCertificateMetadataService : ITlsCertificateMetadataService
{
    public void Observe(TlsCertificateMetadata metadata) { }
    public TlsCertificateMetadataStatus GetStatus() =>
        new() { FingerprintChanged = false };
}

internal class TestArtifactStorage : IArtifactStorage
{
    private readonly string _baseDir;
    private int _counter;

    public TestArtifactStorage(string baseDir) => _baseDir = baseDir;

    public Task<string> StoreInputAsync(Stream stream, string fileName, CancellationToken ct = default)
    {
        var refId = $"test-ref-{Interlocked.Increment(ref _counter):000}";
        var targetPath = Path.Combine(_baseDir, refId);
        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
        using (var fs = File.Create(targetPath))
            stream.CopyTo(fs);
        return Task.FromResult(refId);
    }

    public Task<string> PrepareForProcessingAsync(string artifactReference, CancellationToken ct = default)
    {
        var path = Path.Combine(_baseDir, artifactReference);
        if (!File.Exists(path))
            throw new FileNotFoundException($"Artifact {artifactReference} not found at {path}");
        return Task.FromResult(path);
    }

    public Task<long> GetAvailableFreeSpaceAsync(CancellationToken ct = default) =>
        Task.FromResult(long.MaxValue);

    public Task<string> StoreAsync(string sourcePath, string category, CancellationToken ct = default) =>
        throw new NotSupportedException("Test storage does not support StoreAsync.");

    public Task<Stream> RetrieveAsync(string artifactReference, CancellationToken ct = default) =>
        throw new NotSupportedException("Test storage does not support RetrieveAsync.");

    public Task DeleteAsync(string artifactReference, CancellationToken ct = default) =>
        Task.CompletedTask;

    public Task DeleteInputAsync(string inputPath, CancellationToken ct = default) =>
        Task.CompletedTask;
}

internal class TestArtifactTypeDetector : IArtifactTypeDetector
{
    public Task<ArtifactTypeDetectionResult> DetectAsync(
        string fileName, Stream contentStream, CancellationToken ct = default) =>
        Task.FromResult(ArtifactTypeDetectionResult.Success(ArtifactType.Exe));
}
