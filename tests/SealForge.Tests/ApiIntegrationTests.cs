using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Mime;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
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

namespace SealForge.Tests;

/// <summary>
/// Integration tests exercising the REST API through the real HTTP pipeline,
/// using WebApplicationFactory{Program} with SQLite in-memory database.
/// SQLite replaces EF Core InMemory because InMemory does not support
/// cross-context entity updates (needed for download endpoint tests).
/// </summary>
public class ApiIntegrationTests : IDisposable
{
    private readonly WebApplicationFactory<Program> _factory;
    private readonly string _plaintextKey;
    private readonly string _disabledPlaintextKey;
    private readonly string _expiredPlaintextKey;
    private readonly string _allowlistPlaintextKey;
    private readonly string _tempDir;
    private readonly SqliteConnection _sqliteConnection;
    private readonly DbContextOptions<SealForgeDbContext> _sqliteOptions;

    public ApiIntegrationTests()
    {
        // Create and open a SQLite in-memory connection that lives for the
        // entire test class lifetime. SQLite :memory: databases are scoped
        // to the connection — keeping it open ensures data persists across
        // all DbContext instances (scopes) within this test class.
        _sqliteConnection = new SqliteConnection("DataSource=:memory:");
        _sqliteConnection.Open();

        // Build SQLite options directly (bypasses shared service provider,
        // avoiding multi-provider conflicts with production Npgsql).
        _sqliteOptions = new DbContextOptionsBuilder<SealForgeDbContext>()
            .UseSqlite(_sqliteConnection)
            .Options;

        // Generate the API key BEFORE building the factory
        _plaintextKey = "sf_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var prefix = _plaintextKey[..10];
        // Use production ApiKeyHasher (HMACSHA256 with production salt) so the
        // handler's validation matches. TestApiKeyHasher uses a different salt.
        var hasher = new ApiKeyHasher();
        var hash = hasher.Hash(_plaintextKey);

        // Generate a second API key for a disabled client test
        _disabledPlaintextKey = "sf_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var disabledPrefix = _disabledPlaintextKey[..10];
        var disabledHash = hasher.Hash(_disabledPlaintextKey);

        // Generate a third API key for an expired client test
        _expiredPlaintextKey = "sf_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var expiredPrefix = _expiredPlaintextKey[..10];
        var expiredHash = hasher.Hash(_expiredPlaintextKey);

        // Generate a fourth API key for an IP-allowlist-restricted client test
        _allowlistPlaintextKey = "sf_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var allowlistPrefix = _allowlistPlaintextKey[..10];
        var allowlistHash = hasher.Hash(_allowlistPlaintextKey);

        // Create a temp directory for artifact storage
        _tempDir = Path.Combine(Path.GetTempPath(), "sf_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);

        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureServices(services =>
                {
                    // Remove conflicting DbContext registrations from production
                    var ctxReg = services.SingleOrDefault(d => d.ServiceType == typeof(SealForgeDbContext));
                    if (ctxReg != null) services.Remove(ctxReg);
                    var optsReg = services.SingleOrDefault(d => d.ServiceType == typeof(DbContextOptions<SealForgeDbContext>));
                    if (optsReg != null) services.Remove(optsReg);
                    var dbOptsReg = services.SingleOrDefault(d => d.ServiceType == typeof(DbContextOptions));
                    if (dbOptsReg != null) services.Remove(dbOptsReg);

                    // Register SQLite in-memory DbContext using a direct factory.
                    // The shared open _sqliteConnection ensures all scopes see
                    // the same data. Using AddScoped with a factory (instead of
                    // AddDbContext) bypasses the shared service provider and
                    // avoids multi-provider conflicts with production Npgsql.
                    services.AddScoped<SealForgeDbContext>(_ =>
                        new SealForgeDbContext(_sqliteOptions));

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

        // Seed an enabled ApiClient into the SQLite database.
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            db.Database.EnsureCreated();
            db.ApiClients.Add(new ApiClient("integration-test-client", prefix, hash));

            // Seed a disabled client for the disabled-key test
            var disabledClient = new ApiClient("disabled-test-client", disabledPrefix, disabledHash);
            disabledClient.Disable();
            db.ApiClients.Add(disabledClient);

            // Seed an expired client for the expired-key test.
            // ExpiresAt has a private setter; reflection is needed since the
            // ApiClient constructor does not accept an expiry parameter.
            var expiredClient = new ApiClient("expired-test-client", expiredPrefix, expiredHash);
            typeof(ApiClient).GetProperty("ExpiresAt")
                ?.SetValue(expiredClient, DateTimeOffset.UtcNow.AddDays(-1));
            db.ApiClients.Add(expiredClient);

            // Seed an IP-allowlist-restricted client.
            // IpAllowlist has a private setter; reflection is needed since the
            // ApiClient constructor does not accept an allowlist parameter.
            // Using TEST-NET address 192.0.2.123 which excludes loopback (127.0.0.1).
            var allowlistClient = new ApiClient("allowlist-test-client", allowlistPrefix, allowlistHash);
            typeof(ApiClient).GetProperty("IpAllowlist")
                ?.SetValue(allowlistClient, "192.0.2.123");
            db.ApiClients.Add(allowlistClient);
            db.SaveChanges();
        }
    }

    public void Dispose()
    {
        _factory?.Dispose();
        _sqliteConnection?.Dispose();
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
        var downloadResponse = await client.GetAsync($"/api/v1/signing-jobs/{jobId}/download");
        Assert.Equal(HttpStatusCode.Forbidden, downloadResponse.StatusCode);
    }

    [Fact]
    public async Task ApiIntegrationFixture_CrossContextSigningJobUpdate_Persists()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", _plaintextKey);

        // 1. Submit a dummy artifact via the real HTTP endpoint.
        //    This uses the HTTP request's scoped SealForgeDbContext.
        var artifactBytes = new byte[] { 0x4D, 0x5A };
        var artifactContent = new ByteArrayContent(artifactBytes);
        artifactContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        var corrId = "ccu-101-" + Guid.NewGuid().ToString("N")[..8];
        var formContent = new MultipartFormDataContent();
        formContent.Add(artifactContent, "artifact", "test.exe");
        formContent.Add(new StringContent(corrId), "clientCorrelationId");

        var submitResponse = await client.PostAsync("/api/v1/signing-jobs", formContent);
        Assert.Equal(HttpStatusCode.Created, submitResponse.StatusCode);
        var submitBody = await submitResponse.Content.ReadFromJsonAsync<SigningJobStatusResponse>();
        Assert.NotNull(submitBody);
        var jobId = submitBody.JobId;

        // 2. Open a SEPARATE service scope (new SealForgeDbContext instance).
        //    Load the job and update its status via direct property set
        //    (using reflection to avoid triggering the _events navigation
        //     which causes batch INSERT+UPDATE issues with SQLite).
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            var job = db.SigningJobs.Single(j => j.Id == jobId);
            Assert.Equal(SigningJobStatus.Queued, job.Status);

            // Set status directly via reflection to avoid adding JobEvent
            // (which triggers a batch INSERT that fails on SQLite).
            var statusProp = typeof(SigningJob).GetProperty(
                "Status", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
            statusProp.SetValue(job, SigningJobStatus.Processing);
            db.SaveChanges();
        }

        // 3. Open ANOTHER separate service scope and verify the update
        //    persisted across DbContext instances.
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            var job = db.SigningJobs.Single(j => j.Id == jobId);
            Assert.Equal(SigningJobStatus.Processing, job.Status);
        }
    }

    [Fact]
    public async Task Download_WithValidApiKey_ReturnsNotFoundForUnknownJob()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", _plaintextKey);

        // Generate a random unknown job ID — no submission needed
        var unknownJobId = Guid.NewGuid();
        var response = await client.GetAsync($"/api/v1/signing-jobs/{unknownJobId}/download");

        // Authenticated request reaches the protected endpoint and returns
        // NotFound (404) for a nonexistent job ID.
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Download_WithoutApiKey_ReturnsUnauthorized()
    {
        var client = _factory.CreateClient();
        // No Authorization header — no API key

        var unknownJobId = Guid.NewGuid();
        var response = await client.GetAsync($"/api/v1/signing-jobs/{unknownJobId}/download");

        // Request without API key is rejected at the auth middleware
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Download_WithInvalidApiKey_ReturnsUnauthorized()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", "sf_" + new string('z', 62));

        var unknownJobId = Guid.NewGuid();
        var response = await client.GetAsync($"/api/v1/signing-jobs/{unknownJobId}/download");

        // Invalid API key is rejected at the auth middleware
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task SubmitSigningJob_WithoutApiKey_ReturnsUnauthorized()
    {
        var client = _factory.CreateClient();
        // No Authorization header

        var artifactBytes = new byte[] { 0x4D, 0x5A };
        var artifactContent = new ByteArrayContent(artifactBytes);
        artifactContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        var formContent = new MultipartFormDataContent();
        formContent.Add(artifactContent, "artifact", "test.exe");
        formContent.Add(new StringContent("unauth-submit-112"), "clientCorrelationId");

        var response = await client.PostAsync("/api/v1/signing-jobs", formContent);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task SubmitSigningJob_WithInvalidApiKey_ReturnsUnauthorized()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", "sf_" + new string('z', 62));

        var artifactBytes = new byte[] { 0x4D, 0x5A };
        var artifactContent = new ByteArrayContent(artifactBytes);
        artifactContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        var formContent = new MultipartFormDataContent();
        formContent.Add(artifactContent, "artifact", "test.exe");
        formContent.Add(new StringContent("inv-submit-113"), "clientCorrelationId");

        var response = await client.PostAsync("/api/v1/signing-jobs", formContent);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task SubmitSigningJob_WithValidApiKeyAndMissingArtifact_ReturnsBadRequest()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", _plaintextKey);

        var formContent = new MultipartFormDataContent();
        formContent.Add(new StringContent("missing-artifact-115"), "clientCorrelationId");

        var response = await client.PostAsync("/api/v1/signing-jobs", formContent);

        // Missing artifact field is a validation error
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task SubmitSigningJob_WithValidApiKeyAndEmptyArtifact_ReturnsBadRequest()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", _plaintextKey);

        var emptyContent = new ByteArrayContent(Array.Empty<byte>());
        emptyContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        var formContent = new MultipartFormDataContent();
        formContent.Add(emptyContent, "artifact", "empty.exe");
        formContent.Add(new StringContent("empty-artifact-118"), "clientCorrelationId");

        var response = await client.PostAsync("/api/v1/signing-jobs", formContent);

        // Zero-byte artifact is a validation error
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task SubmitSigningJob_WithValidApiKeyAndNonMultipartRequest_ReturnsBadRequest()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", _plaintextKey);

        var jsonContent = new StringContent(
            "{\"test\": true}",
            System.Text.Encoding.UTF8,
            "application/json");

        var response = await client.PostAsync("/api/v1/signing-jobs", jsonContent);

        // Non-multipart request is rejected before any artifact processing
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task SubmitSigningJob_WithValidApiKeyAndNoClientCorrelationId_ReturnsCreated()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", _plaintextKey);

        // Submit without clientCorrelationId — field is optional
        var artifactBytes = new byte[] { 0x4D, 0x5A };
        var artifactContent = new ByteArrayContent(artifactBytes);
        artifactContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        var formContent = new MultipartFormDataContent();
        formContent.Add(artifactContent, "artifact", "test.exe");

        var submitResponse = await client.PostAsync("/api/v1/signing-jobs", formContent);
        Assert.Equal(HttpStatusCode.Created, submitResponse.StatusCode);
        var body = await submitResponse.Content.ReadFromJsonAsync<SigningJobStatusResponse>();
        Assert.NotNull(body);
        Assert.NotEqual(Guid.Empty, body.JobId);
    }

    [Fact]
    public async Task SubmitSigningJob_WithValidApiKeyAndUnsupportedArtifact_ReturnsUnsupportedMediaType()
    {
        // Configure the test detector to fail artifact type detection
        var detector = (TestArtifactTypeDetector)_factory.Services
            .GetRequiredService<IArtifactTypeDetector>();
        detector.FailWithUnsupported = true;

        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", _plaintextKey);

        var artifactBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }; // JPEG-like header
        var artifactContent = new ByteArrayContent(artifactBytes);
        artifactContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        var formContent = new MultipartFormDataContent();
        formContent.Add(artifactContent, "artifact", "unknown.xyz");
        formContent.Add(new StringContent("unsupported-121"), "clientCorrelationId");

        var response = await client.PostAsync("/api/v1/signing-jobs", formContent);

        // Unsupported type detection maps to 415 UnsupportedMediaType
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Fact]
    public async Task SubmitSigningJob_WithValidApiKeyAndContentMismatch_ReturnsBadRequest()
    {
        var detector = (TestArtifactTypeDetector)_factory.Services
            .GetRequiredService<IArtifactTypeDetector>();
        detector.FailWithContentMismatch = true;

        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", _plaintextKey);

        var artifactBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 };
        var artifactContent = new ByteArrayContent(artifactBytes);
        artifactContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        var formContent = new MultipartFormDataContent();
        formContent.Add(artifactContent, "artifact", "mismatch.bin");
        formContent.Add(new StringContent("mismatch-123"), "clientCorrelationId");

        var response = await client.PostAsync("/api/v1/signing-jobs", formContent);

        // Content mismatch detection maps to 400 BadRequest
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task SubmitSigningJob_WithDisabledApiKey_ReturnsUnauthorized()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", _disabledPlaintextKey);

        var artifactBytes = new byte[] { 0x4D, 0x5A };
        var artifactContent = new ByteArrayContent(artifactBytes);
        artifactContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        var formContent = new MultipartFormDataContent();
        formContent.Add(artifactContent, "artifact", "test.exe");
        formContent.Add(new StringContent("disabled-key-126"), "clientCorrelationId");

        var response = await client.PostAsync("/api/v1/signing-jobs", formContent);

        // Disabled API key is rejected by access policy before any endpoint logic
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task SubmitSigningJob_WithExpiredApiKey_ReturnsUnauthorized()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", _expiredPlaintextKey);

        var artifactBytes = new byte[] { 0x4D, 0x5A };
        var artifactContent = new ByteArrayContent(artifactBytes);
        artifactContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        var formContent = new MultipartFormDataContent();
        formContent.Add(artifactContent, "artifact", "test.exe");
        formContent.Add(new StringContent("expired-key-128"), "clientCorrelationId");

        var response = await client.PostAsync("/api/v1/signing-jobs", formContent);

        // Expired API key is rejected by access policy before any endpoint logic
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task SubmitSigningJob_WithMalformedApiKeyPrefix_ReturnsUnauthorized()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", "invalid_" + Guid.NewGuid().ToString("N"));

        var artifactBytes = new byte[] { 0x4D, 0x5A };
        var artifactContent = new ByteArrayContent(artifactBytes);
        artifactContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        var formContent = new MultipartFormDataContent();
        formContent.Add(artifactContent, "artifact", "test.exe");
        formContent.Add(new StringContent("malformed-key-130"), "clientCorrelationId");

        var response = await client.PostAsync("/api/v1/signing-jobs", formContent);

        // Missing sf_ prefix is rejected by authentication handler
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task SubmitSigningJob_WithWrongAuthorizationScheme_ReturnsUnauthorized()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Basic", Convert.ToBase64String(
                System.Text.Encoding.UTF8.GetBytes("test:test")));

        var artifactBytes = new byte[] { 0x4D, 0x5A };
        var artifactContent = new ByteArrayContent(artifactBytes);
        artifactContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        var formContent = new MultipartFormDataContent();
        formContent.Add(artifactContent, "artifact", "test.exe");
        formContent.Add(new StringContent("wrong-scheme-131"), "clientCorrelationId");

        var response = await client.PostAsync("/api/v1/signing-jobs", formContent);

        // Non-Bearer scheme is rejected by authentication handler
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task SubmitSigningJob_WithApiKeyOutsideIpAllowlist_ReturnsUnauthorized()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", _allowlistPlaintextKey);

        var artifactBytes = new byte[] { 0x4D, 0x5A };
        var artifactContent = new ByteArrayContent(artifactBytes);
        artifactContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        var formContent = new MultipartFormDataContent();
        formContent.Add(artifactContent, "artifact", "test.exe");
        formContent.Add(new StringContent("allowlist-key-132"), "clientCorrelationId");

        var response = await client.PostAsync("/api/v1/signing-jobs", formContent);

        // IP-restricted key from non-allowed address is rejected by access policy
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task SubmitSigningJob_WithValidXApiKeyHeader_ReturnsCreated()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/signing-jobs");
        request.Headers.Add("X-Api-Key", _plaintextKey);

        var artifactBytes = new byte[] { 0x4D, 0x5A };
        var artifactContent = new ByteArrayContent(artifactBytes);
        artifactContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        var formContent = new MultipartFormDataContent();
        formContent.Add(artifactContent, "artifact", "test.exe");
        formContent.Add(new StringContent("x-api-key-134"), "clientCorrelationId");

        request.Content = formContent;

        var client = _factory.CreateClient();
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<SigningJobStatusResponse>();
        Assert.NotNull(body);
        Assert.NotEqual(Guid.Empty, body.JobId);
    }

    [Fact]
    public async Task SubmitSigningJob_WithInvalidXApiKeyHeader_ReturnsUnauthorized()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/signing-jobs");
        request.Headers.Add("X-Api-Key", "sf_" + new string('z', 62));

        var artifactBytes = new byte[] { 0x4D, 0x5A };
        var artifactContent = new ByteArrayContent(artifactBytes);
        artifactContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        var formContent = new MultipartFormDataContent();
        formContent.Add(artifactContent, "artifact", "test.exe");
        formContent.Add(new StringContent("invalid-x-api-key-135"), "clientCorrelationId");

        request.Content = formContent;

        var client = _factory.CreateClient();
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task SubmitSigningJob_WithInvalidBearerAndValidXApiKey_ReturnsUnauthorized()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/signing-jobs");
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", "sf_" + new string('z', 62));
        request.Headers.Add("X-Api-Key", _plaintextKey);

        var artifactBytes = new byte[] { 0x4D, 0x5A };
        var artifactContent = new ByteArrayContent(artifactBytes);
        artifactContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        var formContent = new MultipartFormDataContent();
        formContent.Add(artifactContent, "artifact", "test.exe");
        formContent.Add(new StringContent("conflicting-137"), "clientCorrelationId");

        request.Content = formContent;

        var client = _factory.CreateClient();
        var response = await client.SendAsync(request);

        // Bearer takes precedence — invalid Bearer fails even with valid X-Api-Key
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task SubmitSigningJob_WithValidBearerAndInvalidXApiKey_ReturnsCreated()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/signing-jobs");
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", _plaintextKey);
        request.Headers.Add("X-Api-Key", "sf_" + new string('z', 62));

        var artifactBytes = new byte[] { 0x4D, 0x5A };
        var artifactContent = new ByteArrayContent(artifactBytes);
        artifactContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        var formContent = new MultipartFormDataContent();
        formContent.Add(artifactContent, "artifact", "test.exe");
        formContent.Add(new StringContent("valid-bearer-invalid-xapikey-138"), "clientCorrelationId");

        request.Content = formContent;

        var client = _factory.CreateClient();
        var response = await client.SendAsync(request);

        // Valid Bearer takes precedence; invalid X-Api-Key does not override
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<SigningJobStatusResponse>();
        Assert.NotNull(body);
        Assert.NotEqual(Guid.Empty, body.JobId);
    }

    [Fact]
    public async Task ApiStatus_WithValidXApiKeyHeader_ReturnsNotFoundForUnknownJob()
    {
        var request = new HttpRequestMessage(HttpMethod.Get,
            "/api/v1/signing-jobs/" + Guid.NewGuid());
        request.Headers.Add("X-Api-Key", _plaintextKey);

        var client = _factory.CreateClient();
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Download_WithValidXApiKeyHeader_ReturnsNotFoundForUnknownJob()
    {
        var request = new HttpRequestMessage(HttpMethod.Get,
            "/api/v1/signing-jobs/" + Guid.NewGuid() + "/download");
        request.Headers.Add("X-Api-Key", _plaintextKey);

        var client = _factory.CreateClient();
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task ApiStatus_WithInvalidXApiKeyHeader_ReturnsUnauthorized()
    {
        var request = new HttpRequestMessage(HttpMethod.Get,
            "/api/v1/signing-jobs/" + Guid.NewGuid());
        request.Headers.Add("X-Api-Key", "sf_" + new string('z', 62));

        var client = _factory.CreateClient();
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Download_WithInvalidXApiKeyHeader_ReturnsUnauthorized()
    {
        var request = new HttpRequestMessage(HttpMethod.Get,
            "/api/v1/signing-jobs/" + Guid.NewGuid() + "/download");
        request.Headers.Add("X-Api-Key", "sf_" + new string('z', 62));

        var client = _factory.CreateClient();
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task SubmitSigningJob_WithMalformedXApiKeyHeader_ReturnsUnauthorized()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/signing-jobs");
        request.Headers.Add("X-Api-Key", "invalid_" + Guid.NewGuid().ToString("N"));

        var artifactBytes = new byte[] { 0x4D, 0x5A };
        var artifactContent = new ByteArrayContent(artifactBytes);
        artifactContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        var formContent = new MultipartFormDataContent();
        formContent.Add(artifactContent, "artifact", "test.exe");
        formContent.Add(new StringContent("malformed-xapikey-145"), "clientCorrelationId");

        request.Content = formContent;

        var client = _factory.CreateClient();
        var response = await client.SendAsync(request);

        // Missing sf_ prefix is rejected by authentication handler
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ApiStatus_WithMalformedXApiKeyHeader_ReturnsUnauthorized()
    {
        var request = new HttpRequestMessage(HttpMethod.Get,
            "/api/v1/signing-jobs/" + Guid.NewGuid());
        request.Headers.Add("X-Api-Key", "invalid_" + Guid.NewGuid().ToString("N"));

        var client = _factory.CreateClient();
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Download_WithMalformedXApiKeyHeader_ReturnsUnauthorized()
    {
        var request = new HttpRequestMessage(HttpMethod.Get,
            "/api/v1/signing-jobs/" + Guid.NewGuid() + "/download");
        request.Headers.Add("X-Api-Key", "invalid_" + Guid.NewGuid().ToString("N"));

        var client = _factory.CreateClient();
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ApiStatus_WithInvalidBearerAndValidXApiKey_ReturnsUnauthorized()
    {
        var request = new HttpRequestMessage(HttpMethod.Get,
            "/api/v1/signing-jobs/" + Guid.NewGuid());
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", "sf_" + new string('z', 62));
        request.Headers.Add("X-Api-Key", _plaintextKey);

        var client = _factory.CreateClient();
        var response = await client.SendAsync(request);

        // Bearer takes precedence — invalid Bearer fails even with valid X-Api-Key
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ApiStatus_WithValidBearerAndInvalidXApiKey_ReturnsNotFoundForUnknownJob()
    {
        var request = new HttpRequestMessage(HttpMethod.Get,
            "/api/v1/signing-jobs/" + Guid.NewGuid());
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", _plaintextKey);
        request.Headers.Add("X-Api-Key", "sf_" + new string('z', 62));

        var client = _factory.CreateClient();
        var response = await client.SendAsync(request);

        // Valid Bearer takes precedence; invalid X-Api-Key does not override
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Download_WithInvalidBearerAndValidXApiKey_ReturnsUnauthorized()
    {
        var request = new HttpRequestMessage(HttpMethod.Get,
            "/api/v1/signing-jobs/" + Guid.NewGuid() + "/download");
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", "sf_" + new string('z', 62));
        request.Headers.Add("X-Api-Key", _plaintextKey);

        var client = _factory.CreateClient();
        var response = await client.SendAsync(request);

        // Bearer takes precedence — invalid Bearer fails even with valid X-Api-Key
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Download_WithValidBearerAndInvalidXApiKey_ReturnsNotFoundForUnknownJob()
    {
        var request = new HttpRequestMessage(HttpMethod.Get,
            "/api/v1/signing-jobs/" + Guid.NewGuid() + "/download");
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", _plaintextKey);
        request.Headers.Add("X-Api-Key", "sf_" + new string('z', 62));

        var client = _factory.CreateClient();
        var response = await client.SendAsync(request);

        // Valid Bearer takes precedence; invalid X-Api-Key does not override
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task SubmitSigningJob_WithWrongAuthSchemeAndValidXApiKey_ReturnsCreated()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/signing-jobs");
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Basic", Convert.ToBase64String(
                System.Text.Encoding.UTF8.GetBytes("test:test")));
        request.Headers.Add("X-Api-Key", _plaintextKey);

        var artifactBytes = new byte[] { 0x4D, 0x5A };
        var artifactContent = new ByteArrayContent(artifactBytes);
        artifactContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        var formContent = new MultipartFormDataContent();
        formContent.Add(artifactContent, "artifact", "test.exe");
        formContent.Add(new StringContent("wrong-scheme-fallback-156"), "clientCorrelationId");

        request.Content = formContent;

        var client = _factory.CreateClient();
        var response = await client.SendAsync(request);

        // Wrong scheme falls through to X-Api-Key
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<SigningJobStatusResponse>();
        Assert.NotNull(body);
        Assert.NotEqual(Guid.Empty, body.JobId);
    }

    [Fact]
    public async Task ApiStatus_WithWrongAuthSchemeAndValidXApiKey_ReturnsNotFoundForUnknownJob()
    {
        var request = new HttpRequestMessage(HttpMethod.Get,
            "/api/v1/signing-jobs/" + Guid.NewGuid());
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Basic", Convert.ToBase64String(
                System.Text.Encoding.UTF8.GetBytes("test:test")));
        request.Headers.Add("X-Api-Key", _plaintextKey);

        var client = _factory.CreateClient();
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Download_WithWrongAuthSchemeAndValidXApiKey_ReturnsNotFoundForUnknownJob()
    {
        var request = new HttpRequestMessage(HttpMethod.Get,
            "/api/v1/signing-jobs/" + Guid.NewGuid() + "/download");
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Basic", Convert.ToBase64String(
                System.Text.Encoding.UTF8.GetBytes("test:test")));
        request.Headers.Add("X-Api-Key", _plaintextKey);

        var client = _factory.CreateClient();
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task ApiStatus_WithMalformedBearerPrefix_ReturnsUnauthorized()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", "invalid_" + Guid.NewGuid().ToString("N"));

        var response = await client.GetAsync("/api/v1/signing-jobs/" + Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Download_WithMalformedBearerPrefix_ReturnsUnauthorized()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", "invalid_" + Guid.NewGuid().ToString("N"));

        var response = await client.GetAsync("/api/v1/signing-jobs/" + Guid.NewGuid() + "/download");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ApiStatus_WithWrongAuthScheme_ReturnsUnauthorized()
    {
        var request = new HttpRequestMessage(HttpMethod.Get,
            "/api/v1/signing-jobs/" + Guid.NewGuid());
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Basic", Convert.ToBase64String(
                System.Text.Encoding.UTF8.GetBytes("test:test")));

        var client = _factory.CreateClient();
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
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
    public bool FailWithUnsupported { get; set; }
    public bool FailWithContentMismatch { get; set; }

    public Task<ArtifactTypeDetectionResult> DetectAsync(
        string fileName, Stream contentStream, CancellationToken ct = default)
    {
        if (FailWithContentMismatch)
            return Task.FromResult(
                ArtifactTypeDetectionResult.ContentMismatch(
                    "Test: content mismatch"));
        if (FailWithUnsupported)
            return Task.FromResult(
                ArtifactTypeDetectionResult.Unsupported(
                    "Test: unsupported artifact type"));
        return Task.FromResult(ArtifactTypeDetectionResult.Success(ArtifactType.Exe));
    }
}
