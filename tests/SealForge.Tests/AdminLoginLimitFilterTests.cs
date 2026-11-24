using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using SealForge.Application.Interfaces;
using LoginLimitPage = SealForge.Web.Components.Pages.Admin.LoginLimit.Index;

namespace SealForge.Tests;

/// <summary>
/// The unified rate-limit list filters on the type and key meaning of each
/// entry without splitting the single table into separate lists.
/// </summary>
public sealed class AdminLoginLimitFilterTests
{
    private static readonly IReadOnlyList<BlockedEntry> LoginEntries =
    [
        new("ip-login", BlockedEntryType.Ip, DateTimeOffset.UtcNow.AddMinutes(10), 5),
        new("username-login", BlockedEntryType.Username, DateTimeOffset.UtcNow.AddMinutes(20), 3),
    ];

    private static readonly IReadOnlyList<PasswordResetBlockedEntry> PasswordResetEntries =
    [
        new("reset-consume", PasswordResetLimitType.Consume, DateTimeOffset.UtcNow.AddMinutes(30), 7),
        new("reset-generate", PasswordResetLimitType.Generate, DateTimeOffset.UtcNow.AddMinutes(40), 2),
    ];

    [Fact]
    public async Task TypeFilter_NarrowsToLoginOrPasswordResetEntries()
    {
        await using var context = CreateContext(LoginEntries, PasswordResetEntries);
        var cut = RenderPage(context);
        await OpenFiltersAsync(cut);

        await SetTypeFilterAsync(cut, "Login");
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("ip-login", cut.Markup);
            Assert.Contains("username-login", cut.Markup);
            Assert.DoesNotContain("reset-consume", cut.Markup);
            Assert.DoesNotContain("reset-generate", cut.Markup);
        });

        await SetTypeFilterAsync(cut, "Password Reset");
        cut.WaitForAssertion(() =>
        {
            Assert.DoesNotContain("ip-login", cut.Markup);
            Assert.DoesNotContain("username-login", cut.Markup);
            Assert.Contains("reset-consume", cut.Markup);
            Assert.Contains("reset-generate", cut.Markup);
        });
    }

    [Theory]
    [InlineData(RateLimitKind.LoginIp, "ip-login")]
    [InlineData(RateLimitKind.LoginUsername, "username-login")]
    [InlineData(RateLimitKind.PasswordResetConsume, "reset-consume")]
    [InlineData(RateLimitKind.PasswordResetGenerate, "reset-generate")]
    public async Task KeyMeaningFilter_NarrowsToOneKind(RateLimitKind kind, string expectedKey)
    {
        await using var context = CreateContext(LoginEntries, PasswordResetEntries);
        var cut = RenderPage(context);
        await OpenFiltersAsync(cut);

        await SetMeaningFilterAsync(cut, kind);

        cut.WaitForAssertion(() =>
        {
            Assert.Contains(expectedKey, cut.Markup);
            foreach (var other in AllKeys.Where(key => key != expectedKey))
                Assert.DoesNotContain(other, cut.Markup);
        });
    }

    [Fact]
    public async Task SearchStillNarrowsEntriesAlongsideTheDropdowns()
    {
        await using var context = CreateContext(LoginEntries, PasswordResetEntries);
        var cut = RenderPage(context);
        await OpenFiltersAsync(cut);

        var search = cut.FindComponents<MudTextField<string>>()
            .Single(field => field.Instance.Label == "Search blocked entries");
        await cut.InvokeAsync(() => search.Instance.ValueChanged.InvokeAsync("username"));

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("username-login", cut.Markup);
            Assert.DoesNotContain("ip-login", cut.Markup);
            Assert.DoesNotContain("reset-consume", cut.Markup);
            Assert.DoesNotContain("reset-generate", cut.Markup);
        });

        // Both dropdowns and search are non-empty criteria: three active filters.
        await SetTypeFilterAsync(cut, "Login");
        await SetMeaningFilterAsync(cut, RateLimitKind.LoginUsername);
        cut.WaitForAssertion(() => Assert.Contains("Filter (3)", FilterToggle(cut).TextContent));
    }

    [Fact]
    public async Task ClearResetsSearchTypeAndMeaningTogether()
    {
        await using var context = CreateContext(LoginEntries, PasswordResetEntries);
        var cut = RenderPage(context);
        await OpenFiltersAsync(cut);

        var search = cut.FindComponents<MudTextField<string>>()
            .Single(field => field.Instance.Label == "Search blocked entries");
        await cut.InvokeAsync(() => search.Instance.ValueChanged.InvokeAsync("reset"));
        await SetTypeFilterAsync(cut, "Password Reset");
        await SetMeaningFilterAsync(cut, RateLimitKind.PasswordResetConsume);

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("reset-consume", cut.Markup);
            Assert.DoesNotContain("reset-generate", cut.Markup);
            Assert.DoesNotContain("ip-login", cut.Markup);
        });

        await cut.Find("[data-testid='login-limits-filter-clear']").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() =>
        {
            foreach (var key in AllKeys)
                Assert.Contains(key, cut.Markup);
            Assert.DoesNotContain("Filter (", FilterToggle(cut).TextContent);
        });
    }

    [Fact]
    public async Task ConflictingFilters_ReadAsNoMatch()
    {
        await using var context = CreateContext(LoginEntries, PasswordResetEntries);
        var cut = RenderPage(context);
        await OpenFiltersAsync(cut);

        await SetTypeFilterAsync(cut, "Login");
        await SetMeaningFilterAsync(cut, RateLimitKind.PasswordResetConsume);

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("No blocked entries match the filter.", cut.Markup);
            foreach (var key in AllKeys)
                Assert.DoesNotContain(key, cut.Markup);
        });
    }

    [Fact]
    public async Task NoEntriesAtAll_KeepsTheEmptyListMessage()
    {
        await using var context = CreateContext([], []);
        var cut = RenderPage(context);
        cut.WaitForAssertion(() => Assert.Contains("No IPs or users are currently blocked.", cut.Markup));

        await OpenFiltersAsync(cut);
        await SetTypeFilterAsync(cut, "Login");

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("No IPs or users are currently blocked.", cut.Markup);
            Assert.DoesNotContain("No blocked entries match the filter.", cut.Markup);
        });
    }

    private static readonly string[] AllKeys =
        ["ip-login", "username-login", "reset-consume", "reset-generate"];

    private static BunitContext CreateContext(
        IReadOnlyList<BlockedEntry> loginEntries,
        IReadOnlyList<PasswordResetBlockedEntry> passwordResetEntries)
    {
        var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        context.Services.Add(ServiceDescriptor.Singleton<IInteractiveLoginRateLimiter>(
            new FilterLoginRateLimiter(loginEntries)));
        context.Services.Add(ServiceDescriptor.Singleton<IPasswordResetRateLimiter>(
            new FilterPasswordResetRateLimiter(passwordResetEntries)));
        return context;
    }

    private static IRenderedComponent<LoginLimitPage> RenderPage(BunitContext context)
    {
        var cut = context.Render<LoginLimitPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='login-limits-filter-toggle']")));
        return cut;
    }

    private static Task OpenFiltersAsync(IRenderedComponent<LoginLimitPage> cut) =>
        cut.Find("[data-testid='login-limits-filter-toggle']").ClickAsync(new MouseEventArgs());

    private static Task SetTypeFilterAsync(IRenderedComponent<LoginLimitPage> cut, string value) =>
        cut.InvokeAsync(() => TypeSelect(cut).Instance.ValueChanged.InvokeAsync(value));

    private static Task SetMeaningFilterAsync(IRenderedComponent<LoginLimitPage> cut, RateLimitKind value) =>
        cut.InvokeAsync(() => MeaningSelect(cut).Instance.ValueChanged.InvokeAsync(value));

    private static IRenderedComponent<MudSelect<string>> TypeSelect(
        IRenderedComponent<LoginLimitPage> cut) =>
        cut.FindComponents<MudSelect<string>>().Single(select => select.Instance.Label == "Rate limit type");

    private static IRenderedComponent<MudSelect<RateLimitKind?>> MeaningSelect(
        IRenderedComponent<LoginLimitPage> cut) =>
        cut.FindComponents<MudSelect<RateLimitKind?>>().Single(select => select.Instance.Label == "Key meaning");

    private static AngleSharp.Dom.IElement FilterToggle(IRenderedComponent<LoginLimitPage> cut) =>
        cut.Find("[data-testid='login-limits-filter-toggle']");

    private sealed class FilterLoginRateLimiter(IReadOnlyList<BlockedEntry> entries) : IInteractiveLoginRateLimiter
    {
        public int IncrementIpFailure(string ip) => 1;
        public int IncrementUsernameFailure(string username) => 1;
        public TimeSpan GetRemainingIpBlockTime(string ip) => TimeSpan.Zero;
        public TimeSpan GetRemainingUsernameBlockTime(string username) => TimeSpan.Zero;
        public void Reset(string ip, string username) { }
        public void Unlock(string key, BlockedEntryType type) { }
        public IReadOnlyList<BlockedEntry> GetAllBlockedEntries() => entries;
    }

    private sealed class FilterPasswordResetRateLimiter(IReadOnlyList<PasswordResetBlockedEntry> entries)
        : IPasswordResetRateLimiter
    {
        public bool IsConsumeAllowed(string ip) => true;
        public PasswordResetRateLimitStatus RecordFailedConsume(string ip) => new(false, TimeSpan.Zero, 1, false);
        public void RecordSuccessfulConsume(string ip) { }
        public bool IsGenerateAllowed(string ip) => true;
        public PasswordResetRateLimitStatus RecordCodeGeneration(string ip) => new(false, TimeSpan.Zero, 1, false);
        public IReadOnlyList<PasswordResetBlockedEntry> GetAllEntries() => entries;
        public void Unlock(string ip, PasswordResetLimitType type) { }
    }
}
