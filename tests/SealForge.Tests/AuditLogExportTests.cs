using System.Text.Json;
using SealForge.Application.Services;
using SealForge.Domain.Entities;

namespace SealForge.Tests;

public class AuditLogExportFormatterTests
{
    [Fact]
    public void CreateRows_UsesConfiguredTimeZoneAndIncludesOffset()
    {
        var auditEvent = new AuditEvent(
            category: "AdminAudit",
            eventType: "AuditExport",
            outcome: "Success",
            actorType: "AdminUser");
        typeof(AuditEvent)
            .GetProperty(nameof(AuditEvent.OccurredAt))!
            .SetValue(auditEvent, new DateTimeOffset(2026, 7, 1, 10, 0, 0, TimeSpan.Zero));

        var row = Assert.Single(AuditLogExportFormatter.CreateRows(
            [auditEvent],
            displayTimeZone: TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin")));

        Assert.Equal("2026-07-01T12:00:00.0000000+02:00", row.OccurredAt);
    }

    [Fact]
    public void CreateRows_MapsStructuredFields_AndExcludesSourceIp()
    {
        var actorUserId = Guid.NewGuid();
        var actorApiClientId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        var auditEvent = new AuditEvent(
            category: "AdminAudit",
            eventType: "AuditExport",
            outcome: "Success",
            actorType: "AdminUser",
            actorUserId: actorUserId,
            actorApiClientId: actorApiClientId,
            sourceIp: "203.0.113.10",
            jobId: jobId,
            clientCorrelationId: "correlation-1",
            requestId: "request-1",
            data: "apiKey=secret-value, message=ok");

        var row = Assert.Single(AuditLogExportFormatter.CreateRows(new[] { auditEvent }));

        Assert.Equal(auditEvent.Id, row.Id);
        Assert.Equal("AdminAudit", row.Category);
        Assert.Equal("AuditExport", row.EventType);
        Assert.Equal("Success", row.Outcome);
        Assert.Equal("AdminUser", row.ActorType);
        Assert.Equal(actorUserId, row.ActorUserId);
        Assert.Equal(actorApiClientId, row.ActorApiClientId);
        Assert.Equal(jobId, row.JobId);
        Assert.Equal("correlation-1", row.ClientCorrelationId);
        Assert.Equal("request-1", row.RequestId);
        Assert.EndsWith("+00:00", row.OccurredAt, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", row.SanitizedData, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ToJson_UsesCamelCaseTimeZoneAwareSchema_AndDoesNotExposeSourceIp()
    {
        var auditEvent = new AuditEvent(
            category: "Security",
            eventType: "CredentialCheck",
            outcome: "Failure",
            actorType: "AdminUser",
            sourceIp: "203.0.113.11",
            data: "apiKey=secret-value");

        var json = AuditLogExportFormatter.ToJson(new[] { auditEvent });
        using var document = JsonDocument.Parse(json);
        var row = Assert.Single(document.RootElement.EnumerateArray().ToArray());

        Assert.True(row.TryGetProperty("occurredAt", out var timestamp));
        Assert.EndsWith("+00:00", timestamp.GetString(), StringComparison.Ordinal);
        Assert.True(row.TryGetProperty("sanitizedData", out var sanitizedData));
        Assert.Contains("[REDACTED]", sanitizedData.GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.False(row.TryGetProperty("sourceIp", out _));
        Assert.False(row.TryGetProperty("endpoint", out _));
        Assert.False(row.TryGetProperty("httpMethod", out _));
        Assert.False(row.TryGetProperty("httpStatus", out _));
        Assert.DoesNotContain("203.0.113.11", json, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-value", json, StringComparison.Ordinal);
    }

    [Fact]
    public void ToCsv_EscapesValues_AndDoesNotExposeSourceIp()
    {
        var auditEvent = new AuditEvent(
            category: "Admin,Audit",
            eventType: "AuditExport",
            outcome: "Success",
            actorType: "AdminUser",
            sourceIp: "203.0.113.12",
            clientCorrelationId: "corr,\"quoted\"\nline",
            data: "apiKey=secret-value");

        var csv = AuditLogExportFormatter.ToCsv(new[] { auditEvent });

        Assert.StartsWith(
            "Id,OccurredAt,Category,EventType,Outcome,ActorType,ActorUserId,ActorApiClientId,JobId,ClientCorrelationId,RequestId,SanitizedData",
            csv,
            StringComparison.Ordinal);
        Assert.DoesNotContain("Endpoint", csv, StringComparison.Ordinal);
        Assert.DoesNotContain("HttpMethod", csv, StringComparison.Ordinal);
        Assert.DoesNotContain("HttpStatus", csv, StringComparison.Ordinal);
        Assert.Contains("\"Admin,Audit\"", csv, StringComparison.Ordinal);
        Assert.Contains("\"corr,\"\"quoted\"\"\nline\"", csv, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", csv, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("203.0.113.12", csv, StringComparison.Ordinal);
        Assert.DoesNotContain("SourceIp", csv, StringComparison.Ordinal);
    }

    [Fact]
    public void CreateRows_HardCapsExportAtTenThousandRecords()
    {
        var events = Enumerable.Range(0, AuditLogExportFormatter.MaxExportRecords + 1)
            .Select(index => new AuditEvent(
                category: "Export",
                eventType: $"Event-{index}",
                outcome: "Success",
                actorType: "System"));

        var rows = AuditLogExportFormatter.CreateRows(
            events,
            AuditLogExportFormatter.MaxExportRecords + 1);

        Assert.Equal(AuditLogExportFormatter.MaxExportRecords, rows.Count);
    }

    [Fact]
    public void CreateRows_RejectsNonPositiveLimit()
    {
        var events = new[] { new AuditEvent("Export", "data") };

        Assert.Throws<ArgumentOutOfRangeException>(
            () => AuditLogExportFormatter.CreateRows(events, maxRecords: 0));
    }
}

public class AuditLogExportUrlBuilderTests
{
    [Fact]
    public void Build_IncludesSelectedFiltersInStableEscapedQuery()
    {
        var url = AuditLogExportUrlBuilder.Build(
            "JSON",
            new DateTime(2026, 7, 24),
            new DateTime(2026, 7, 25),
            "Admin Audit/Export",
            "Failure",
            "Alice Admin");

        Assert.Equal(
            "/admin/audit/export?format=json&startDate=2026-07-24&endDate=2026-07-25&eventType=Admin%20Audit%2FExport&outcome=Failure&actor=Alice%20Admin",
            url);
    }

    [Fact]
    public void Build_OmitsBlankOptionalFilters()
    {
        var url = AuditLogExportUrlBuilder.Build(
            "csv",
            eventType: " ",
            outcome: null,
            actor: " ");

        Assert.Equal("/admin/audit/export?format=csv", url);
    }

    [Fact]
    public void Build_RejectsUnsupportedFormat()
    {
        Assert.Throws<ArgumentException>(() => AuditLogExportUrlBuilder.Build("xml"));
    }
}

public class AuditLogExportContractTests
{
    [Fact]
    public void AuditPage_ProvidesProtectedFormatSelectorExportButtonAndFilters()
    {
        var content = File.ReadAllText(Path.Combine(
            FindRepoRoot(),
            "src",
            "SealForge.Web",
            "Components",
            "Pages",
            "Admin",
            "Audit",
            "Index.razor"));

        Assert.Contains("@attribute [Authorize(Policy = AuthConstants.InteractiveAdminPolicy)]", content, StringComparison.Ordinal);
        Assert.Contains("Export", content, StringComparison.Ordinal);
        Assert.DoesNotContain("Export Audit Log", content, StringComparison.Ordinal);
        Assert.Contains("StartIcon=\"@Icons.Material.Filled.Download\"", content, StringComparison.Ordinal);
        Assert.Contains("OnClick=\"RefreshAsync\">Refresh</MudButton>", content, StringComparison.Ordinal);
        Assert.Contains("role=\"dialog\" aria-modal=\"true\" aria-label=\"Export audit log\"", content, StringComparison.Ordinal);
        Assert.Contains("Export format", content, StringComparison.Ordinal);
        Assert.Contains("id=\"audit-export-format\"", content, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"audit-format\"", content, StringComparison.Ordinal);
        Assert.Contains("@bind-Value=\"exportFormat\"", content, StringComparison.Ordinal);
        Assert.Contains("<MudSelectItem Value=\"@(\"csv\")\">CSV</MudSelectItem>", content, StringComparison.Ordinal);
        Assert.Contains("<MudSelectItem Value=\"@(\"json\")\">JSON</MudSelectItem>", content, StringComparison.Ordinal);
        Assert.Contains("@bind-Date=\"fromDate\"", content, StringComparison.Ordinal);
        Assert.Contains("@bind-Date=\"toDate\"", content, StringComparison.Ordinal);
        Assert.Contains("@bind-Value=\"eventTypeFilter\"", content, StringComparison.Ordinal);
        Assert.Contains("@bind-Value=\"outcomeFilter\"", content, StringComparison.Ordinal);
        Assert.Contains("@bind-Value=\"actorFilter\"", content, StringComparison.Ordinal);
        Assert.Contains("OnClick=\"@ConfirmExport\"", content, StringComparison.Ordinal);
        Assert.Contains("<MudButton Variant=\"Variant.Filled\" Color=\"Color.Primary\" OnClick=\"@ConfirmExport\">", content, StringComparison.Ordinal);
        Assert.Contains("Navigation.NavigateTo(BuildExportUrl(exportFormat), forceLoad: true)", content, StringComparison.Ordinal);
        Assert.Contains("AuditLogExportUrlBuilder.Build", content, StringComparison.Ordinal);
        Assert.Contains("flex-wrap", content, StringComparison.Ordinal);
    }

    [Fact]
    public void Program_MapsBoundedAdminExportEndpoint()
    {
        var content = File.ReadAllText(Path.Combine(
            FindRepoRoot(),
            "src",
            "SealForge.Web",
            "Program.cs"));

        Assert.Contains("app.MapGet(\"/admin/audit/export\"", content, StringComparison.Ordinal);
        Assert.Contains("RequireAuthorization(AuthConstants.InteractiveAdminPolicy)", content, StringComparison.Ordinal);
        Assert.Contains("request.Query[\"startDate\"]", content, StringComparison.Ordinal);
        Assert.Contains("request.Query[\"endDate\"]", content, StringComparison.Ordinal);
        Assert.Contains("request.Query[\"from\"]", content, StringComparison.Ordinal);
        Assert.Contains("request.Query[\"to\"]", content, StringComparison.Ordinal);
        Assert.Contains("request.Query[\"eventType\"]", content, StringComparison.Ordinal);
        Assert.Contains("request.Query[\"outcome\"]", content, StringComparison.Ordinal);
        Assert.Contains("request.Query[\"actor\"]", content, StringComparison.Ordinal);
        Assert.Contains("AuditLogExportQuery.TryParse", content, StringComparison.Ordinal);
        Assert.Contains("Take(AuditLogExportFormatter.MaxExportRecords)", content, StringComparison.Ordinal);
        Assert.Contains("Results.File", content, StringComparison.Ordinal);
        Assert.Contains("response.Headers.CacheControl = \"no-store\"", content, StringComparison.Ordinal);
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "SealForge.sln")))
                return directory.FullName;
            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("SealForge.sln could not be located.");
    }
}
