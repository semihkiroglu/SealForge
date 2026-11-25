using System.Collections.Concurrent;
using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using SealForge.Application.Services;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;
using AuditPage = SealForge.Web.Components.Pages.Admin.Audit.Index;

namespace SealForge.Tests;

/// <summary>
/// Interactive contract for the admin audit log: one Filter-then-Export header,
/// export format chosen in a confirmation modal, realtime latest-wins filters,
/// and row details behind an Actions dialog instead of an inline payload column.
/// </summary>
public sealed class AuditLogUiTests
{
    [Fact]
    public async Task ExportModal_OwnsFormatChoice_AndBuildsSelectedUrl()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        var options = UiRenderTestHelpers.AddDatabase(context);
        Seed(options, Event("LoginSucceeded", "Success", "AdminUser", "admin-login"));
        var navigation = Assert.IsType<BunitNavigationManager>(
            context.Services.GetRequiredService<NavigationManager>());

        var cut = context.Render<AuditPage>();
        cut.WaitForAssertion(() => Assert.Contains("LoginSucceeded", cut.Markup));

        // Header keeps the shared list order — Filter, then the primary action.
        var headerActions = cut.FindAll("[data-testid='audit-filter-toggle'], [data-testid='audit-export-open']");
        Assert.Equal(2, headerActions.Count);
        Assert.Contains("Filter", headerActions[0].TextContent, StringComparison.Ordinal);
        Assert.Contains("Export Audit Log", headerActions[1].TextContent, StringComparison.Ordinal);

        // No header format select and no record-count/export caption on the list surface.
        Assert.Empty(cut.FindAll("#audit-format"));
        Assert.DoesNotContain("Export format", cut.Markup);
        Assert.DoesNotContain("limited to the latest", cut.Markup);
        Assert.DoesNotContain("Showing the latest", cut.Markup);

        await cut.Find("[data-testid='audit-export-open']").ClickAsync(new MouseEventArgs());
        Assert.Single(cut.FindAll(".mud-overlay-scrim.mud-overlay-dark"));
        var modal = cut.Find("[data-testid='audit-export-modal']");
        Assert.Contains("10,000", modal.TextContent);
        Assert.Contains("UTC", modal.TextContent);
        Assert.Contains("redacted", modal.TextContent);

        var format = cut.FindComponents<MudSelect<string>>()
            .Single(select => select.Instance.Label == "Export format");
        await cut.InvokeAsync(() => format.Instance.ValueChanged.InvokeAsync("json"));
        await cut.Find("[data-testid='audit-export-confirm']").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid='audit-export-modal']")));
        var exported = Assert.Single(navigation.History).Uri;
        Assert.Contains(AuditLogExportUrlBuilder.Endpoint, exported, StringComparison.Ordinal);
        Assert.Contains("format=json", exported, StringComparison.Ordinal);

        await cut.Find("[data-testid='audit-export-open']").ClickAsync(new MouseEventArgs());
        var reopenedFormat = cut.FindComponents<MudSelect<string>>()
            .Single(select => select.Instance.Label == "Export format");
        await cut.InvokeAsync(() => reopenedFormat.Instance.ValueChanged.InvokeAsync("csv"));
        await cut.Find("[data-testid='audit-export-confirm']").ClickAsync(new MouseEventArgs());
        Assert.Contains("format=csv", navigation.History.First().Uri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Filters_ApplyImmediately_AndClearReloadsAllRows()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        var options = UiRenderTestHelpers.AddDatabase(context);
        Seed(options,
            Event("LoginSucceeded", "Success", "AdminUser", "admin-login"),
            Event("LoginSucceeded", "Failure", "ApiClient", "api-login"),
            Event("LoginFailed", "Failure", "AdminUser", "admin-failure"));

        var cut = context.Render<AuditPage>();
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll("tbody tr").Count));

        await cut.Find("[data-testid='audit-filter-toggle']").ClickAsync(new MouseEventArgs());
        var bar = cut.Find("[data-testid='audit-filter-bar']");
        Assert.DoesNotContain("Apply", bar.TextContent);

        var eventType = cut.FindComponents<MudSelect<string>>().Single(select => select.Instance.Label == "Event type");
        await cut.InvokeAsync(() => eventType.Instance.ValueChanged.InvokeAsync("LoginSucceeded"));
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("tbody tr").Count));
        Assert.DoesNotContain("LoginFailed", cut.Markup);

        var outcome = cut.FindComponents<MudSelect<string>>().Single(select => select.Instance.Label == "Outcome");
        await cut.InvokeAsync(() => outcome.Instance.ValueChanged.InvokeAsync("Failure"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("tbody tr")));
        Assert.Contains("Client", cut.Find("tbody tr").TextContent);
        Assert.DoesNotContain("ApiClient", cut.Find("tbody tr").TextContent);

        await cut.Find("[data-testid='audit-filter-clear']").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll("tbody tr").Count));
        Assert.Contains("LoginFailed", cut.Markup);
    }

    [Fact]
    public async Task OverlappingFilterLoads_OlderCompletionNeverOverwritesNewer()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        var options = UiRenderTestHelpers.AddDatabase(context);
        Seed(options, Event("LoginSucceeded", "Success", "AdminUser", "seed"));

        var cut = context.Render<GatedAuditPage>();
        cut.WaitForAssertion(() => Assert.Contains("LoginSucceeded", cut.Markup));
        await cut.Find("[data-testid='audit-filter-toggle']").ClickAsync(new MouseEventArgs());

        var eventType = cut.FindComponents<MudSelect<string>>().Single(select => select.Instance.Label == "Event type");
        var outcome = cut.FindComponents<MudSelect<string>>().Single(select => select.Instance.Label == "Outcome");

        // Hold both filter loads open, then finish the older one last.
        var staleLoad = cut.InvokeAsync(() => eventType.Instance.ValueChanged.InvokeAsync("LoginSucceeded"));
        cut.WaitForAssertion(() => Assert.Equal(2, cut.Instance.QueryCalls));
        var freshLoad = cut.InvokeAsync(() => outcome.Instance.ValueChanged.InvokeAsync("Failure"));
        cut.WaitForAssertion(() => Assert.Equal(3, cut.Instance.QueryCalls));

        cut.Instance.Release(1, Event("FreshResult", "Failure", "AdminUser", "fresh"));
        cut.WaitForAssertion(() => Assert.Contains("FreshResult", cut.Markup));

        cut.Instance.Release(0, Event("StaleResult", "Success", "AdminUser", "stale"));
        await staleLoad.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(freshLoad.IsCompleted, "fresh load did not finish");
        Assert.Contains("FreshResult", cut.Markup);
        Assert.DoesNotContain("StaleResult", cut.Markup);
    }

    [Fact]
    public async Task InvalidDateRange_ShowsWarning_AndDoesNotExport()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        var options = UiRenderTestHelpers.AddDatabase(context);
        Seed(options, Event("LoginSucceeded", "Success", "AdminUser", "admin-login"));
        var navigation = Assert.IsType<BunitNavigationManager>(
            context.Services.GetRequiredService<NavigationManager>());

        var cut = context.Render<AuditPage>();
        cut.WaitForAssertion(() => Assert.Contains("LoginSucceeded", cut.Markup));
        await cut.Find("[data-testid='audit-filter-toggle']").ClickAsync(new MouseEventArgs());

        var from = cut.FindComponents<MudDatePicker>().Single(picker => picker.Instance.Label == "From (UTC)");
        var to = cut.FindComponents<MudDatePicker>().Single(picker => picker.Instance.Label == "To (UTC)");
        await cut.InvokeAsync(() => from.Instance.DateChanged.InvokeAsync(new DateTime(2026, 5, 2)));
        await cut.InvokeAsync(() => to.Instance.DateChanged.InvokeAsync(new DateTime(2026, 5, 1)));

        cut.WaitForAssertion(() => Assert.Contains("From date cannot be later than To date.", cut.Markup));
        Assert.Single(cut.FindAll("tbody tr"));

        await cut.Find("[data-testid='audit-export-open']").ClickAsync(new MouseEventArgs());
        await cut.Find("[data-testid='audit-export-confirm']").ClickAsync(new MouseEventArgs());
        Assert.Empty(navigation.History);
        Assert.Contains("From date cannot be later than To date.", cut.Markup);
    }

    [Fact]
    public async Task DetailsModal_ShowsSanitizedPayload_AndTableHasNoInlinePayload()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        var options = UiRenderTestHelpers.AddDatabase(context);
        Seed(options, Event("LoginSucceeded", "Success", "AdminUser", "audit-payload-sentinel"));

        var cut = context.Render<AuditPage>();
        cut.WaitForAssertion(() => Assert.Contains("LoginSucceeded", cut.Markup));
        Assert.DoesNotContain("audit-payload-sentinel", cut.Markup);
        Assert.DoesNotContain("Sanitized Data", cut.Markup);

        await cut.Find("[data-testid='audit-details']").ClickAsync(new MouseEventArgs());
        Assert.Single(cut.FindAll(".mud-overlay-scrim.mud-overlay-dark"));
        var modal = cut.Find("[data-testid='audit-details-modal']");
        var tabbedBody = modal.QuerySelector(".sf-modal__body--tabs");
        Assert.NotNull(tabbedBody);
        Assert.NotNull(tabbedBody!.QuerySelector(".mud-tabs .mud-tabs-tabbar"));

        // Info tab is active first and carries the event fields.
        Assert.Contains("Event ID", modal.TextContent);
        Assert.Contains("Actor type", modal.TextContent);
        Assert.Contains("LoginSucceeded", modal.TextContent);
        Assert.DoesNotContain("HTTP method", modal.TextContent);
        Assert.DoesNotContain("HTTP status", modal.TextContent);
        Assert.DoesNotContain("Endpoint", modal.TextContent);

        // The payload lives in the Data tab, which MudTabs renders only once activated.
        var dataTab = cut.FindAll(".mud-tab").Single(tab => tab.TextContent.Trim() == "Data");
        await dataTab.ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Contains(
            "audit-payload-sentinel",
            cut.Find("[data-testid='audit-details-modal']").TextContent));

        modal = cut.Find("[data-testid='audit-details-modal']");
        Assert.Single(modal.QuerySelectorAll("pre code"));
        Assert.DoesNotContain("audit-payload-sentinel", cut.Find("tbody").TextContent);

        await cut.Find("[data-testid='audit-details-close']").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid='audit-details-modal']")));
    }

    private static AuditEvent Event(string eventType, string outcome, string actorType, string data)
        => new("Authentication", eventType: eventType, outcome: outcome, actorType: actorType, data: data);

    private static void Seed(DbContextOptions<SealForgeDbContext> options, params AuditEvent[] events)
    {
        using var db = new SealForgeDbContext(options);
        db.AuditEvents.AddRange(events);
        db.SaveChanges();
    }

    private sealed class GatedAuditPage : AuditPage
    {
        private readonly ConcurrentQueue<TaskCompletionSource<List<AuditEvent>>> _gates = new();
        private int _queryCalls;

        public int QueryCalls => Volatile.Read(ref _queryCalls);

        protected override Task<List<AuditEvent>> QueryEventsAsync(IQueryable<AuditEvent> query)
        {
            if (Interlocked.Increment(ref _queryCalls) == 1)
                return base.QueryEventsAsync(query);

            var gate = new TaskCompletionSource<List<AuditEvent>>(TaskCreationOptions.RunContinuationsAsynchronously);
            _gates.Enqueue(gate);
            return gate.Task;
        }

        public void Release(int index, params AuditEvent[] events)
            => _gates.ElementAt(index).SetResult(events.ToList());
    }
}
