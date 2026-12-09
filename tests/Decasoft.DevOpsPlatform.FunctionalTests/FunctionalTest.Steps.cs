using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Projects;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.FunctionalTests;

/// <summary>A project a test made through the Projects page, with a non-production and a production environment.</summary>
internal sealed record TestProject(string Name, string Key)
{
    public const string Dev = "dev · Development";
    public const string Prod = "prod · Production";

    public string DevGroup => $"rg-{Key}-dev";

    public string ProdGroup => $"rg-{Key}-prod";
}

// The steps the flows and the role matrix share. Each walks the pages as a person would, so a test reaches its starting state
// through the browser and the real services, never by writing rows.
public abstract partial class FunctionalTest
{
    private static readonly string AccountNameField = BlueprintRegistry.StoragePrivate.InstanceField;

    // A pass that crashed, or met a held lease, retries within Previews:LeaseRenewAfter, a minute by default (PreviewJob.RetryAt);
    // twice that is the bound. One that lost its lease without a confirmed renewal retries only after Previews:LeaseDuration, 10 minutes.
    private static readonly TimeSpan PreviewClockBound = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan PreviewClockStep = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PreviewPoll = TimeSpan.FromSeconds(2);

    // A job asked to run looks idle until it takes the lease; one idle this long is waiting on its retry timer.
    private static readonly TimeSpan PreviewIdleBeforeMoving = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan PreviewWallBound = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Flow a: the Admin creates a project named after the test, adds a non-production and a production environment, and adds
    /// <paramref name="members"/> (provider user keys) as members.
    /// </summary>
    internal async Task<TestProject> SetUpProjectAsync(Person admin, string label, params IReadOnlyList<string> members)
    {
        var project = new TestProject($"{label} {Suffix}", $"{label}-{Suffix}");
        var page = admin.Page;
        await GoToAsync(admin, "/projects");
        await Expect(page.GetByTestId(TestIds.ProjectsTitle)).ToBeVisibleAsync();
        await page.GetByTestId(TestIds.ProjectsNew).ClickAsync();
        var dialog = ProjectsDialog(page);
        // The dialog is in the page before it opens, and until then keys go to New project and are lost.
        await Expect(FieldInput(dialog, ProjectField.Name)).ToBeFocusedAsync();
        await FillNameAndKeyAsync(dialog, project);
        await FooterButton(dialog, "Create project").ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
        var card = ProjectCard(page, project.Name);
        await Expect(card).ToBeVisibleAsync();
        await StepAsync(admin, "project-created");

        await AddEnvironmentAsync(admin, card, "dev", FixedScopes.Development, project.DevGroup, kind: "Development");
        await AddEnvironmentAsync(admin, card, "prod", FixedScopes.Production, project.ProdGroup, kind: null);
        foreach (var member in members)
        {
            await AddMemberAsync(admin, card, LocalOidcUsers.Get(member));
        }

        return project;
    }

    /// <summary>Opens New request from My requests, fills it in for <paramref name="account"/> and waits for its preview.</summary>
    /// <returns>The new request's ID, read from its page's address.</returns>
    internal async Task<int> CreateRequestAsync(Person person, TestProject project, string environment, string account, bool previewSucceeds = true)
    {
        var page = person.Page;
        await GoToAsync(person, "/requests");
        await page.GetByTestId(TestIds.MyRequestsNew).ClickAsync();
        await WaitForPathAsync(person, "/requests/new");
        await page.GetByTestId(TestIds.NewRequestProject).SelectOptionAsync(new SelectOptionValue { Label = project.Name });
        await page.GetByTestId(TestIds.NewRequestEnvironment).SelectOptionAsync(new SelectOptionValue { Label = environment });
        await page.GetByTestId(TestIds.NewRequestBlueprint).SelectOptionAsync(new SelectOptionValue { Label = "Private storage account" });
        // Inside the Fluent text input's open shadow root.
        var accountName = page.GetByTestId(TestIds.RequestField(AccountNameField)).Locator("input");
        await accountName.FillAsync(account);
        await accountName.BlurAsync();
        await Expect(page.GetByTestId(TestIds.NewRequestParameters)).ToContainTextAsync(account);
        await StepAsync(person, "request-form");
        await page.GetByTestId(TestIds.NewRequestCreate).ClickAsync();
        await page.WaitForURLAsync(url => RequestIdIn(url) is not null);
        var changeRequestId = RequestIdIn(page.Url)!.Value;

        if (previewSucceeds)
        {
            await WaitForPreviewAsync(changeRequestId, page.GetByTestId(TestIds.RequestChanges).Filter(new() { HasText = $"storageAccounts/{account}" }));
        }
        else
        {
            await WaitForPreviewAsync(changeRequestId, page.GetByTestId(TestIds.RequestPreviewFailed));
        }

        await StepAsync(person, "previewed");
        return changeRequestId;
    }

    /// <summary>
    /// The host's clock stands still, so while no pass is stuck the page's own 30-second check never runs, however slow the
    /// pass: only the preview job's event brings the outcome in. The clock moves only once SQL has shown the preview unfinished
    /// and no pass holding the job lease for a while: the job then waits on a retry timer of that clock. Past 30 seconds of
    /// such moves the page's check can bring the outcome in too. Once SQL shows it finished, the clock stays where it is.
    /// </summary>
    private async Task WaitForPreviewAsync(int changeRequestId, ILocator outcome)
    {
        var moved = TimeSpan.Zero;
        var waited = Stopwatch.StartNew();
        PreviewProgress? seen = null;
        var seenSince = TimeSpan.Zero;
        while (true)
        {
            try
            {
                await outcome.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = (float)PreviewPoll.TotalMilliseconds });
                return;
            }
            catch (TimeoutException)
            {
            }

            var progress = await PreviewProgressAsync(changeRequestId);
            if (progress.RunStatus is "Succeeded" or "Failed")
            {
                await Expect(outcome).ToBeVisibleAsync();
                return;
            }

            if (progress != seen)
            {
                seen = progress;
                seenSince = waited.Elapsed;
            }

            if (waited.Elapsed >= PreviewWallBound)
            {
                Assert.Fail(progress.LeaseHeld
                    ? $"CR-{changeRequestId}'s preview is still {progress.RunStatus ?? "missing"} in SQL after {waited.Elapsed.TotalSeconds:F0} s, and the preview lease is held until {progress.LeaseExpiresAt:O} on the host's clock by a pass that has not finished it or did not release the lease."
                    : $"CR-{changeRequestId}'s preview is still {progress.RunStatus ?? "missing"} in SQL after {waited.Elapsed.TotalSeconds:F0} s, and no pass holds the preview lease; the host's clock moved {moved.TotalSeconds} s.");
            }

            if (progress.LeaseHeld || waited.Elapsed - seenSince < PreviewIdleBeforeMoving)
            {
                continue;
            }

            if (moved >= PreviewClockBound)
            {
                Assert.Fail(
                    $"CR-{changeRequestId}'s preview is still {progress.RunStatus ?? "missing"} in SQL after the host's clock moved {moved.TotalSeconds} s with no pass holding the preview lease: "
                    + "no retry within twice Previews:LeaseRenewAfter took it. A pass that lost its lease without a confirmed renewal retries only after Previews:LeaseDuration, and a retry that crashed again is the last.");
            }

            Fixture.Clock.Advance(PreviewClockStep);
            moved += PreviewClockStep;
        }
    }

    private async Task<PreviewProgress> PreviewProgressAsync(int changeRequestId)
    {
        var row = (await Database.RowsAsync(
            """
            SELECT
                (SELECT TOP (1) Status FROM dbo.PreviewRuns WHERE ChangeRequestId = @id ORDER BY Id DESC),
                (SELECT TOP (1) Version FROM dbo.PreviewRuns WHERE ChangeRequestId = @id ORDER BY Id DESC),
                (SELECT ExpiresAtUtc FROM dbo.JobLeases WHERE Name = @lease),
                (SELECT Version FROM dbo.JobLeases WHERE Name = @lease)
            """,
            ("@id", changeRequestId),
            ("@lease", PreviewWorker.LeaseName)))[0];
        var leaseExpiresAt = row[2] as DateTimeOffset?;
        return new PreviewProgress(row[0] as string, row[1] as int?, leaseExpiresAt, row[3] as int?, leaseExpiresAt > Fixture.Clock.GetUtcNow());
    }

    /// <param name="LeaseHeld">Whether the job lease is held at the host's clock: a released lease expires at its release.</param>
    private sealed record PreviewProgress(string? RunStatus, int? RunVersion, DateTimeOffset? LeaseExpiresAt, int? LeaseVersion, bool LeaseHeld);

    internal async Task SubmitAsync(Person person, int changeRequestId)
    {
        await OpenRequestAsync(person, changeRequestId);
        await person.Page.GetByTestId(TestIds.RequestSubmit).ClickAsync();
        await ExpectStatusAsync(person, "Awaiting approval");
        await StepAsync(person, "submitted");
    }

    internal async Task<int> CreateAndSubmitAsync(Person person, TestProject project, string environment, string account)
    {
        var changeRequestId = await CreateRequestAsync(person, project, environment, account);
        await SubmitAsync(person, changeRequestId);
        return changeRequestId;
    }

    internal async Task ApproveAsync(Person person, int changeRequestId, string statusAfter = "Approved")
    {
        await OpenRequestAsync(person, changeRequestId);
        await person.Page.GetByTestId(TestIds.RequestApprove).ClickAsync();
        await ConfirmRequestDialogAsync(person, "Approve v1");
        // DOP-43: every approval is verified again at the provider, and the page opens the dialog again on return.
        await Fixture.Provider.VerifyAsync(person.Page, Host.Root, person.User);
        await ConfirmRequestDialogAsync(person, "Approve v1");
        await ExpectStatusAsync(person, statusAfter);
        await StepAsync(person, "approved");
    }

    internal async Task RejectAsync(Person person, int changeRequestId, string reason)
    {
        await OpenRequestAsync(person, changeRequestId);
        await person.Page.GetByTestId(TestIds.RequestReject).ClickAsync();
        await RequestDialog(person.Page).GetByTestId(TestIds.RequestDialogReason).FillAsync(reason);
        await ConfirmRequestDialogAsync(person, "Reject request");
        await ExpectStatusAsync(person, "Rejected");
        await StepAsync(person, "rejected");
    }

    /// <summary>Downloads the approved request's scripts from its page.</summary>
    /// <returns>The zip's suggested name and where it was saved.</returns>
    internal async Task<(string Name, string Path)> DownloadAsync(Person person, int changeRequestId)
    {
        await OpenRequestAsync(person, changeRequestId);
        var download = await person.Page.RunAndWaitForDownloadAsync(() => person.Page.GetByTestId(TestIds.RequestDownload).ClickAsync());
        var path = Path.Combine(TestDirectory, $"download-{person.User}.zip");
        await download.SaveAsAsync(path);
        await StepAsync(person, "downloaded");
        return (download.SuggestedFilename, path);
    }

    internal async Task MarkRunAsync(Person person, int changeRequestId)
    {
        await OpenRequestAsync(person, changeRequestId);
        await person.Page.GetByTestId(TestIds.RequestMarkRun).ClickAsync();
        await ConfirmRequestDialogAsync(person, "Mark as run");
        // The verification Mark as run starts may finish before the page is read: its result comes in by push (DOP-191).
        await Expect(person.Page.GetByTestId(TestIds.RequestStatus)).ToHaveTextAsync(RunOrChecked());
        await StepAsync(person, "marked-run");
    }

    /// <summary>
    /// The verification Mark as run queued has finished in SQL, and the page shows its status after a reload. The job is woken
    /// at once; nothing wakes it again here, so a job left on a retry timer fails the wait.
    /// </summary>
    internal async Task<string> WaitForVerificationAsync(Person person, int changeRequestId)
    {
        var waited = Stopwatch.StartNew();
        string? status;
        while ((status = await Database.ScalarAsync<object?>(
            "SELECT TOP (1) Status FROM dbo.RunVerifications WHERE ChangeRequestId = @id ORDER BY Id DESC", ("@id", changeRequestId)) as string) is null or "Queued" or "Running")
        {
            if (waited.Elapsed >= PreviewWallBound)
            {
                Assert.Fail($"CR-{changeRequestId}'s verification is still {status ?? "missing"} in SQL after {waited.Elapsed.TotalSeconds:F0} s.");
            }

            await Task.Delay(PreviewPoll);
        }

        await person.Page.ReloadAsync();
        await Expect(person.Page.GetByTestId(TestIds.RequestVerification)).ToHaveAttributeAsync("data-status", status);
        await StepAsync(person, "verified");
        return status;
    }

    [GeneratedRegex(@"^\s*(Run|Verified|Failed)\s*$")]
    private static partial Regex RunOrChecked();

    internal async Task OpenRequestAsync(Person person, int changeRequestId)
    {
        var path = string.Create(CultureInfo.InvariantCulture, $"/requests/{changeRequestId}");
        if (new Uri(person.Page.Url).AbsolutePath != path)
        {
            await GoToAsync(person, path);
        }

        await Expect(person.Page.GetByTestId(TestIds.RequestTitle).Or(person.Page.GetByTestId(TestIds.RequestNotFound)).Or(person.Page.GetByTestId(TestIds.AccessDeniedTitle)).First)
            .ToBeVisibleAsync();
    }

    internal static Task ExpectStatusAsync(Person person, string status) =>
        Expect(person.Page.GetByTestId(TestIds.RequestStatus)).ToHaveTextAsync(status);

    internal static int? RequestIdIn(string url) =>
        Regex.Match(new Uri(url).AbsolutePath, "^/requests/([0-9]+)$") is { Success: true } match
            ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)
            : null;

    internal static ILocator ProjectCard(IPage page, string name) =>
        page.GetByTestId(TestIds.ProjectCard).Filter(new() { Has = page.GetByRole(AriaRole.Heading, new() { Name = name, Exact = true }) });

    internal static ILocator ProjectsDialog(IPage page) =>
        page.Locator("fluent-dialog").Filter(new() { Has = page.GetByTestId(TestIds.ProjectsDialog) });

    internal static ILocator RequestDialog(IPage page) =>
        page.Locator("fluent-dialog").Filter(new() { Has = page.GetByTestId(TestIds.RequestDialog) });

    internal static ILocator FooterButton(ILocator dialog, string text) =>
        dialog.Locator("fluent-button").Filter(new() { HasTextRegex = new Regex($@"^\s*{Regex.Escape(text)}\s*$") });

    /// <summary>The text box of a Projects dialog field: inside a Fluent text input's open shadow root, or a native input for a field with a list.</summary>
    internal static ILocator FieldInput(ILocator dialog, string field) =>
        dialog.Locator($"input[data-field='{field}'], [data-field='{field}'] input");

    /// <summary>The dialog shows, and its subscription and group lists have been read.</summary>
    internal static async Task WaitForScopeListsAsync(ILocator dialog)
    {
        await Expect(dialog.GetByTestId(TestIds.ProjectsDialog)).ToBeVisibleAsync();
        await Expect(dialog.GetByTestId(TestIds.ScopesLoading)).ToHaveCountAsync(0);
    }

    internal static async Task ConfirmRequestDialogAsync(Person person, string button)
    {
        var dialog = RequestDialog(person.Page);
        await Expect(dialog.GetByTestId(TestIds.RequestDialog)).ToBeVisibleAsync();
        await FooterButton(dialog, button).ClickAsync();
    }

    /// <summary>A Fluent text input reports its value at blur.</summary>
    private static async Task FillAsync(ILocator dialog, string field, string value)
    {
        var input = FieldInput(dialog, field);
        await input.FillAsync(value);
        await input.BlurAsync();
    }

    private static async Task FillNameAndKeyAsync(ILocator dialog, TestProject project)
    {
        await FillAsync(dialog, ProjectField.Name, project.Name);
        await FillAsync(dialog, ProjectField.Key, project.Key);
        await Expect(FieldInput(dialog, ProjectField.Name)).ToHaveValueAsync(project.Name);
        await Expect(FieldInput(dialog, ProjectField.Key)).ToHaveValueAsync(project.Key);
    }

    /// <param name="kind">The Kind to pick; null keeps the dialog's Production.</param>
    private async Task AddEnvironmentAsync(Person admin, ILocator card, string name, Guid subscription, string group, string? kind)
    {
        await card.GetByTestId(TestIds.ProjectAddEnvironment).ClickAsync();
        var dialog = ProjectsDialog(admin.Page);
        await WaitForScopeListsAsync(dialog);
        await FillAsync(dialog, ProjectField.Name, name);
        await FillAsync(dialog, ProjectField.Subscription, subscription.ToString("D"));
        await FillAsync(dialog, ProjectField.ResourceGroup, group);
        if (kind is not null)
        {
            await dialog.GetByTestId(TestIds.EnvironmentKind).SelectOptionAsync(new SelectOptionValue { Label = kind });
        }

        await FooterButton(dialog, "Add environment").ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
        await Expect(card.GetByTestId(TestIds.ProjectEnvironment).Filter(new() { HasText = group })).ToHaveCountAsync(1);
        await StepAsync(admin, $"environment-{name}");
    }

    private async Task AddMemberAsync(Person admin, ILocator card, LocalOidcUser user)
    {
        await card.GetByTestId(TestIds.ProjectAddMember).ClickAsync();
        var dialog = ProjectsDialog(admin.Page);
        await dialog.GetByTestId(TestIds.MemberSearch).FillAsync(user.UserName);
        await dialog.GetByTestId(TestIds.MemberOptions).GetByRole(AriaRole.Option).Filter(new() { HasText = user.UserName }).ClickAsync();
        await Expect(dialog.GetByTestId(TestIds.MemberPicked)).ToContainTextAsync(user.Name);
        await FooterButton(dialog, "Add member").ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
        await Expect(card.GetByTestId(TestIds.ProjectMember).Filter(new() { HasText = user.UserName })).ToHaveCountAsync(1);
        await StepAsync(admin, $"member-{user.Key}");
    }
}
