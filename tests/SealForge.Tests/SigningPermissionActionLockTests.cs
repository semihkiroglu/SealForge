using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using SealForge.Application.Interfaces;
using SealForge.Web.Services;
using AssignmentsPage = SealForge.Web.Components.Pages.Admin.SigningAssignments.Index;

namespace SealForge.Tests;

public sealed class SigningPermissionActionLockTests
{
    [Fact]
    public async Task SaveAssignment_HoldsSaveAndCancelThroughAuthAndService_AndRejectsQueuedCallback()
    {
        var fixture = CreateFixture();
        fixture.Authorization.Gate = new TaskCompletionSource();
        fixture.Assignments.Gate = new TaskCompletionSource();

        await using var context = fixture.Context;
        var cut = context.Render<AssignmentsPage>();
        await OpenDialog(cut);

        var saveClick = FindByTestId(cut, "signing-permission-save").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() =>
        {
            Assert.True(FindByTestId(cut, "signing-permission-save").HasAttribute("disabled"));
            Assert.True(FindByTestId(cut, "signing-permission-cancel").HasAttribute("disabled"));
            Assert.True(FindByTestId(cut, "signing-permission-dialog-close").HasAttribute("disabled"));
        });

        // A click queued before the first render must not start a second save.
        FindByTestId(cut, "signing-permission-save").Click();

        fixture.Authorization.Gate.SetResult();
        await fixture.Assignments.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cut.WaitForAssertion(() =>
        {
            Assert.True(FindByTestId(cut, "signing-permission-save").HasAttribute("disabled"));
            Assert.True(FindByTestId(cut, "signing-permission-cancel").HasAttribute("disabled"));
        });

        fixture.Assignments.Gate.SetResult();
        await saveClick;

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid='signing-permission-dialog']")));
        cut.WaitForAssertion(() => Assert.Contains("Permission granted successfully.", cut.Markup));
        Assert.Equal(1, fixture.Assignments.CreateCalls);
    }

    [Fact]
    public async Task SaveAssignment_MfaCancelReleasesTheLockAndRetryCreatesOnce()
    {
        var fixture = CreateFixture();
        fixture.Authorization.Current = NonFreshAuthorization();

        await using var context = fixture.Context;
        var cut = context.Render<AssignmentsPage>();
        await OpenDialog(cut);

        await FindByTestId(cut, "signing-permission-save").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='mfa-reverification-modal']")));
        Assert.True(FindByTestId(cut, "signing-permission-save").HasAttribute("disabled"));
        Assert.True(FindByTestId(cut, "signing-permission-cancel").HasAttribute("disabled"));

        await FindMfaButton(cut, "Cancel").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid='mfa-reverification-modal']")));
        Assert.False(FindByTestId(cut, "signing-permission-save").HasAttribute("disabled"));
        Assert.False(FindByTestId(cut, "signing-permission-cancel").HasAttribute("disabled"));

        fixture.Authorization.Current = FreshAuthorization();
        await FindByTestId(cut, "signing-permission-save").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid='signing-permission-dialog']")));
        Assert.Equal(1, fixture.Assignments.CreateCalls);
    }

    [Fact]
    public async Task SaveAssignment_MfaVerifiedResumeOwnsTheLockWhileTheModalIsHidden()
    {
        var fixture = CreateFixture();
        fixture.Authorization.Current = NonFreshAuthorization();
        fixture.Context.JSInterop
            .Setup<MfaReVerificationClientResult>("SealForge.mfaReverify", _ => true)
            .SetResult(new MfaReVerificationClientResult(true, false, 1, 1, "ok"));

        await using var context = fixture.Context;
        var cut = context.Render<AssignmentsPage>();
        await OpenDialog(cut);
        await FindByTestId(cut, "signing-permission-save").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='mfa-reverification-modal']")));
        fixture.Authorization.Current = FreshAuthorization();
        fixture.Assignments.Gate = new TaskCompletionSource();
        fixture.Assignments.Entered = new TaskCompletionSource();

        cut.Find("[data-testid='mfa-reverification-modal'] input").Input("123456");
        var verifyClick = FindMfaButton(cut, "Verify").ClickAsync(new MouseEventArgs());
        await fixture.Assignments.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(cut.FindAll("[data-testid='mfa-reverification-modal']"));
        cut.WaitForAssertion(() =>
        {
            Assert.True(FindByTestId(cut, "signing-permission-save").HasAttribute("disabled"));
            Assert.True(FindByTestId(cut, "signing-permission-cancel").HasAttribute("disabled"));
        });

        fixture.Assignments.Gate.SetResult();
        await verifyClick;

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid='signing-permission-dialog']")));
        Assert.Equal(1, fixture.Assignments.CreateCalls);
        Assert.False(FindByTestId(cut, "signing-permission-add").HasAttribute("disabled"));
    }

    [Fact]
    public async Task SaveAssignment_StaleMfaCancelDoesNotReleaseHeldCreate()
    {
        var fixture = CreateFixture();
        fixture.Authorization.Current = NonFreshAuthorization();
        fixture.Context.JSInterop
            .Setup<MfaReVerificationClientResult>("SealForge.mfaReverify", _ => true)
            .SetResult(new MfaReVerificationClientResult(true, false, 1, 1, "ok"));

        await using var context = fixture.Context;
        var cut = context.Render<AssignmentsPage>();
        await OpenDialog(cut);
        await FindByTestId(cut, "signing-permission-save").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='mfa-reverification-modal']")));
        var staleCancel = cut
            .FindComponent<SealForge.Web.Components.Pages.Admin.MfaReVerificationModal>()
            .Instance.OnCancelled;

        fixture.Authorization.Current = FreshAuthorization();
        fixture.Assignments.Gate = new TaskCompletionSource();
        fixture.Assignments.Entered = new TaskCompletionSource();

        cut.Find("[data-testid='mfa-reverification-modal'] input").Input("123456");
        var verifyClick = FindMfaButton(cut, "Verify").ClickAsync(new MouseEventArgs());
        await fixture.Assignments.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(cut.FindAll("[data-testid='mfa-reverification-modal']"));

        await cut.InvokeAsync(() => staleCancel.InvokeAsync());

        cut.WaitForAssertion(() =>
        {
            Assert.True(FindByTestId(cut, "signing-permission-save").HasAttribute("disabled"));
            Assert.True(FindByTestId(cut, "signing-permission-cancel").HasAttribute("disabled"));
        });

        // A stale cancel must not let a second save start while the first is held.
        FindByTestId(cut, "signing-permission-save").Click();

        fixture.Assignments.Gate.SetResult();
        await verifyClick;

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid='signing-permission-dialog']")));
        Assert.Equal(1, fixture.Assignments.CreateCalls);
    }

    [Fact]
    public async Task SaveAssignment_FailureReleasesTheLockAndKeepsTheDialogRetryable()
    {
        var fixture = CreateFixture();
        fixture.Assignments.Result = SigningAssignmentManagementResult.Failure("Permission name is already used.");

        await using var context = fixture.Context;
        var cut = context.Render<AssignmentsPage>();
        await OpenDialog(cut);
        await FindByTestId(cut, "signing-permission-save").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Contains("Permission name is already used.", cut.Markup));
        Assert.Single(cut.FindAll("[data-testid='signing-permission-dialog']"));
        Assert.False(FindByTestId(cut, "signing-permission-save").HasAttribute("disabled"));
        Assert.False(FindByTestId(cut, "signing-permission-cancel").HasAttribute("disabled"));

        fixture.Assignments.Result = SigningAssignmentManagementResult.Success(Guid.NewGuid(), true);
        await FindByTestId(cut, "signing-permission-save").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid='signing-permission-dialog']")));
        Assert.Equal(2, fixture.Assignments.CreateCalls);
    }

    private static (BunitContext Context, GatedAdminAuthorizationService Authorization,
        GatedAssignmentService Assignments) CreateFixture()
    {
        var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        UiRenderTestHelpers.AddDatabase(context);
        var authorization = new GatedAdminAuthorizationService();
        var assignments = new GatedAssignmentService();
        context.Services.AddSingleton<IAdminActionAuthorizationService>(authorization);
        context.Services.AddSingleton<ISigningAssignmentManagementService>(assignments);
        return (context, authorization, assignments);
    }

    private static async Task OpenDialog(IRenderedComponent<AssignmentsPage> cut)
    {
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='signing-permission-add']")));
        var createButton = FindByTestId(cut, "signing-permission-add");
        Assert.Equal("Create", createButton.TextContent.Trim());
        await createButton.ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='signing-permission-dialog']")));
        InputByTestId(cut, "permission-name", "CI signing");
    }

    private static void InputByTestId(IRenderedComponent<AssignmentsPage> cut, string testId, string value)
    {
        var field = FindByTestId(cut, testId);
        var control = field.TagName.Equals("input", StringComparison.OrdinalIgnoreCase)
            ? field
            : field.QuerySelector("input") ?? throw new InvalidOperationException($"No input inside {testId}");
        control.Input(value);
    }

    private static AngleSharp.Dom.IElement FindByTestId(IRenderedComponent<AssignmentsPage> cut, string testId)
        => cut.Find($"[data-testid='{testId}']");

    private static AngleSharp.Dom.IElement FindMfaButton(IRenderedComponent<AssignmentsPage> cut, string text)
        => cut.FindAll(".sf-mfa-modal button").Single(button => button.TextContent.Trim() == text);

    private static AdminActionAuthorization FreshAuthorization() => new()
    {
        IsAdmin = true,
        IsMfaAuthenticated = true,
        IsMfaFresh = true,
        AdminUserId = Guid.NewGuid().ToString()
    };

    private static AdminActionAuthorization NonFreshAuthorization() => new()
    {
        IsAdmin = true,
        IsMfaAuthenticated = true,
        IsMfaFresh = false,
        AdminUserId = Guid.NewGuid().ToString()
    };

    private sealed class GatedAdminAuthorizationService : IAdminActionAuthorizationService
    {
        public AdminActionAuthorization Current { get; set; } = FreshAuthorization();

        public TaskCompletionSource? Gate { get; set; }

        public Task<AdminActionAuthorization> GetCurrentAsync()
            => Gate is null ? Task.FromResult(Current) : Await(Gate.Task, Current);

        private static async Task<AdminActionAuthorization> Await(Task gate, AdminActionAuthorization result)
        {
            await gate;
            return result;
        }
    }

    private sealed class GatedAssignmentService : ISigningAssignmentManagementService
    {
        public TaskCompletionSource? Gate { get; set; }

        public TaskCompletionSource Entered { get; set; } = new();

        public SigningAssignmentManagementResult Result { get; set; } =
            SigningAssignmentManagementResult.Success(Guid.NewGuid(), true);

        public int CreateCalls { get; private set; }

        public int UpdateCalls { get; private set; }

        public Task<SigningAssignmentManagementResult> CreateAsync(
            SigningAssignmentChange change,
            CancellationToken cancellationToken = default)
        {
            CreateCalls++;
            return RunAsync();
        }

        public Task<SigningAssignmentManagementResult> UpdateAsync(
            Guid assignmentId,
            SigningAssignmentChange change,
            CancellationToken cancellationToken = default)
        {
            UpdateCalls++;
            return RunAsync();
        }

        private async Task<SigningAssignmentManagementResult> RunAsync()
        {
            Entered.TrySetResult();
            if (Gate is not null)
                await Gate.Task;
            return Result;
        }
    }
}
